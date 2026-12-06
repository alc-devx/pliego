using System.Text.RegularExpressions;

namespace Pliego.Pdf.Low;

/// <summary>Un PDF cuyas páginas se han copiado a otro: su contenido original y dónde han quedado sus páginas.</summary>
public sealed record ImportedPdf(byte[] Bytes, int PageOffset, int PageCount, string Name);

/// <summary>
/// Al copiar páginas de un PDF a otro, PDFium copia solo las páginas: los campos de formulario quedan sueltos (sin
/// /AcroForm que los nombre, y la versión de PDFium de Pliego se cae al dibujarlos), los enlaces internos se quedan
/// sin destino y los marcadores se pierden. Aquí se reconstruye todo eso con una actualización incremental:
/// - Campos: se añaden al formulario del documento (los nombres repetidos se renombran, para que dos fichas
///   rellenadas sigan teniendo cada una sus datos). Las firmas digitales no pasan: ya no serían válidas.
/// - Enlaces internos: vuelven a apuntar a su página, ya en su nueva posición.
/// - Marcadores (solo al combinar): uno por archivo, con sus marcadores dentro.
/// </summary>
public static class PdfImportFixer
{
    private static readonly Regex DaFont = new(@"/([^\s/\[\]()<>{}%]+)\s+[-\d.]+\s+Tf", RegexOptions.Compiled);

    /// <summary>El PDF corregido, o null si no había nada que corregir.</summary>
    public static byte[]? Fix(byte[] pdf, IReadOnlyList<ImportedPdf> sources, bool bookmarks)
    {
        var reader = new PdfFileReader(pdf);
        if (reader.IsEncrypted) throw new PdfFormatException("El documento está cifrado.");
        var fixer = new Session(reader);
        var pages = reader.GetPageRefs();
        fixer.FixFields(pages, sources);
        fixer.FixLinks(pages, sources);
        if (bookmarks) fixer.AddBookmarks(pages, sources);
        return fixer.Changed ? fixer.Write(pdf) : null;
    }

    private sealed class Session
    {
        private readonly PdfFileReader _reader;
        private readonly Dictionary<int, (int Generation, PdfObj Object)> _edits = new();
        private int _next;

        public Session(PdfFileReader reader)
        {
            _reader = reader;
            _next = reader.Size;
        }

        public bool Changed { get; private set; }

        public byte[] Write(byte[] pdf) =>
            PdfSigner.AppendIncrementalUpdate(pdf, _reader, _edits.Select(e => (e.Key, e.Value.Generation, e.Value.Object)).ToList(), _next);

        private PdfObj? Get(PdfObj? obj) =>
            obj is PdfRef r && _edits.TryGetValue(r.Number, out var edited) ? edited.Object : _reader.Resolve(obj);

        private PdfDict Edit(PdfRef r)
        {
            if (_edits.TryGetValue(r.Number, out var edited) && edited.Object is PdfDict d) return d;
            var copy = (_reader.Resolve(r) as PdfDict ?? new PdfDict()).Clone();
            _edits[r.Number] = (r.Generation, copy);
            Changed = true;
            return copy;
        }

        private void Replace(PdfRef r, PdfObj value)
        {
            _edits[r.Number] = (r.Generation, value);
            Changed = true;
        }

        private PdfRef Add(PdfObj value)
        {
            var r = new PdfRef(_next++, 0);
            _edits[r.Number] = (0, value);
            Changed = true;
            return r;
        }

        // ------------------------------------------------------------------ campos de formulario

        public void FixFields(List<PdfRef> pages, IReadOnlyList<ImportedPdf> sources)
        {
            var catalog = _reader.Catalog;
            var formObj = catalog.Get("AcroForm");
            var form = Get(formObj) as PdfDict;
            var roots = new List<PdfObj>();
            if (form is not null && Get(form.Get("Fields")) is PdfArray existing) roots.AddRange(existing.Items);
            var rootNumbers = roots.OfType<PdfRef>().Select(r => r.Number).ToHashSet();
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var root in roots)
                if (Get(root) is PdfDict d && d.Get("T") is PdfString t) used.Add(t.Text);

