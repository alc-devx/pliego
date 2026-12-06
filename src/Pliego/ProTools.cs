using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pliego.Pdf;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;
using WinRect = Windows.Foundation.Rect;
using Size = System.Windows.Size;
using OcrWord = Pliego.Pdf.OcrWord;

namespace Pliego;

/// <summary>
/// Reconocimiento de texto (OCR) con el motor que trae Windows 10 y 11: no hace falta instalar nada ni enviar
/// los documentos a internet. Usa el idioma español si está instalado (en un Windows en español lo está).
/// </summary>
public static class OcrService
{
    public static OcrEngine? CreateEngine() =>
        OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("es")) ?? OcrEngine.TryCreateFromUserProfileLanguages();

    /// <summary>Resolución a la que se dibuja la página para leerla (300 ppp, sin pasar del máximo del motor).</summary>
    public static double DpiFor(Size pagePoints)
    {
        double longest = Math.Max(pagePoints.Width, pagePoints.Height) / 72.0;
        double max = Math.Max(1000, OcrEngine.MaxImageDimension - 16);
        return Math.Max(72, Math.Min(300, max / Math.Max(0.1, longest)));
    }

    /// <summary>
    /// Reconoce el texto de la página. Si sale poco texto legible prueba la página girada (escaneos de lado o del revés)
    /// y se queda con la orientación que mejor se lee.
    /// </summary>
    public static async Task<List<OcrWord>> RecognizeAsync(OcrEngine engine, BitmapSource page)
    {
        var best = await RecognizeTurnedAsync(engine, page, 0);
        int bestScore = Score(best);
        if (bestScore >= 60 && Quality(best) >= 0.6) return best;
        foreach (int quarter in new[] { 1, 3, 2 })
        {
            var turned = await RecognizeTurnedAsync(engine, page, quarter);
            int score = Score(turned);
            if (score > bestScore * 1.3 + 5)
            {
                best = turned;
                bestScore = score;
            }
        }
        return best;
    }

    private static async Task<List<OcrWord>> RecognizeTurnedAsync(OcrEngine engine, BitmapSource page, int quarter)
    {
        BitmapSource source = quarter == 0 ? page : new TransformedBitmap(page, new RotateTransform(90 * quarter));
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
        var pixels = new byte[stride * h];
        bgra.CopyPixels(pixels, stride, 0);
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(CryptographicBuffer.CreateFromByteArray(pixels),
            BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(bitmap);
        var words = new List<OcrWord>();
        foreach (var line in result.Lines)
            foreach (var word in line.Words)
            {
                WinRect r = word.BoundingRect;
                double x = r.X / w, y = r.Y / h, rw = r.Width / w, rh = r.Height / h;
                // del recuadro en la imagen girada al recuadro en la página tal como está
                var box = quarter switch
                {
                    1 => new System.Windows.Rect(y, 1 - x - rw, rh, rw),
                    2 => new System.Windows.Rect(1 - x - rw, 1 - y - rh, rw, rh),
                    3 => new System.Windows.Rect(1 - y - rh, x, rh, rw),
                    _ => new System.Windows.Rect(x, y, rw, rh),
                };
                words.Add(new OcrWord(word.Text, box, quarter));
            }
        return words;
    }

    /// <summary>Fracción de palabras que parecen texto de verdad (palabras con vocales, números, fechas, importes).</summary>
    public static double Quality(IReadOnlyList<OcrWord> words) =>
        words.Count == 0 ? 0 : words.Count(w => Readable(w.Text)) / (double)words.Count;

    private static int Score(IReadOnlyList<OcrWord> words) => words.Where(w => Readable(w.Text)).Sum(w => Clean(w.Text).Length);

    private static string Clean(string word) => word.Trim('.', ',', ';', ':', '(', ')', '¿', '?', '¡', '!', '«', '»', '"', '\'', '-', '–', '—');

    private static bool Readable(string word)
    {
        string w = Clean(word);
        if (w.Length < 2) return false;
        if (w.All(char.IsLetter))
            return w.Length <= 3 ? w.Any(c => "aeiouáéíóúAEIOUÁÉÍÓÚyY".Contains(c)) : w.Count(c => "aeiouáéíóüúAEIOUÁÉÍÓÚÜ".Contains(c)) * 6 >= w.Length;
        return w.Count(char.IsDigit) >= 2 && w.All(c => char.IsDigit(c) || ".,/-:%€$".Contains(c));
    }
}

/// <summary>
/// PDF a Word. Si el equipo tiene Microsoft Word se usa su conversión (la de mejor calidad: mantiene tablas,
/// columnas e imágenes). Si no, Pliego crea un .docx sencillo con el texto de cada página, página a página.
/// </summary>
public static class WordExporter
{
    public static bool WordInstalled => Type.GetTypeFromProgID("Word.Application") is not null;

