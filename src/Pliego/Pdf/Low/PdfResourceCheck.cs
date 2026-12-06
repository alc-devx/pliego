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