            var added = new List<PdfRef>();
            var fontNames = new HashSet<string>(StringComparer.Ordinal) { "Helv", "ZaDb" };
            var apFonts = new Dictionary<string, PdfObj>(StringComparer.Ordinal);
            CollectDa(form?.Get("DA"), fontNames);

            foreach (var source in sources)
            {
                // PDFium copia los widgets pero NO su /Parent (lo deja con el número de objeto del PDF de origen, que en
                // este documento es cualquier otra cosa): los campos padre (grupos de opción, campos con varios
                // widgets, nombres compuestos) se reconstruyen desde el PDF de origen
                var src = OpenSource(source);
                var srcPages = src?.GetPageRefs();
                var renames = new Dictionary<string, string>(StringComparer.Ordinal);
                var widgetMap = new Dictionary<int, PdfRef>();
                var fieldMap = new Dictionary<int, PdfRef>();
                var copyMap = new Dictionary<int, PdfRef>();
                var paired = new Dictionary<int, PdfDict>(); // número del widget aquí → su diccionario en el origen

                for (int i = source.PageOffset; i < source.PageOffset + source.PageCount && i < pages.Count; i++)
                {
                    if (src is null || srcPages is null || i - source.PageOffset >= srcPages.Count) break;
                    var destWidgets = Widgets(Get(pages[i]) as PdfDict, Get);
                    var srcWidgets = Widgets(src.Resolve(srcPages[i - source.PageOffset]) as PdfDict, o => src.Resolve(o));
                    if (destWidgets.Count != srcWidgets.Count) continue;
                    for (int k = 0; k < destWidgets.Count; k++)
                    {
                        paired[destWidgets[k].Ref.Number] = srcWidgets[k].Dict;
                        if (srcWidgets[k].Ref is { } srcRef) widgetMap[srcRef.Number] = destWidgets[k].Ref;
                    }
                }

                for (int i = source.PageOffset; i < source.PageOffset + source.PageCount && i < pages.Count; i++)
                {
                    var pageRef = pages[i];
                    if (Get(pageRef) is not PdfDict page) continue;
                    var annotsObj = page.Get("Annots");
                    if (Get(annotsObj) is not PdfArray annots) continue;
                    var keep = new List<PdfObj>();
                    bool dropped = false;
                    foreach (var item in annots.Items)
                    {
                        if (item is not PdfRef widgetRef || Get(widgetRef) is not PdfDict widget || widget.GetName("Subtype") != "Widget")
                        {
                            keep.Add(item);
                            continue;
                        }
                        paired.TryGetValue(widgetRef.Number, out var srcWidget);
                        if (srcWidget is not null && src is not null && IsSignedSignature(src, srcWidget))
                        {
                            dropped = true; // firma de otro documento: aquí ya no sería válida
                            continue;
                        }
                        keep.Add(item);
                        if (widget.Get("P") is PdfRef p && p.Number != pageRef.Number) Edit(widgetRef).Set("P", pageRef);
                        CollectDa(widget.Get("DA"), fontNames);
                        CollectApFonts(widget, apFonts);

                        PdfRef root = widgetRef;
                        if (srcWidget?.Get("Parent") is PdfRef srcParent && src is not null)
                        {
                            var parent = EnsureField(src, srcParent, widgetMap, fieldMap, copyMap, fontNames);
                            Edit(widgetRef).Set("Parent", parent);
                            root = parent;
                            for (int depth = 0; depth < 32 && Get(root) is PdfDict node && node.Get("Parent") is PdfRef up; depth++) root = up;
                        }
                        else if (widget.Get("Parent") is not null)
                        {
                            Edit(widgetRef).Remove("Parent"); // el que dejó PDFium apunta a otro objeto
                        }

                        if (!rootNumbers.Add(root.Number)) continue;
                        added.Add(root);
                        if (Get(root) is PdfDict rootDict && rootDict.Get("T") is PdfString title)
                        {
                            string name = title.Text;
                            if (renames.TryGetValue(name, out var renamed))
                            {
                                if (renamed != name) Edit(root).Set("T", PdfString.FromText(renamed));
                            }
                            else if (used.Contains(name))
                            {
                                int n = 2;
                                while (used.Contains($"{name}_{n}")) n++;
                                renames[name] = $"{name}_{n}";
                                used.Add($"{name}_{n}");
                                Edit(root).Set("T", PdfString.FromText($"{name}_{n}"));
                            }
                            else
                            {
                                renames[name] = name;
                                used.Add(name);
                            }
                        }
                    }
                    if (dropped)
                    {
                        if (annotsObj is PdfRef arrayRef) Replace(arrayRef, new PdfArray(keep));
                        else Edit(pageRef).Set("Annots", new PdfArray(keep));
                    }
                    FixPopups(pageRef);
                }
            }
            if (added.Count == 0) return;

