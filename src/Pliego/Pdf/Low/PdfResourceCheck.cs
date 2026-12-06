using System.Text;
using System.Text.RegularExpressions;

namespace Pliego.Pdf.Low;

/// <summary>
/// Comprueba que cada fuente que usa el contenido de una página («/F1 12 Tf») está en sus recursos.
/// PDFium lo tolera, pero otros lectores (Acrobat, Poppler, impresoras) no dibujan ese texto.
/// </summary>
public static class PdfResourceCheck
{
    private static readonly Regex FontOperator = new(@"/([^\s/\[\]()<>{}%]+)\s+[-+]?[\d.]+\s+Tf\b", RegexOptions.Compiled);

    /// <summary>Lista «página: nombre» de las fuentes usadas que no están en los recursos (vacía si todo está bien).</summary>
    public static List<string> MissingFonts(byte[] pdf)
    {
        var problems = new List<string>();
        var reader = new PdfFileReader(pdf);
        var pages = reader.GetPageRefs();
        for (int i = 0; i < pages.Count; i++)
        {
            if (reader.Resolve(pages[i]) is not PdfDict page) continue;
            var fonts = FontsOf(reader, page);
            foreach (string name in UsedFonts(reader, page))
                if (!fonts.Contains(name)) problems.Add($"página {i + 1}: /{name}");
        }
        return problems;
    }

    /// <summary>
    /// Devuelve a los recursos las fuentes que el contenido aún nombra. PDFium, al rehacer el contenido de una página
    /// (números de página, marca de agua, texto nuevo…), quita de sus recursos las fuentes que no usa ningún texto,
    /// aunque el contenido original las siga nombrando en bloques vacíos («BT /F1 12 Tf ET», como los que pone
    /// ReportLab al empezar cada página). Poppler avisa y Acrobat puede decir que hay un error en la página.
    /// Se añade la fuente original si sigue en el archivo; si no, una Helvetica (esos bloques no dibujan nada).
    /// Es una actualización incremental; null si no hacía falta (o el PDF está firmado o cifrado: no se toca).
    /// </summary>
    public static byte[]? Repair(byte[] pdf, byte[]? original)
    {
        if (Encoding.Latin1.GetString(pdf).Contains("/ByteRange", StringComparison.Ordinal)) return null;
        var reader = new PdfFileReader(pdf);
        if (reader.IsEncrypted) return null;
        var pages = reader.GetPageRefs();
        PdfFileReader? before = null;
        List<PdfRef>? beforePages = null;
        try
        {
            if (original is not null)
            {
                before = new PdfFileReader(original);
                beforePages = before.IsEncrypted ? null : before.GetPageRefs();
            }
        }
        catch (Exception)
        {
            beforePages = null;
        }

        var updates = new List<(int, int, PdfObj)>();
        for (int i = 0; i < pages.Count; i++)
        {
            if (reader.Resolve(pages[i]) is not PdfDict page) continue;
            var present = FontsOf(reader, page);
            var missing = UsedFonts(reader, page).Where(n => !present.Contains(n)).ToList();
            if (missing.Count == 0) continue;
            var resources = (EffectiveResources(reader, page) ?? new PdfDict()).Clone();
            var fonts = (reader.Resolve(resources.Get("Font")) as PdfDict)?.Clone() ?? new PdfDict();
            foreach (string name in missing)
            {
                PdfObj? font = null;
                if (before is not null && beforePages is not null && i < beforePages.Count &&
                    before.Resolve(beforePages[i]) is PdfDict old &&
                    before.Resolve(EffectiveResources(before, old)?.Get("Font")) is PdfDict oldFonts &&
                    oldFonts.Get(name) is PdfRef oldRef &&
                    reader.Resolve(oldRef) is PdfDict same && same.GetName("Type") == "Font" &&
                    same.GetName("BaseFont") == (before.Resolve(oldRef) as PdfDict)?.GetName("BaseFont"))
                    font = oldRef;
                fonts.Set(name, font ?? Helvetica());
            }
            resources.Set("Font", fonts);
            var newPage = page.Clone();
            newPage.Set("Resources", resources);
            updates.Add((pages[i].Number, pages[i].Generation, newPage));
        }
        return updates.Count == 0 ? null : PdfSigner.AppendIncrementalUpdate(pdf, reader, updates, reader.Size);
    }

    private static PdfDict Helvetica()
    {
        var font = new PdfDict();
        font.Set("Type", new PdfName("Font"));
        font.Set("Subtype", new PdfName("Type1"));
        font.Set("BaseFont", new PdfName("Helvetica"));
        font.Set("Encoding", new PdfName("WinAnsiEncoding"));
        return font;
    }

    private static PdfDict? EffectiveResources(PdfFileReader reader, PdfDict page)
    {
        PdfDict? node = page;
        for (int depth = 0; node is not null && depth < 32; depth++)
        {
            if (reader.Resolve(node.Get("Resources")) is PdfDict resources) return resources;
            node = reader.Resolve(node.Get("Parent")) as PdfDict;
        }
        return null;
    }

    private static HashSet<string> FontsOf(PdfFileReader reader, PdfDict page)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        PdfDict? node = page;
        for (int depth = 0; node is not null && depth < 32; depth++)
        {
            if (reader.Resolve(node.Get("Resources")) is PdfDict resources)
            {
                if (reader.Resolve(resources.Get("Font")) is PdfDict fonts)
                    foreach (var entry in fonts.Entries) names.Add(entry.Key);
                return names; // los recursos de la página sustituyen a los heredados
            }
            node = reader.Resolve(node.Get("Parent")) as PdfDict;
        }
        return names;
    }

    private static IEnumerable<string> UsedFonts(PdfFileReader reader, PdfDict page)
    {
        var streams = new List<PdfStream>();
        switch (reader.Resolve(page.Get("Contents")))
        {
            case PdfStream s:
                streams.Add(s);
                break;
            case PdfArray array:
                foreach (var item in array.Items)
                    if (reader.Resolve(item) is PdfStream part) streams.Add(part);
                break;
        }
        var text = new StringBuilder();
        foreach (var stream in streams) text.Append(Encoding.Latin1.GetString(reader.Decode(stream))).Append('\n');
        return FontOperator.Matches(text.ToString()).Select(m => m.Groups[1].Value).Distinct();
    }
}
