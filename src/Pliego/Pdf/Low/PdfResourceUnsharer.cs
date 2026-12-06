namespace Pliego.Pdf.Low;

/// <summary>
/// Muchos PDF (los que hacen ReportLab, algunos escáneres, LibreOffice…) comparten entre todas las páginas el mismo
/// diccionario de recursos o de fuentes. La versión de PDFium que usa Pliego, al añadir texto en varias de esas
/// páginas (números de página, marca de agua, texto nuevo…), mezcla los nombres de las fuentes y el PDF guardado
/// usa fuentes que no están en sus recursos: Pliego lo ve bien, pero Acrobat, el navegador o la impresora no.
/// Antes de editar se da a cada página su propia copia de esos diccionarios (las fuentes en sí no se copian:
/// se siguen usando las mismas). Se hace como actualización incremental: el original queda intacto debajo.
/// </summary>
public static class PdfResourceUnsharer
{
    private static readonly string[] Categories = { "Font", "XObject", "ExtGState", "ColorSpace", "Pattern", "Shading", "Properties" };

    /// <summary>El PDF con los recursos separados por página, o null si no hacía falta (o no se puede hacer sin riesgo).</summary>
    public static byte[]? Unshare(byte[] pdf)
    {
        // Los firmados no se tocan: cualquier cambio, aunque sea incremental, se vería como «modificado tras firmar»
        if (System.Text.Encoding.Latin1.GetString(pdf).Contains("/ByteRange", StringComparison.Ordinal)) return null;
        var reader = new PdfFileReader(pdf);
        if (reader.IsEncrypted) return null;
        var pages = reader.GetPageRefs();
        if (pages.Count < 2) return null;

        var uses = new Dictionary<string, int>(StringComparer.Ordinal);
        void Count(string key) => uses[key] = uses.GetValueOrDefault(key) + 1;
        var info = new List<(PdfRef Ref, PdfDict Page, PdfDict? Resources, string ResourcesKey)>();
        foreach (var pageRef in pages)
        {
            if (reader.Resolve(pageRef) is not PdfDict page) continue;
            var (resources, key) = EffectiveResources(reader, page, pageRef);
            info.Add((pageRef, page, resources, key));
            if (resources is null) continue;
            Count("R" + key);
            foreach (string category in Categories)
                if (resources.Get(category) is PdfRef sub) Count($"{category}{sub.Number}");
        }
        if (!uses.Values.Any(n => n > 1)) return null;

        var updates = new List<(int Number, int Generation, PdfObj Object)>();
        foreach (var (pageRef, page, resources, _) in info)
        {
            if (resources is null) continue;
            var copy = new PdfDict();
            foreach (var entry in resources.Entries)
            {
                if (Array.IndexOf(Categories, entry.Key) >= 0 && reader.Resolve(entry.Value) is PdfDict sub)
                {
                    var subCopy = new PdfDict();
                    foreach (var item in sub.Entries) subCopy.Set(item.Key, item.Value);
                    copy.Set(entry.Key, subCopy);
                }
                else copy.Set(entry.Key, entry.Value);
            }
            var newPage = page.Clone();
            newPage.Set("Resources", copy);
            updates.Add((pageRef.Number, pageRef.Generation, newPage));
        }
        return updates.Count == 0 ? null : PdfSigner.AppendIncrementalUpdate(pdf, reader, updates, reader.Size);
    }

    /// <summary>Recursos que usa la página (propios o heredados del árbol de páginas) y una clave que identifica el objeto.</summary>
    private static (PdfDict? Resources, string Key) EffectiveResources(PdfFileReader reader, PdfDict page, PdfRef pageRef)
    {
        PdfDict? node = page;
        string owner = "p" + pageRef.Number;
        for (int depth = 0; node is not null && depth < 32; depth++)
        {
            var value = node.Get("Resources");
            if (value is not null)
            {
                string key = value is PdfRef r ? "o" + r.Number : owner; // directo: es de ese nodo
                return (reader.Resolve(value) as PdfDict, key);
            }
            var parent = node.Get("Parent");
            owner = parent is PdfRef pr ? "n" + pr.Number : owner;
            node = reader.Resolve(parent) as PdfDict;
        }
        return (null, owner);
    }
}