            var newForm = form?.Clone() ?? new PdfDict();
            var fields = new PdfArray(roots.Concat(added));
            if (newForm.Get("Fields") is PdfRef fieldsRef) Replace(fieldsRef, fields);
            else newForm.Set("Fields", fields);
            var resources = (Get(newForm.Get("DR")) as PdfDict)?.Clone() ?? new PdfDict();
            var fonts = (Get(resources.Get("Font")) as PdfDict)?.Clone() ?? new PdfDict();
            foreach (string name in fontNames)
                if (fonts.Get(name) is null)
                    fonts.Set(name, apFonts.TryGetValue(name, out var font) ? font : StandardFont(name));
            resources.Set("Font", fonts);
            newForm.Set("DR", resources);
            if (newForm.Get("DA") is null) newForm.Set("DA", PdfString.FromAscii("/Helv 0 Tf 0 g"));
            if (formObj is PdfRef formRef) Replace(formRef, newForm);
            else Edit(_reader.CatalogRef).Set("AcroForm", newForm);
        }

        /// <summary>Widgets de una página, en orden (con su referencia si es un objeto aparte).</summary>
        private static List<(PdfRef Ref, PdfDict Dict)> Widgets(PdfDict? page, Func<PdfObj?, PdfObj?> resolve)
        {
            var list = new List<(PdfRef, PdfDict)>();
            if (resolve(page?.Get("Annots")) is PdfArray annots)
                foreach (var item in annots.Items)
                    if (item is PdfRef r && resolve(r) is PdfDict a && a.GetName("Subtype") == "Widget") list.Add((r, a));
            return list;
        }

        private static bool IsSignedSignature(PdfFileReader src, PdfDict widget)
        {
            string? type = null;
            bool signed = false;
            PdfDict? node = widget;
            for (int depth = 0; node is not null && depth < 32; depth++)
            {
                type ??= node.GetName("FT");
                signed |= src.Resolve(node.Get("V")) is PdfDict;
                node = src.Resolve(node.Get("Parent")) as PdfDict;
            }
            return type == "Sig" && signed;
        }