    /// <summary>
    /// Devuelve qué método se ha usado ("Word" o "Pliego"). Si Word no termina a tiempo (por ejemplo, porque
    /// enseña algún aviso), se cierra el Word que se abrió para esto y se crea el .docx de Pliego.
    /// </summary>
    public static async Task<string> ExportAsync(string pdfPath, IReadOnlyList<string> pageTexts, string docxPath, TimeSpan timeout)
    {
        if (WordInstalled)
        {
            var before = WordProcessIds();
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try { done.TrySetResult(TryWord(pdfPath, docxPath)); }
                catch (Exception) { done.TrySetResult(false); }
            }) { IsBackground = true, Name = "PDF a Word" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (await Task.WhenAny(done.Task, Task.Delay(timeout)).ConfigureAwait(false) == done.Task)
            {
                if (done.Task.Result) return "Word";
            }
            else
            {
                Logger.Info("Word no terminó la conversión a tiempo: se cierra y se usa el .docx de Pliego");
                foreach (var process in System.Diagnostics.Process.GetProcessesByName("WINWORD"))
                {
                    try { if (!before.Contains(process.Id)) process.Kill(); }
                    catch (Exception) { /* ya se cerró */ }
                    finally { process.Dispose(); }
                }
            }
        }
        await Task.Run(() => WriteSimpleDocx(pageTexts, docxPath)).ConfigureAwait(false);
        return "Pliego";
    }

    private static HashSet<int> WordProcessIds()
    {
        var ids = new HashSet<int>();
        foreach (var process in System.Diagnostics.Process.GetProcessesByName("WINWORD"))
        {
            ids.Add(process.Id);
            process.Dispose();
        }
        return ids;
    }

    /// <summary>
    /// Word enseña siempre «Word convertirá el PDF en un documento editable…» y espera un clic, aunque nadie vea
    /// la ventana. Se desactiva ese aviso solo mientras dura la conversión y luego se deja como estaba.
    /// </summary>
    private static Action SilenceConvertWarning(string version)
    {
        string path = $@"Software\Microsoft\Office\{version}\Word\Options";
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(path);
            object? previous = key.GetValue("DisableConvertPdfWarning");
            key.SetValue("DisableConvertPdfWarning", 1, Microsoft.Win32.RegistryValueKind.DWord);
            return () =>
            {
                try
                {
                    using var restore = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(path);
                    if (previous is null) restore.DeleteValue("DisableConvertPdfWarning", false);
                    else restore.SetValue("DisableConvertPdfWarning", previous);
                }
                catch (Exception) { /* no importa */ }
            };
        }
        catch (Exception)
        {
            return () => { };
        }
    }

    private static bool TryWord(string pdfPath, string docxPath)
    {
        dynamic? word = null, doc = null;
        Action restore = () => { };
        try
        {
            word = Activator.CreateInstance(Type.GetTypeFromProgID("Word.Application")!);
            word!.Visible = false;
            word.DisplayAlerts = 0;
            restore = SilenceConvertWarning((string)word.Version);
            // Open(FileName, ConfirmConversions, ReadOnly, AddToRecentFiles)
            doc = word.Documents.Open(pdfPath, false, true, false);
            doc.SaveAs2(docxPath, 16); // wdFormatDocumentDefault (.docx)
            doc.Close(false);
            return File.Exists(docxPath);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "PDF a Word con Microsoft Word");
            return false;
        }
        finally
        {
            restore();
            try { word?.Quit(false); } catch (Exception) { /* nada */ }
            Release(doc);
            Release(word);
        }
    }

    private static void Release(object? com)
    {
        try
        {
            if (com is not null && Marshal.IsComObject(com)) Marshal.FinalReleaseComObject(com);
        }
        catch (Exception)
        {
            // nada
        }
    }

    /// <summary>.docx mínimo y válido: un párrafo por línea de texto y un salto de página entre páginas.</summary>
    public static void WriteSimpleDocx(IReadOnlyList<string> pageTexts, string path)
    {
        var body = new StringBuilder();
        for (int i = 0; i < pageTexts.Count; i++)
        {
            foreach (string raw in pageTexts[i].Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.TrimEnd();
                body.Append(line.Length == 0
                    ? "<w:p/>"
                    : $"<w:p><w:r><w:t xml:space=\"preserve\">{SecurityElement.Escape(Clean(line))}</w:t></w:r></w:p>");
            }
            if (i < pageTexts.Count - 1) body.Append("<w:p><w:r><w:br w:type=\"page\"/></w:r></w:p>");
        }
        string tmp = path + ".tmp";
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            void Add(string name, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(xml);
            }
            Add("[Content_Types].xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
            Add("_rels/.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
            Add("word/document.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" +
                body + "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1417\" w:right=\"1701\" w:bottom=\"1417\" w:left=\"1701\" w:header=\"708\" w:footer=\"708\" w:gutter=\"0\"/></w:sectPr></w:body></w:document>");
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static string Clean(string text) => new(text.Where(c => c == '\t' || c >= ' ').ToArray());
}

/// <summary>Comparación de dos textos palabra a palabra (lo que se ha quitado y lo que se ha añadido).</summary>
public static class TextDiff
{
    public enum Kind { Same, Removed, Added }

    public static List<(Kind Kind, string Text)> Words(string before, string after)
    {
        string[] a = Split(before), b = Split(after);
        // Con textos muy largos, por líneas (el cálculo palabra a palabra crecería demasiado)
        if ((long)a.Length * b.Length > 4_000_000)
        {
            a = before.Replace("\r", "").Split('\n');
            b = after.Replace("\r", "").Split('\n');
        }
        int n = a.Length, m = b.Length;
        var lcs = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        var result = new List<(Kind, string)>();
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (a[x] == b[y])
            {
                result.Add((Kind.Same, a[x]));
                x++;
                y++;
            }
            else if (lcs[x + 1, y] >= lcs[x, y + 1]) result.Add((Kind.Removed, a[x++]));
            else result.Add((Kind.Added, b[y++]));
        }
        while (x < n) result.Add((Kind.Removed, a[x++]));
        while (y < m) result.Add((Kind.Added, b[y++]));
        return result;
    }

    private static string[] Split(string text) =>
        text.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
}
