using Pliego.Pdf;

namespace Pliego.Diagnostics;

/// <summary>
/// Prueba de combinar paso a paso, apuntando cada paso antes de hacerlo (si el proceso muere, la última línea dice dónde):
/// Pliego.exe --probar-combinar &lt;registro&gt; a.pdf b.pdf…
/// </summary>
public static class MergeProbe
{
    public static int Run(string log, IReadOnlyList<string> files)
    {
        File.WriteAllText(log, "");
        void Step(string s) => File.AppendAllText(log, s + Environment.NewLine);
        try
        {
            var merged = PdfDocument.CreateEmpty();
            int at = 0;
            foreach (string file in files)
            {
                Step("importar " + Path.GetFileName(file));
                at += merged.InsertDocument(file, at, null);
                Step("  paginas=" + at);
            }
            Step("completar");
            var rebuilt = merged.CompleteImports(bookmarks: true);
            if (rebuilt is not null) merged.Dispose();
            using var doc = rebuilt ?? merged;
            Step("  reconstruido=" + (rebuilt is not null));
            Step("HasForm");
            Step("  " + doc.HasForm);
            for (int i = 0; i < doc.PageCount; i++)
            {
                Step($"dibujar {i}");
                doc.RenderPage(i, 300, 420);
                Step($"campos {i}");
                Step("  " + doc.GetFormFields(i).Count);
                Step($"texto {i}");
                doc.GetPageText(i);
            }
            Step("guardar");
            Step("  bytes=" + doc.SaveToBytes().Length);
            if (Environment.GetEnvironmentVariable("PLIEGO_PROBE_OUT") is { Length: > 0 } outPath) doc.Save(outPath);
            Step("FIN");
            return 0;
        }
        catch (Exception ex)
        {
            Step("EXCEPCIÓN " + ex);
            return 2;
        }
    }
}