        /// <summary>Copia aquí un campo padre del PDF de origen (con su padre y sus hijos ya copiados).</summary>
        private PdfRef EnsureField(PdfFileReader src, PdfRef srcField, Dictionary<int, PdfRef> widgetMap,
            Dictionary<int, PdfRef> fieldMap, Dictionary<int, PdfRef> copyMap, HashSet<string> fontNames)
        {
            if (fieldMap.TryGetValue(srcField.Number, out var done)) return done;
            if (widgetMap.TryGetValue(srcField.Number, out var widget)) return widget;
            var dest = Add(PdfNull.Instance);
            fieldMap[srcField.Number] = dest;
            var original = src.Resolve(srcField) as PdfDict ?? new PdfDict();
            var copy = new PdfDict();
            foreach (var entry in original.Entries)
                if (entry.Key is not ("Kids" or "Parent" or "P"))
                    copy.Set(entry.Key, CopyValue(src, entry.Value, widgetMap, fieldMap, copyMap, 0));
            if (original.Get("Parent") is PdfRef parent)
                copy.Set("Parent", EnsureField(src, parent, widgetMap, fieldMap, copyMap, fontNames));
            var kids = new List<PdfObj>();
            if (src.Resolve(original.Get("Kids")) is PdfArray srcKids)
                foreach (var kid in srcKids.Items)
                {
                    if (kid is not PdfRef kidRef) continue;
                    if (widgetMap.TryGetValue(kidRef.Number, out var destWidget)) kids.Add(destWidget);
                    else if (src.Resolve(kidRef) is PdfDict child && child.GetName("Subtype") != "Widget")
                        kids.Add(EnsureField(src, kidRef, widgetMap, fieldMap, copyMap, fontNames));
                }
            copy.Set("Kids", new PdfArray(kids));
            Replace(dest, copy);
            CollectDa(copy.Get("DA"), fontNames);
            return dest;
        }

        /// <summary>Copia un valor del PDF de origen, con los objetos a los que remite (nunca páginas).</summary>
        private PdfObj CopyValue(PdfFileReader src, PdfObj value, Dictionary<int, PdfRef> widgetMap,
            Dictionary<int, PdfRef> fieldMap, Dictionary<int, PdfRef> copyMap, int depth)
        {
            if (depth > 30) return PdfNull.Instance;
            switch (value)
            {
                case PdfRef r:
                    if (widgetMap.TryGetValue(r.Number, out var w)) return w;
                    if (fieldMap.TryGetValue(r.Number, out var f)) return f;
                    if (copyMap.TryGetValue(r.Number, out var c)) return c;
                    var target = src.Resolve(r);
                    if (target is null || target is PdfDict { } page && page.GetName("Type") is "Page" or "Pages") return PdfNull.Instance;
                    var dest = Add(PdfNull.Instance);
                    copyMap[r.Number] = dest;
                    Replace(dest, CopyValue(src, target, widgetMap, fieldMap, copyMap, depth + 1));
                    return dest;
                case PdfDict d:
                    var dict = new PdfDict();
                    foreach (var entry in d.Entries) dict.Set(entry.Key, CopyValue(src, entry.Value, widgetMap, fieldMap, copyMap, depth + 1));
                    return dict;
                case PdfArray a:
                    return new PdfArray(a.Items.Select(x => CopyValue(src, x, widgetMap, fieldMap, copyMap, depth + 1)).ToList());
                case PdfStream s:
                    return new PdfStream((PdfDict)CopyValue(src, s.Dict, widgetMap, fieldMap, copyMap, depth + 1), s.Data);
                default:
                    return value;
            }
        }

        /// <summary>Las notas emergentes (Popup) también llevan /Parent: se apunta a la anotación que las usa.</summary>
        private void FixPopups(PdfRef pageRef)
        {
            if (Get(pageRef) is not PdfDict page || Get(page.Get("Annots")) is not PdfArray annots) return;
            var owners = new Dictionary<int, PdfRef>();
            foreach (var item in annots.Items)
                if (item is PdfRef r && Get(r) is PdfDict a && a.Get("Popup") is PdfRef popup) owners[popup.Number] = r;
            foreach (var item in annots.Items)
                if (item is PdfRef r && Get(r) is PdfDict a && a.GetName("Subtype") == "Popup" && a.Get("Parent") is PdfRef parent)
                {
                    if (owners.TryGetValue(r.Number, out var owner)) { if (owner.Number != parent.Number) Edit(r).Set("Parent", owner); }
                    else Edit(r).Remove("Parent");
                }
        }

        private void CollectDa(PdfObj? da, HashSet<string> names)
        {
            if (Get(da) is PdfString s)
                foreach (Match m in DaFont.Matches(s.Text)) names.Add(m.Groups[1].Value);
        }

        private void CollectApFonts(PdfDict widget, Dictionary<string, PdfObj> fonts)
        {
            if (Get(widget.Get("AP")) is not PdfDict ap) return;
            var normal = Get(ap.Get("N"));
            var streams = normal is PdfStream single ? new[] { single }
                : normal is PdfDict states ? states.Entries.Select(e => Get(e.Value)).OfType<PdfStream>().ToArray() : Array.Empty<PdfStream>();
            foreach (var stream in streams)
                if (Get(stream.Dict.Get("Resources")) is PdfDict res && Get(res.Get("Font")) is PdfDict f)
                    foreach (var entry in f.Entries) fonts.TryAdd(entry.Key, entry.Value);
        }

        private static PdfDict StandardFont(string name)
        {
            string baseFont = name switch
            {
                "ZaDb" => "ZapfDingbats", "Symb" => "Symbol", "HeBo" => "Helvetica-Bold", "HeOb" => "Helvetica-Oblique",
                "Cour" => "Courier", "CoBo" => "Courier-Bold", "TiRo" => "Times-Roman", "TiBo" => "Times-Bold", "TiIt" => "Times-Italic",
                _ => "Helvetica",
            };
            var font = new PdfDict();
            font.Set("Type", new PdfName("Font"));
            font.Set("Subtype", new PdfName("Type1"));
            font.Set("BaseFont", new PdfName(baseFont));
            if (baseFont is not ("ZapfDingbats" or "Symbol")) font.Set("Encoding", new PdfName("WinAnsiEncoding"));
            return font;
        }

        // ------------------------------------------------------------------ enlaces internos

        public void FixLinks(List<PdfRef> pages, IReadOnlyList<ImportedPdf> sources)
        {
            foreach (var source in sources)
            {
                var src = OpenSource(source);
                if (src is null) continue;
                var srcPages = src.GetPageRefs();
                var index = new Dictionary<int, int>();
                for (int i = 0; i < srcPages.Count; i++) index.TryAdd(srcPages[i].Number, i);
                int count = Math.Min(source.PageCount, srcPages.Count);
                for (int i = 0; i < count && source.PageOffset + i < pages.Count; i++)
                {
                    var srcLinks = Links(src, src.Resolve(srcPages[i]) as PdfDict);
                    if (srcLinks.Count == 0) continue;
                    var pageRef = pages[source.PageOffset + i];
                    if (Get(pageRef) is not PdfDict page) continue;
                    var annotsObj = page.Get("Annots");
                    if (Get(annotsObj) is not PdfArray annots) continue;
                    var targets = new List<int>();
                    for (int k = 0; k < annots.Items.Count; k++)
                        if (Get(annots.Items[k]) is PdfDict a && a.GetName("Subtype") == "Link") targets.Add(k);
                    if (targets.Count != srcLinks.Count) continue;

                    PdfArray? newArray = null;
                    for (int k = 0; k < targets.Count; k++)
                    {
                        var dest = Destination(src, srcLinks[k], index);
                        if (dest is null || dest.Value.Page >= source.PageCount || source.PageOffset + dest.Value.Page >= pages.Count) continue;
                        var item = annots.Items[targets[k]];
                        var link = item is PdfRef linkRef ? Edit(linkRef) : ((PdfDict)Get(item)!).Clone();
                        link.Remove("A");
                        link.Set("Dest", new PdfArray(new PdfObj[] { pages[source.PageOffset + dest.Value.Page] }.Concat(dest.Value.Tail)));
                        if (item is not PdfRef)
                        {
                            newArray ??= new PdfArray(annots.Items);
                            newArray.Items[targets[k]] = link;
                        }
                    }
                    if (newArray is not null)
                    {
                        if (annotsObj is PdfRef arrayRef) Replace(arrayRef, newArray);
                        else Edit(pageRef).Set("Annots", newArray);
                    }
                }
            }
        }

        private static PdfFileReader? OpenSource(ImportedPdf source)
        {
            try
            {
                var src = new PdfFileReader(source.Bytes);
                return src.IsEncrypted ? null : src;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static List<PdfDict> Links(PdfFileReader src, PdfDict? page)
        {
            var links = new List<PdfDict>();
            if (src.Resolve(page?.Get("Annots")) is PdfArray annots)
                foreach (var item in annots.Items)
                    if (src.Resolve(item) is PdfDict a && a.GetName("Subtype") == "Link") links.Add(a);
            return links;
        }

        /// <summary>Página de destino (dentro de su PDF) y el resto del destino (/XYZ x y zoom, /Fit…).</summary>
        private static (int Page, List<PdfObj> Tail)? Destination(PdfFileReader src, PdfDict item, Dictionary<int, int> index)
        {
            var d = item.Get("Dest");
            if (d is null && src.Resolve(item.Get("A")) is PdfDict action && action.GetName("S") == "GoTo") d = action.Get("D");
            var dest = src.Resolve(d);
            if (dest is PdfName or PdfString) dest = Named(src, dest);
            if (dest is PdfDict wrapper) dest = src.Resolve(wrapper.Get("D"));
            if (dest is not PdfArray array || array.Items.Count == 0) return null;
            int page = array.Items[0] switch
            {
                PdfRef r when index.TryGetValue(r.Number, out int i) => i,
                PdfNumber n => n.AsInt,
                _ => -1,
            };
            if (page < 0) return null;
            var rest = array.Items.Skip(1).Select(x => x is PdfRef ? PdfNull.Instance : src.Resolve(x) ?? PdfNull.Instance).ToList();
            if (rest.Count == 0) rest.Add(new PdfName("Fit"));
            return (page, rest);
        }

        private static PdfObj? Named(PdfFileReader src, PdfObj key)
        {
            string name = key is PdfName n ? n.Raw : System.Text.Encoding.Latin1.GetString(((PdfString)key).Bytes);
            var catalog = src.Catalog;
            if (key is PdfName && src.Resolve(catalog.Get("Dests")) is PdfDict dests && dests.Get(name) is { } old)
                return src.Resolve(old);
            if (src.Resolve(catalog.Get("Names")) is PdfDict names && src.Resolve(names.Get("Dests")) is PdfDict tree)
                return FindInTree(src, tree, name, 0);
            return null;
        }

        private static PdfObj? FindInTree(PdfFileReader src, PdfDict node, string name, int depth)
        {
            if (depth > 20) return null;
            if (src.Resolve(node.Get("Names")) is PdfArray pairs)
                for (int i = 0; i + 1 < pairs.Items.Count; i += 2)
                    if (src.Resolve(pairs.Items[i]) is PdfString s && System.Text.Encoding.Latin1.GetString(s.Bytes) == name)
                        return src.Resolve(pairs.Items[i + 1]);
            if (src.Resolve(node.Get("Kids")) is PdfArray kids)
                foreach (var kid in kids.Items)
                    if (src.Resolve(kid) is PdfDict child && FindInTree(src, child, name, depth + 1) is { } found)
                        return found;
            return null;
        }

        // ------------------------------------------------------------------ marcadores

        private sealed class Mark
        {
            public PdfObj Title = PdfString.FromText("");
            public PdfArray? Dest;
            public PdfDict? Action;
            public PdfObj? Color;
            public PdfObj? Style;
            public readonly List<Mark> Kids = new();
        }

        public void AddBookmarks(List<PdfRef> pages, IReadOnlyList<ImportedPdf> sources)
        {
            if (_reader.Catalog.Get("Outlines") is not null) return;
            var top = new List<Mark>();
            bool any = false;
            foreach (var source in sources)
            {
                if (source.PageOffset >= pages.Count) continue;
                var mark = new Mark
                {
                    Title = PdfString.FromText(source.Name),
                    Dest = new PdfArray(new PdfObj[] { pages[source.PageOffset], new PdfName("Fit") }),
                };
                var src = OpenSource(source);
                if (src is not null && src.Resolve(src.Catalog.Get("Outlines")) is PdfDict outlines)
                {
                    var srcPages = src.GetPageRefs();
                    var index = new Dictionary<int, int>();
                    for (int i = 0; i < srcPages.Count; i++) index.TryAdd(srcPages[i].Number, i);
                    ReadMarks(src, outlines.Get("First"), mark.Kids, pages, source, index, new HashSet<int>(), 0);
                    any |= mark.Kids.Count > 0;
                }
                top.Add(mark);
            }
            if (!any) return; // ningún archivo tenía marcadores: no se añaden

            var rootRef = Add(PdfNull.Instance);
            var (first, last) = WriteMarks(top, rootRef, open: true);
            var root = new PdfDict();
            root.Set("Type", new PdfName("Outlines"));
            root.Set("First", first);
            root.Set("Last", last);
            root.Set("Count", new PdfNumber(top.Count + top.Sum(m => m.Kids.Count)));
            Replace(rootRef, root);
            var catalog = Edit(_reader.CatalogRef);
            catalog.Set("Outlines", rootRef);
            catalog.Set("PageMode", new PdfName("UseOutlines"));
        }

        private void ReadMarks(PdfFileReader src, PdfObj? first, List<Mark> into, List<PdfRef> pages, ImportedPdf source,
            Dictionary<int, int> index, HashSet<int> seen, int depth)
        {
            if (depth > 16) return;
            for (var current = first; current is PdfRef r && seen.Add(r.Number) && seen.Count < 5000;)
            {
                if (src.Resolve(r) is not PdfDict item) break;
                var mark = new Mark { Title = src.Resolve(item.Get("Title")) is PdfString t ? t : PdfString.FromText("") };
                var dest = Destination(src, item, index);
                if (dest is not null && dest.Value.Page < source.PageCount && source.PageOffset + dest.Value.Page < pages.Count)
                    mark.Dest = new PdfArray(new PdfObj[] { pages[source.PageOffset + dest.Value.Page] }.Concat(dest.Value.Tail));
                else if (src.Resolve(item.Get("A")) is PdfDict action && action.GetName("S") == "URI" && src.Resolve(action.Get("URI")) is PdfString uri)
                {
                    mark.Action = new PdfDict();
                    mark.Action.Set("S", new PdfName("URI"));
                    mark.Action.Set("URI", uri);
                }
                if (src.Resolve(item.Get("C")) is PdfArray color) mark.Color = new PdfArray(color.Items.Where(c => c is PdfNumber));
                if (src.Resolve(item.Get("F")) is PdfNumber style) mark.Style = style;
                ReadMarks(src, item.Get("First"), mark.Kids, pages, source, index, seen, depth + 1);
                into.Add(mark);
                current = item.Get("Next");
            }
        }

        private (PdfRef First, PdfRef Last) WriteMarks(List<Mark> marks, PdfRef parent, bool open)
        {
            var refs = marks.Select(_ => Add(PdfNull.Instance)).ToList();
            for (int i = 0; i < marks.Count; i++)
            {
                var m = marks[i];
                var d = new PdfDict();
                d.Set("Title", m.Title);
                d.Set("Parent", parent);
                if (i > 0) d.Set("Prev", refs[i - 1]);
                if (i < marks.Count - 1) d.Set("Next", refs[i + 1]);
                if (m.Dest is not null) d.Set("Dest", m.Dest);
                else if (m.Action is not null) d.Set("A", m.Action);
                if (m.Color is not null) d.Set("C", m.Color);
                if (m.Style is not null) d.Set("F", m.Style);
                if (m.Kids.Count > 0)
                {
                    var (first, last) = WriteMarks(m.Kids, refs[i], open: false);
                    d.Set("First", first);
                    d.Set("Last", last);
                    // los de cada archivo, abiertos; los de dentro, cerrados
                    d.Set("Count", new PdfNumber(open ? m.Kids.Count : -m.Kids.Count));
                }
                Replace(refs[i], d);
            }
            return (refs[0], refs[^1]);
        }
    }
}
