using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using Pliego.Pdf.Low;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pliego.Pdf;

namespace Pliego.Diagnostics;

/// <summary>
/// Autoprueba del motor: Pliego.exe --selftest &lt;carpeta&gt;
/// Genera PDFs e imágenes de prueba, ejecuta todas las operaciones y escribe report.txt.
/// Devuelve 0 si todo pasa.
/// </summary>
internal static class SelfTest
{
    public static int Run(string outputFolder)
    {
        Directory.CreateDirectory(outputFolder);
        var report = new StringBuilder();
        int failures = 0;

        void Check(string name, bool ok, string detail = "")
        {
            report.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}  {detail}".TrimEnd());
            if (!ok) failures++;
        }

        string P(string name) => Path.Combine(outputFolder, name);

        try
        {
            string sample = P("muestra.pdf");
            SamplePdf.Write(sample, 5);

            using (var doc = PdfDocument.Open(sample))
            {
                Check("abrir", doc.PageCount == 5, $"páginas={doc.PageCount}");

                var size = doc.GetPageSize(0);
                Check("tamaño A4", Math.Abs(size.Width - 595) < 1 && Math.Abs(size.Height - 842) < 1, $"{size.Width}x{size.Height}");

                var render = doc.RenderPage(0, 595, 842);
                Check("renderizar", render is not null && HasInk(render));

                var hits = doc.Search("contrato", false, CancellationToken.None);
                Check("buscar", hits.Count == 2 && hits.All(h => h.Rects.Count > 0 && h.Rects.All(IsNormalized)),
                    $"resultados={hits.Count} páginas={string.Join(",", hits.Select(h => h.PageIndex + 1))}");

                Check("buscar distinguiendo mayúsculas", doc.Search("CONTRATO", true, CancellationToken.None).Count == 0);

                bool moved = doc.MovePages(new[] { 4 }, 0);
                Check("mover página", moved && FirstPageWith(doc, "Pagina 5") == 0, $"pág. con 'Pagina 5'={FirstPageWith(doc, "Pagina 5") + 1}");

                doc.DeletePages(new[] { 1 });
                Check("eliminar página", doc.PageCount == 4 && FirstPageWith(doc, "Pagina 1") == -1, $"páginas={doc.PageCount}");

                doc.RotatePages(new[] { 0 }, 1);
                var rotated = doc.GetPageSize(0);
                Check("girar página", rotated.Width > rotated.Height, $"{rotated.Width}x{rotated.Height}");

                int inserted = doc.InsertDocument(sample, doc.PageCount, null);
                Check("insertar PDF", inserted == 5 && doc.PageCount == 9, $"páginas={doc.PageCount}");

                string png = P("imagen.png");
                string jpg = P("foto.jpg");
                WriteTestImage(png, jpeg: false);
                WriteTestImage(jpg, jpeg: true);
                var images = new[] { ImageImport.Prepare(png), ImageImport.Prepare(jpg) };
                Check("preparar imágenes", images[0].Pixels is not null && images[1].Jpeg is not null);
                doc.InsertImages(images, doc.PageCount);
                Check("insertar imágenes", doc.PageCount == 11, $"páginas={doc.PageCount}");

                var pngPage = doc.RenderPage(9, 300, 212);
                var jpgPage = doc.RenderPage(10, 300, 212);
                Check("renderizar imágenes", pngPage is not null && HasInk(pngPage) && jpgPage is not null && HasInk(jpgPage));

                string extracted = P("extraido.pdf");
                doc.ExtractPages(new[] { 0, 1 }, extracted);
                using (var check = PdfDocument.Open(extracted))
                    Check("extraer páginas", check.PageCount == 2, $"páginas={check.PageCount}");

                string saved = P("guardado.pdf");
                doc.Save(saved);
                Check("guardar", File.Exists(saved) && !doc.IsModified);
            }

            using (var reopened = PdfDocument.Open(P("guardado.pdf")))
            {
                Check("reabrir guardado", reopened.PageCount == 11, $"páginas={reopened.PageCount}");
                var size = reopened.GetPageSize(0);
                Check("giro guardado", size.Width > size.Height);
                int hits = reopened.Search("contrato", false, CancellationToken.None).Count;
                Check("texto conservado", hits == 4, $"resultados={hits}");
                var img = reopened.RenderPage(10, 300, 212);
                Check("imagen conservada", img is not null && HasInk(img));
            }

            string inPlace = P("en_sitio.pdf");
            File.Copy(sample, inPlace, overwrite: true);
            using (var doc = PdfDocument.Open(inPlace))
            {
                doc.DeletePages(new[] { 0 });
                doc.Save(inPlace);
            }
            using (var doc = PdfDocument.Open(inPlace))
                Check("guardar encima del original", doc.PageCount == 4, $"páginas={doc.PageCount}");

            string fromImages = P("desde_imagenes.pdf");
            using (var doc = PdfDocument.CreateEmpty())
            {
                doc.InsertImages(new[] { ImageImport.Prepare(P("foto.jpg")), ImageImport.Prepare(P("imagen.png")) }, 0);
                doc.Save(fromImages);
            }
            using (var doc = PdfDocument.Open(fromImages))
            {
                var size = doc.GetPageSize(0);
                Check("nuevo PDF desde imágenes", doc.PageCount == 2 && size.Width > size.Height,
                    $"páginas={doc.PageCount} tamaño={size.Width:0}x{size.Height:0} bytes={new FileInfo(fromImages).Length}");
            }

            string bad = P("no_es_pdf.pdf");
            File.WriteAllText(bad, "esto no es un PDF");
            try
            {
                using var doc = PdfDocument.Open(bad);
                Check("rechazar archivo no válido", false);
            }
            catch (PdfOpenException ex)
            {
                Check("rechazar archivo no válido", true, ex.Message);
            }

            string many = P("largo.pdf");
            SamplePdf.Write(many, 300);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using (var doc = PdfDocument.Open(many))
            {
                for (int i = 0; i < 20; i++) doc.RenderPage(i, 800, 1131);
                int hits = doc.Search("contrato", false, CancellationToken.None).Count;
                watch.Stop();
                Check("documento de 300 páginas", doc.PageCount == 300 && hits == 2,
                    $"20 páginas + búsqueda en {watch.ElapsedMilliseconds} ms");
            }

            RunEditingTests(outputFolder, (n, ok, d) => Check(n, ok, d));
            RunParagraphTests(outputFolder, (n, ok, d) => Check(n, ok, d));
            RunSigningTests(outputFolder, (n, ok, d) => Check(n, ok, d));
            RunCertificateTests((n, ok, d) => Check(n, ok, d), text => report.AppendLine("INFO  " + text));
            RunPreviewTests(outputFolder, (n, ok, d) => Check(n, ok, d));
            RunFormTests(outputFolder, (n, ok, d) => Check(n, ok, d));
            RunCommentAndTableTests(outputFolder, (n, ok, d) => Check(n, ok, d));
            RunMarkTests(outputFolder, (n, ok, d) => Check(n, ok, d));
            RunProTests(outputFolder, (n, ok, d) => Check(n, ok, d));
            RunRealDocumentTests(outputFolder, (n, ok, d) => Check(n, ok, d), text => report.AppendLine("INFO  " + text));
            RunWindows10ReportTests(outputFolder, (n, ok, d) => Check(n, ok, d), text => report.AppendLine("INFO  " + text));
            RunInputParsingTests((n, ok, d) => Check(n, ok, d));
            RunOfficeTest(outputFolder, (n, ok, d) => Check(n, ok, d), text => report.AppendLine("INFO  " + text));
            try
            {
                var printers = PrintWindow.ListPrinters();
                report.AppendLine("INFO  impresoras: " + (printers.Count == 0 ? "(ninguna)" : string.Join(" | ", printers.Select(p => p.Name + (p.IsDefault ? " (predeterminada)" : "")))));
            }
            catch (Exception ex)
            {
                report.AppendLine("INFO  impresoras: error " + ex.GetType().Name + ": " + ex.Message);
            }
        }
        catch (Exception ex)
        {
            failures++;
            report.AppendLine("EXCEPCIÓN  " + ex);
        }

        report.AppendLine(failures == 0 ? "RESULTADO: OK" : $"RESULTADO: {failures} FALLOS");
        File.WriteAllText(Path.Combine(outputFolder, "report.txt"), report.ToString(), Encoding.UTF8);
        return failures == 0 ? 0 : 1;
    }

    /// <summary>Excel a PDF: una tabla ancha debe salir en horizontal y sin cortar columnas (si hay Office o LibreOffice).</summary>
    private static void RunOfficeTest(string folder, Action<string, bool, string> check, Action<string> info)
    {
        string? engine = OfficeConverter.AvailableEngine();
        if (engine is null)
        {
            info("Excel a PDF: no hay Office ni LibreOffice en este equipo (no se prueba)");
            return;
        }
        string csv = Path.Combine(folder, "tabla_ancha.csv");
        var rows = new StringBuilder();
        rows.AppendLine(string.Join(";", Enumerable.Range(1, 18).Select(c => $"Columna {c}")));
        for (int r = 1; r <= 30; r++) rows.AppendLine(string.Join(";", Enumerable.Range(1, 18).Select(c => (r * c).ToString())));
        File.WriteAllText(csv, rows.ToString(), new UTF8Encoding(true));
        string output = Path.Combine(folder, "tabla_ancha.pdf");
        if (File.Exists(output)) File.Delete(output);
        try
        {
            OfficeConverter.ConvertAsync(csv, output, TimeSpan.FromMinutes(2)).GetAwaiter().GetResult();
            using var doc = PdfDocument.Open(output);
            var size = doc.GetPageSize(0);
            check("Excel a PDF sin cortar columnas", doc.PageCount == 1 && size.Width > size.Height,
                $"{engine}: páginas={doc.PageCount} {size.Width:0}x{size.Height:0}");
        }
        catch (Exception ex)
        {
            info($"Excel a PDF ({engine}) no se pudo probar aquí: {(ex.InnerException ?? ex).Message}");
        }
    }

    /// <summary>Lo que escribe el usuario: rangos de páginas al imprimir y zoom a mano.</summary>
    private static void RunInputParsingTests(Action<string, bool, string> check)
    {
        var pages = PrintWindow.ParseRanges("1-3, 5, 8-", 10);
        check("rangos de páginas", pages.SequenceEqual(new[] { 0, 1, 2, 4, 7, 8, 9 }), string.Join(",", pages));
        var odd = PrintWindow.ParseRanges("4-2; 2; 40; x", 6);
        check("rangos al revés y repetidos", odd.SequenceEqual(new[] { 1, 2, 3 }), string.Join(",", odd));
        bool z1 = MainWindow.TryParseZoom("135", out double a);
        bool z2 = MainWindow.TryParseZoom("150 %", out double b);
        bool z3 = MainWindow.TryParseZoom("2x", out double c);
        bool z4 = MainWindow.TryParseZoom("87,5%", out double d);
        bool z5 = MainWindow.TryParseZoom("mucho", out _);
        check("zoom escrito a mano", z1 && z2 && z3 && z4 && !z5 && Math.Abs(a - 1.35) < 1e-9 && Math.Abs(b - 1.5) < 1e-9 &&
                                     Math.Abs(c - 2) < 1e-9 && Math.Abs(d - 0.875) < 1e-9,
            $"{a} {b} {c} {d}");
    }

    // ------------------------------------------------------------------ edición

    private static void RunEditingTests(string folder, Action<string, bool, string> check)
    {
        string sample = Path.Combine(folder, "muestra.pdf");
        string edited = Path.Combine(folder, "editado.pdf");
        using (var doc = PdfDocument.Open(sample))
        {
            // "Pagina 1 de prueba" está en x=72, línea base y=760, 28 pt
            var info = doc.FindTextObject(0, 100.0 / 595, (842.0 - 770) / 842);
            check("editar: localizar texto", info is not null && info.Text.Contains("Pagina 1"), $"texto='{info?.Text}'");
            if (info is null) return;

            doc.ReplaceText(0, info.ObjectIndex, "Factura editada");
            int newHits = doc.Search("Factura editada", true, CancellationToken.None).Count(h => h.PageIndex == 0);
            int oldHits = doc.Search("Pagina 1 de prueba", true, CancellationToken.None).Count;
            check("editar: cambiar texto", newHits == 1 && oldHits == 0, $"nuevo={newHits} antiguo={oldHits}");

            var second = doc.FindTextObject(0, 100.0 / 595, (842.0 - 724) / 842);
            if (second is not null) doc.ReplaceText(0, second.ObjectIndex, "");
            check("editar: borrar texto", second is not null &&
                doc.Search("autoprueba", true, CancellationToken.None).All(h => h.PageIndex != 0), "");

            doc.AddText(1, 0.1, 0.6, "Texto nuevo con ñandú y acción", 14, FontChoice.Sans, bold: true);
            var added = doc.Search("ñandú", true, CancellationToken.None);
            check("añadir texto con acentos", added.Count == 1 && added[0].PageIndex == 1, $"resultados={added.Count}");

            var before = doc.RenderPage(2, 595, 842)!;
            doc.PlaceImage(2, ImageImport.LoadForPlacement(Path.Combine(folder, "imagen.png")), 0.1, 0.6, 0.3, 0.2);
            var after = doc.RenderPage(2, 595, 842)!;
            int inkBefore = InkIn(before, 0.12, 0.62, 0.38, 0.78);
            int inkAfter = InkIn(after, 0.12, 0.62, 0.38, 0.78);
            check("colocar imagen", inkBefore < 50 && inkAfter > 500, $"tinta antes={inkBefore} después={inkAfter}");

            // Seleccionar, mover, escalar, extraer y borrar imágenes
            var images = doc.GetImageObjects(2);
            var placed = images.FirstOrDefault(i => Math.Abs(i.Bounds.X - 0.1) < 0.02 && Math.Abs(i.Bounds.Y - 0.6) < 0.02);
            check("localizar imagen", placed is not null, $"imágenes={images.Count} {string.Join(";", images.Select(i => i.Bounds))}");
            if (placed is not null)
            {
                doc.MoveObjects(2, new[] { placed.Index }, new Point(0.2, 0.7), new Point(0.4, 0.7));
                var moved = doc.GetImageObjects(2).OrderBy(i => Math.Abs(i.Bounds.X - 0.3)).First();
                check("mover imagen", Math.Abs(moved.Bounds.X - 0.3) < 0.01 && Math.Abs(moved.Bounds.Y - 0.6) < 0.01, $"{moved.Bounds}");

                doc.ScaleObjects(2, new[] { moved.Index }, new Point(moved.Bounds.Left, moved.Bounds.Top), 0.5);
                var scaled = doc.GetImageObjects(2).OrderBy(i => Math.Abs(i.Bounds.X - 0.3)).First();
                check("cambiar tamaño de imagen", Math.Abs(scaled.Bounds.Width - moved.Bounds.Width / 2) < 0.01 &&
                                                  Math.Abs(scaled.Bounds.Top - moved.Bounds.Top) < 0.01, $"{scaled.Bounds}");

                var extracted = doc.GetImageBitmap(2, scaled.Index);
                check("extraer imagen", extracted is not null && extracted.PixelWidth > 100, $"{extracted?.PixelWidth}x{extracted?.PixelHeight}");

                int imageCount = doc.GetImageObjects(2).Count;
                doc.DeleteObjects(2, new[] { scaled.Index });
                check("borrar imagen", doc.GetImageObjects(2).Count == imageCount - 1, "");
                doc.PlaceImage(2, ImageImport.LoadForPlacement(Path.Combine(folder, "imagen.png")), 0.1, 0.6, 0.3, 0.2);
                RunImageTransformTests(doc, folder, check);
            }

            var hiRes = doc.RenderPageAtDpi(0, 150);
            check("renderizar a 150 ppp (imprimir/exportar)", hiRes is not null && Math.Abs(hiRes.PixelWidth - 1240) <= 2,
                $"{hiRes?.PixelWidth}x{hiRes?.PixelHeight}");

            doc.Save(edited);
        }
        using (var reopened = PdfDocument.Open(edited))
        {
            bool ok = reopened.Search("Factura editada", true, CancellationToken.None).Count == 1 &&
                      reopened.Search("ñandú", true, CancellationToken.None).Count == 1;
            check("edición guardada", ok, "");
        }
    }

    // ------------------------------------------------------------------ párrafos

    private static void RunParagraphTests(string folder, Action<string, bool, string> check)
    {
        string path = Path.Combine(folder, "parrafos.pdf");
        SamplePdf.WriteParagraphs(path);
        using var doc = PdfDocument.Open(path);

        var blocks = doc.GetTextBlocks(0);
        var first = blocks.FirstOrDefault(b => b.Text.Contains("primera linea"));
        var second = blocks.FirstOrDefault(b => b.Text.Contains("Segundo parrafo"));
        var title = blocks.FirstOrDefault(b => b.Text.Contains("Titulo centrado"));
        check("detectar párrafo de 4 líneas", first is not null && first.LineCount == 4 && first.Text.Contains("cuarta linea"),
            $"líneas={first?.LineCount} texto='{first?.Text}'");
        check("separar párrafos distintos", second is not null && first is not null && !first.Text.Contains("Segundo"),
            $"bloques={blocks.Count}");
        check("detectar título centrado", title is not null && title.Align == TextAlign.Center && title.Bold,
            $"alineación={title?.Align} negrita={title?.Bold}");
        if (first is null || second is null || title is null) return;

        // Reescribir el párrafo con más texto: debe recolocarse en más líneas, mismo margen izquierdo
        string longer = first.Text + " Texto añadido al final para comprobar que el párrafo se recoloca solo en varias líneas, como en un procesador de textos.";
        var layout = new TextLayout(longer, first.Origin, first.Width, first.FontSize, first.LineSpacing, first.Family,
            first.Bold, first.Italic, first.Color, first.Align, first.Ux, first.Uy);
        int expected = doc.CountLayoutLines(layout, 0);
        doc.ReplaceTextBlock(0, first.ObjectIndices, layout);
        var after = doc.GetTextBlocks(0);
        var rewritten = after.FirstOrDefault(b => b.Text.Contains("procesador de textos"));
        check("recolocar párrafo", rewritten is not null && rewritten.LineCount == expected && expected > 4 &&
                                   Math.Abs(rewritten.Origin.X - first.Origin.X) < 1 &&
                                   rewritten.Text.Contains("primera linea") && !rewritten.Text.Contains("Segundo"),
            $"líneas={rewritten?.LineCount} esperadas={expected} x={rewritten?.Origin.X:0.#}/{first.Origin.X:0.#}");
        check("texto recolocado buscable", doc.Search("procesador de textos", true, CancellationToken.None).Count == 1, "");

        // Cambiar el título conservando centrado y negrita
        var titleLayout = new TextLayout("Titulo cambiado y mas largo", title.Origin, title.Width, title.FontSize,
            title.LineSpacing, title.Family, title.Bold, title.Italic, title.Color, title.Align, title.Ux, title.Uy);
        doc.ReplaceTextBlock(0, title.ObjectIndices, titleLayout);
        var newTitle = doc.GetTextBlocks(0).FirstOrDefault(b => b.Text.Contains("Titulo cambiado"));
        double center = newTitle is null ? 0 : (newTitle.Bounds.Left + newTitle.Bounds.Right) / 2;
        check("título sigue centrado y en negrita", newTitle is not null && newTitle.Bold && Math.Abs(center - 0.5) < 0.02,
            $"centro={center:0.000} negrita={newTitle?.Bold}");
        if (newTitle is not null)
        {
            // Duplicar una sola línea: la copia debe ser un párrafo aparte, no unirse al original
            double shiftTitle = Math.Max(newTitle.LineCount * newTitle.LineSpacing + newTitle.LineSpacing * 1.2,
                (newTitle.LineCount - 1) * newTitle.LineSpacing + newTitle.FontSize * 2.3);
            doc.ReplaceTextBlock(0, Array.Empty<int>(), new TextLayout(newTitle.Text, newTitle.Origin - newTitle.Uy * shiftTitle,
                newTitle.Width, newTitle.FontSize, newTitle.LineSpacing, newTitle.Family, newTitle.Bold, newTitle.Italic,
                newTitle.Color, TextAlign.Left, newTitle.Ux, newTitle.Uy, KeepOriginalFont: true,
                OriginalObjectIndex: newTitle.MainObjectIndex, OriginalChars: newTitle.OriginalChars, OriginalFontName: newTitle.OriginalFontName));
            var titles = doc.GetTextBlocks(0).Where(b => b.Text.Contains("Titulo cambiado")).ToList();
            check("duplicar una línea (párrafo aparte)", titles.Count == 2 && titles.All(t => t.LineCount == 1),
                $"bloques={titles.Count} líneas={string.Join("/", titles.Select(t => t.LineCount))}");
        }

        // Texto nuevo en una página
        doc.ReplaceTextBlock(0, Array.Empty<int>(), new TextLayout("Linea nueva\nSegunda linea nueva", new Point(72, 200),
            300, 12, 15, FontChoice.Serif, false, true, Colors.DarkBlue, TextAlign.Left, new Vector(1, 0), new Vector(0, 1)));
        var added = doc.GetTextBlocks(0).FirstOrDefault(b => b.Text.Contains("Linea nueva"));
        check("añadir bloque de texto", added is not null && added.LineCount == 2 && added.Italic && added.Family == FontChoice.Serif,
            $"líneas={added?.LineCount} cursiva={added?.Italic} familia={added?.Family}");

        // Duplicar un texto (como Ctrl+D): misma fuente y tamaño, debajo del original
        if (added is not null)
        {
            double shift = Math.Max(added.LineCount * added.LineSpacing + added.LineSpacing * 1.2,
                (added.LineCount - 1) * added.LineSpacing + added.FontSize * 2.3);
            var copyLayout = new TextLayout(added.Text, added.Origin - added.Uy * shift, added.Width, added.FontSize, added.LineSpacing,
                added.Family, added.Bold, added.Italic, added.Color, added.Align, added.Ux, added.Uy,
                SystemFamily: added.InstalledFamily, KeepOriginalFont: true, OriginalObjectIndex: added.MainObjectIndex,
                OriginalChars: added.OriginalChars, OriginalFontName: added.OriginalFontName);
            doc.ReplaceTextBlock(0, Array.Empty<int>(), copyLayout);
            var copies = doc.GetTextBlocks(0).Where(b => b.Text.Contains("Linea nueva")).OrderBy(b => b.Bounds.Top).ToList();
            check("duplicar texto", copies.Count == 2 && Math.Abs(copies[1].FontSize - added.FontSize) < 0.1 && copies[1].Italic &&
                                    copies[1].Bounds.Top > copies[0].Bounds.Bottom - 0.001,
                $"copias={copies.Count} tamaños={string.Join("/", copies.Select(c => c.FontSize))}");
        }

        // Fuente original: si las letras ya existen en la fuente del PDF, se reutiliza
        var secondNow = doc.GetTextBlocks(0).First(b => b.Text.Contains("Segundo parrafo"));
        TextLayout Keep(string text) => new(text, secondNow.Origin, secondNow.Width, secondNow.FontSize, secondNow.LineSpacing,
            secondNow.Family, secondNow.Bold, secondNow.Italic, secondNow.Color, secondNow.Align, secondNow.Ux, secondNow.Uy,
            SystemFamily: secondNow.InstalledFamily, KeepOriginalFont: true, OriginalObjectIndex: secondNow.MainObjectIndex,
            OriginalChars: secondNow.OriginalChars, OriginalFontName: secondNow.OriginalFontName);
        string usedOriginal = doc.ReplaceTextBlock(0, secondNow.ObjectIndices, Keep("Segundo parrafo separado por dos lineas"));
        var keptBlock = doc.GetTextBlocks(0).FirstOrDefault(b => b.Text.Contains("dos lineas"));
        check("reutilizar la fuente original", usedOriginal.Contains("original") && keptBlock is not null &&
                                                keptBlock.OriginalFontName == secondNow.OriginalFontName,
            $"fuente='{usedOriginal}' antes={secondNow.OriginalFontName} después={keptBlock?.OriginalFontName}");

        // Editar solo una palabra conserva el formato exacto del trozo (sin reescribir el párrafo)
        if (keptBlock is not null)
        {
            int objectsBefore = keptBlock.ObjectIndices.Length;
            bool inPlace = doc.TryEditInPlace(0, keptBlock, keptBlock.Text.Replace("dos lineas", "tres lineas"));
            var edited = doc.GetTextBlocks(0).FirstOrDefault(b => b.Text.Contains("tres lineas"));
            check("editar una palabra conservando el formato", inPlace && edited is not null &&
                                                              edited.OriginalFontName == keptBlock.OriginalFontName &&
                                                              Math.Abs(edited.FontSize - keptBlock.FontSize) < 0.01 &&
                                                              edited.ObjectIndices.Length == objectsBefore,
                $"enSitio={inPlace} texto='{edited?.Text}' objetos={edited?.ObjectIndices.Length}/{objectsBefore}");

            // Duplicar tal cual: misma fuente y mismo texto, como párrafo aparte
            if (edited is not null)
            {
                var copied = doc.DuplicateObjects(0, edited.ObjectIndices, 0, -60);
                var copies = doc.GetTextBlocks(0).Where(b => b.Text.Contains("tres lineas")).ToList();
                check("duplicar tal cual (copia exacta)", copied.Count == edited.ObjectIndices.Length && copies.Count == 2 &&
                                                          copies.All(c => c.OriginalFontName == edited.OriginalFontName),
                    $"copiados={copied.Count} bloques={copies.Count}");
                keptBlock = copies.OrderBy(c => c.Bounds.Top).First();
            }
        }

        // Letras que no están en la fuente original: se usa la fuente equivalente de Windows
        if (keptBlock is not null)
        {
            secondNow = keptBlock;
            string usedSystem = doc.ReplaceTextBlock(0, keptBlock.ObjectIndices, Keep("Ñandú y café: 25 € ¿qué tal?"));
            var sysBlock = doc.GetTextBlocks(0).FirstOrDefault(b => b.Text.Contains("Ñandú"));
            check("fuente de Windows para letras nuevas", usedSystem.Contains("Arial") && sysBlock is not null &&
                                                          sysBlock.OriginalFontName.Contains("Arial") &&
                                                          doc.Search("¿qué tal?", true, CancellationToken.None).Count == 1,
                $"fuente='{usedSystem}' nombre={sysBlock?.OriginalFontName} texto='{sysBlock?.Text}'");
        }

        // Instantánea para deshacer
        byte[] snapshot = doc.SaveToBytes();
        using var restored = PdfDocument.FromSnapshot(snapshot, doc);
        check("instantánea (deshacer)", restored.PageCount == doc.PageCount &&
            restored.Search("procesador de textos", true, CancellationToken.None).Count == 1 && restored.IsModified, "");
    }

    // ------------------------------------------------------------------ firma

    /// <summary>Tablas, comentarios (resaltar, nota, formas, dibujo), números de página y marca de agua.</summary>
    private static void RunCommentAndTableTests(string folder, Action<string, bool, string> check)
    {
        // Tabla en una página en blanco de un documento de prueba
        string tablePath = Path.Combine(folder, "tabla.pdf");
        File.Copy(Path.Combine(folder, "muestra.pdf"), tablePath, true);
        using (var doc = PdfDocument.Open(tablePath))
        {
            var cells = new string[,] { { "Producto", "Cantidad", "Precio" }, { "Café molido", "2", "7,50 €" }, { "Té verde con una descripción larga que ocupa varias líneas", "1", "3,20 €" } };
            var area = new Rect(0.1, 0.5, 0.8, 0);
            var before = doc.RenderPage(1, 595, 842)!;
            double height = doc.AddTable(1, area, new TableSpec(cells));
            var after = doc.RenderPage(1, 595, 842)!;
            var texts = doc.GetTextBlocks(1).Select(b => b.Text).ToList();
            int inkBefore = InkIn(before, 0.1, 0.5, 0.9, 0.5 + height);
            int inkAfter = InkIn(after, 0.1, 0.5, 0.9, 0.5 + height);
            bool hasAll = new[] { "Producto", "Café molido", "7,50 €", "Té verde" }.All(t => texts.Any(x => x.Contains(t)));
            check("insertar tabla", height > 0.05 && height < 0.4 && hasAll && inkAfter > inkBefore + 2000,
                $"alto={height:0.000} tinta {inkBefore}→{inkAfter} textos: {string.Join(" | ", texts.Take(8))}");
            doc.Save(tablePath);
        }

        // Comentarios sobre el PDF de párrafos
        string commentPath = Path.Combine(folder, "comentarios.pdf");
        File.Copy(Path.Combine(folder, "parrafos.pdf"), commentPath, true);
        using (var doc = PdfDocument.Open(commentPath))
        {
            var block = doc.GetTextBlocks(0).OrderByDescending(b => b.LineCount).First();
            var b = block.Bounds;
            int lines = doc.AddTextMarkup(0, new Rect(b.X - 0.01, b.Y - 0.005, b.Width * 0.6, b.Height * 0.5), MarkupKind.Highlight, Color.FromRgb(255, 224, 61));
            int none = doc.AddTextMarkup(0, new Rect(0.01, 0.95, 0.05, 0.03), MarkupKind.Underline, Colors.Blue);
            doc.AddNote(0, 0.85, 0.1, "Revisar esta cifra", Color.FromRgb(255, 210, 63));
            doc.AddShape(0, new Rect(0.6, 0.7, 0.2, 0.1), ShapeKind.Rectangle, Colors.Red);
            doc.AddShape(0, new Rect(0.3, 0.7, 0.2, 0.1), ShapeKind.Ellipse, Colors.Red);
            doc.AddInk(0, new[] { new Point(0.1, 0.85), new Point(0.15, 0.88), new Point(0.2, 0.84), new Point(0.25, 0.89) }, Colors.Red);
            var annots = doc.GetAnnotations(0);
            var page = doc.RenderPage(0, 595, 842)!;
            int yellow = 0;
            {
                var converted = new FormatConvertedBitmap(page, PixelFormats.Bgr32, null, 0);
                int w = converted.PixelWidth, h = converted.PixelHeight, stride = w * 4;
                var data = new byte[stride * h];
                converted.CopyPixels(data, stride, 0);
                for (int y = (int)(b.Top * h); y < (int)((b.Top + b.Height * 0.5) * h); y++)
                    for (int x = (int)(b.Left * w); x < (int)((b.Left + b.Width * 0.6) * w); x++)
                    {
                        int i = y * stride + x * 4;
                        if (data[i + 2] > 200 && data[i + 1] > 180 && data[i] < 150) yellow++;
                    }
            }
            check("resaltar texto", lines >= 1 && none == 0 && annots.Any(a => a.Subtype == 9) && yellow > 300,
                $"líneas={lines} sin texto={none} amarillo={yellow}");
            check("nota, formas y dibujo", annots.Any(a => a.Subtype == 1 && a.Contents == "Revisar esta cifra") &&
                                           annots.Any(a => a.Subtype == 5) && annots.Any(a => a.Subtype == 6) && annots.Any(a => a.Subtype == 15),
                string.Join(", ", annots.Select(a => $"{a.KindLabel}'{a.Contents}'")));
            doc.Save(commentPath);
        }
        using (var doc = PdfDocument.Open(commentPath))
        {
            var annots = doc.GetAnnotations(0);
            var note = annots.FirstOrDefault(a => a.Subtype == 1);
            bool kept = annots.Count == 5 && note is not null;
            if (note is not null) doc.DeleteAnnotation(0, note.Index);
            check("comentarios tras guardar y borrar uno", kept && doc.GetAnnotations(0).Count == 4,
                $"antes={annots.Count} después={doc.GetAnnotations(0).Count}");
        }

        // Números de página y marca de agua en el documento de 5 páginas
        string numbersPath = Path.Combine(folder, "numerado.pdf");
        File.Copy(Path.Combine(folder, "muestra.pdf"), numbersPath, true);
        using (var doc = PdfDocument.Open(numbersPath))
        {
            int total = doc.PageCount;
            doc.AddPageNumbers("Página {n} de {total}", PageNumberPosition.BottomCenter, 10, 1);
            var hits = doc.Search($"Página 3 de {total}", false, CancellationToken.None);
            var bottom = doc.GetTextBlocks(2).FirstOrDefault(t => t.Text.Contains($"Página 3 de {total}"));
            check("números de página", hits.Count == 1 && hits[0].PageIndex == 2 && bottom is not null && bottom.Bounds.Y > 0.9 &&
                                       Math.Abs(bottom.Bounds.X + bottom.Bounds.Width / 2 - 0.5) < 0.05,
                $"resultados={hits.Count} {bottom?.Bounds}");
            var before = doc.RenderPage(0, 595, 842)!;
            doc.AddWatermark("BORRADOR", Colors.Gray, 0.2);
            var after = doc.RenderPage(0, 595, 842)!;
            var marks = doc.Search("BORRADOR", false, CancellationToken.None);
            int changed = 0;
            {
                var b1 = new FormatConvertedBitmap(before, PixelFormats.Bgr32, null, 0);
                var b2 = new FormatConvertedBitmap(after, PixelFormats.Bgr32, null, 0);
                int stride = b1.PixelWidth * 4;
                var d1 = new byte[stride * b1.PixelHeight];
                var d2 = new byte[stride * b2.PixelHeight];
                b1.CopyPixels(d1, stride, 0);
                b2.CopyPixels(d2, stride, 0);
                for (int i = 0; i < d1.Length; i += 4)
                    if (Math.Abs(d1[i] - d2[i]) > 8) changed++;
            }
            check("marca de agua", marks.Count == total && changed > 500, $"páginas con marca={marks.Count} tinta+={changed}");
            doc.Save(numbersPath);
        }
    }

    /// <summary>Rellenar un formulario: texto con tildes, casilla y lista; el valor sobrevive a guardar y reabrir.</summary>
    private static void RunFormTests(string folder, Action<string, bool, string> check)
    {
        string path = Path.Combine(folder, "formulario.pdf");
        SamplePdf.WriteForm(path);
        using var doc = PdfDocument.Open(path);
        var fields = doc.GetFormFields(0);
        check("detectar campos de formulario", doc.HasForm && fields.Count == 3 &&
                                               fields.Any(f => f.Kind == FormFieldKind.Text && f.Name == "nombre") &&
                                               fields.Any(f => f.Kind == FormFieldKind.CheckBox && !f.Checked) &&
                                               fields.Any(f => f.Kind == FormFieldKind.ComboBox && f.Options.Count == 3 && f.SelectedOption == 0),
            string.Join("; ", fields.Select(f => $"{f.Kind} {f.Name}='{f.Value}' {f.Bounds}")));
        if (fields.Count != 3) return;

        var text = fields.First(f => f.Kind == FormFieldKind.Text);
        var box = fields.First(f => f.Kind == FormFieldKind.CheckBox);
        var combo = fields.First(f => f.Kind == FormFieldKind.ComboBox);
        var before = doc.RenderPage(0, 595, 842)!;
        doc.SetFieldText(0, text.AnnotIndex, "José Pérez Núñez");
        doc.ClickField(0, box.AnnotIndex);
        doc.SelectFieldOption(0, combo.AnnotIndex, 2);
        var after = doc.RenderPage(0, 595, 842)!;
        var b = text.Bounds;
        int inkBefore = InkIn(before, b.X + 0.005, b.Y + 0.003, b.Right - 0.005, b.Bottom - 0.003);
        int inkAfter = InkIn(after, b.X + 0.005, b.Y + 0.003, b.Right - 0.005, b.Bottom - 0.003);
        var now = doc.GetFormFields(0);
        check("rellenar campos (texto, casilla, lista)",
            now.First(f => f.AnnotIndex == text.AnnotIndex).Value == "José Pérez Núñez" &&
            now.First(f => f.AnnotIndex == box.AnnotIndex).Checked &&
            now.First(f => f.AnnotIndex == combo.AnnotIndex).Value == "Granada" &&
            inkAfter > inkBefore + 100,
            string.Join("; ", now.Select(f => $"{f.Name}='{f.Value}' marcado={f.Checked}")) + $" tinta {inkBefore}→{inkAfter}");

        string saved = Path.Combine(folder, "formulario_relleno.pdf");
        doc.Save(saved);
        using var reopened = PdfDocument.Open(saved);
        var again = reopened.GetFormFields(0);
        check("formulario relleno tras guardar y abrir",
            again.Any(f => f.Value == "José Pérez Núñez") && again.Any(f => f.Kind == FormFieldKind.CheckBox && f.Checked) &&
            again.Any(f => f.Value == "Granada"),
            string.Join("; ", again.Select(f => $"{f.Name}='{f.Value}' marcado={f.Checked}")));

        // M8: para imprimir en vectores los campos se funden en la página y siguen saliendo
        using (var copy = doc.CreatePrintCopy())
        {
            string flat = copy?.GetPageText(0) ?? "";
            check("imprimir formulario: los valores van en la copia de impresión",
                copy is not null && flat.Contains("José Pérez Núñez") && flat.Contains("Granada"),
                copy is null ? "sin copia (se imprimiría como imagen)" : $"texto='{flat.Replace('\n', ' ').Trim()}'");
        }
    }

    [System.Runtime.InteropServices.DllImport("ole32.dll")]
    private static extern int CreateStreamOnHGlobal(IntPtr hGlobal, bool deleteOnRelease, out System.Runtime.InteropServices.ComTypes.IStream stream);

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    /// <summary>
    /// Componente nativo del Explorador (vista previa y miniaturas). Se prueba con prueba_vista.exe, que lo carga
    /// como lo hace Windows (COM) y mide cuánto espera el Explorador en cada llamada. Las capturas quedan en
    /// selftest\vista_previa para revisarlas.
    /// </summary>
    private static void RunPreviewTests(string folder, Action<string, bool, string> check)
    {
        string dll = ShellIntegration.ComHostPath;
        bool files = File.Exists(dll) && File.Exists(Path.Combine(AppContext.BaseDirectory, "pdfium.dll"));
        check("componente nativo de vista previa del Explorador", files, dll);
        if (!files) return;
        string repo = Path.GetDirectoryName(Path.GetFullPath(folder).TrimEnd('\\'))!;
        string tester = Path.Combine(repo, "src", "Pliego.PreviewNative", "compilado", "prueba_vista.exe");
        if (!File.Exists(tester))
        {
            check("prueba de la vista previa nativa", false, "falta " + tester);
            return;
        }
        string shots = Path.Combine(folder, "vista_previa");
        Directory.CreateDirectory(shots);
        var pdfs = new[] { "muestra.pdf", "tabla.pdf", "formulario.pdf", "comentarios.pdf", "firmado1.pdf" }
            .Select(name => Path.Combine(folder, name)).Where(File.Exists).ToList();
        var start = new System.Diagnostics.ProcessStartInfo(tester)
        {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
        };
        start.ArgumentList.Add(dll);
        start.ArgumentList.Add(shots);
        foreach (string pdf in pdfs) start.ArgumentList.Add(pdf);
        using var process = System.Diagnostics.Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        bool finished = process.WaitForExit(60000);
        File.WriteAllText(Path.Combine(shots, "resultado.txt"), output);
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith("PASS ", StringComparison.Ordinal) || line.StartsWith("FAIL ", StringComparison.Ordinal))
                check("vista previa nativa: " + line[5..], line.StartsWith("PASS", StringComparison.Ordinal), "");
        }
        check("vista previa nativa: todas las pruebas", finished && process.ExitCode == 0 && output.Contains("TODO OK"),
            $"salida={(finished ? process.ExitCode : -1)} pdfs={pdfs.Count}");
    }

    /// <summary>Clasificación de certificados (persona, representante, sello, caducado, sin clave) y lista de los del equipo.</summary>
    private static void RunCertificateTests(Action<string, bool, string> check, Action<string> info)
    {
        using var caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=AC PRUEBAS PLIEGO, O=PRUEBAS, C=ES", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var ca = caRequest.CreateSelfSigned(DateTimeOffset.Now.AddYears(-2), DateTimeOffset.Now.AddYears(5));

        CertificateEntry Issue(string subject, DateTimeOffset from, DateTimeOffset to, bool withKey = true, string[]? policies = null)
        {
            var key = RSA.Create(2048);
            var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
            if (policies is not null)
            {
                var writer = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
                using (writer.PushSequence())
                    foreach (var policy in policies)
                        using (writer.PushSequence())
                            writer.WriteObjectIdentifier(policy);
                request.CertificateExtensions.Add(new X509Extension("2.5.29.32", writer.Encode(), false));
            }
            byte[] serial = Guid.NewGuid().ToByteArray();
            serial[0] &= 0x7F;
            var issued = request.Create(ca, from, to, serial);
            return CertificateCatalog.Describe(withKey ? issued.CopyWithPrivateKey(key) : issued);
        }

        var now = DateTimeOffset.Now;
        var personal = Issue("OID.2.5.4.42=ANA, OID.2.5.4.4=GARCIA LOPEZ, OID.2.5.4.5=IDCES-12345678Z, CN=GARCIA LOPEZ ANA - 12345678Z, C=ES",
            now.AddDays(-10), now.AddYears(1));
        check("certificado de persona física", personal.Kind == CertificateKind.Personal && personal.Usable && personal.Holder == "Ana Garcia Lopez",
            $"{personal.KindLabel} / {personal.Holder} / {personal.Problem}");

        var representative = Issue("OID.2.5.4.42=ANA, OID.2.5.4.4=GARCIA LOPEZ, OID.2.5.4.5=IDCES-12345678Z, " +
                                   "CN=12345678Z ANA GARCIA LOPEZ (R: B12345678), OID.2.5.4.97=VATES-B12345678, O=EMPRESA DE PRUEBAS SL, C=ES",
            now.AddDays(-10), now.AddYears(1), policies: new[] { "1.3.6.1.4.1.5734.3.11.1" });
        check("certificado de representante de empresa", representative.Kind == CertificateKind.Representative && representative.Usable &&
                                                         representative.Organization == "EMPRESA DE PRUEBAS SL" && representative.Holder == "Ana Garcia Lopez",
            $"{representative.KindLabel} / {representative.Holder} / {representative.Organization}");

        var seal = Issue("CN=EMPRESA DE PRUEBAS SL, OID.2.5.4.97=VATES-B12345678, O=EMPRESA DE PRUEBAS SL, C=ES",
            now.AddDays(-10), now.AddYears(1), policies: new[] { "0.4.0.194112.1.1" });
        check("certificado de sello de empresa", seal.Kind == CertificateKind.CompanySeal && seal.Usable, $"{seal.KindLabel} / {seal.Holder}");

        var oldCompany = Issue("CN=ENTIDAD EMPRESA DE PRUEBAS SL - CIF B12345678 - NOMBRE GARCIA LOPEZ ANA - NIF 12345678Z, OU=FNMT Clase 2 CA, O=FNMT, C=ES",
            now.AddDays(-10), now.AddYears(1));
        check("certificado de empresa (formato antiguo FNMT)", oldCompany.Kind == CertificateKind.Representative &&
                                                               oldCompany.Holder == "Garcia Lopez Ana" && oldCompany.Organization == "EMPRESA DE PRUEBAS SL",
            $"{oldCompany.KindLabel} / {oldCompany.Holder} / {oldCompany.Organization}");

        var expired = Issue("CN=CADUCADO PRUEBA - 12345678Z, C=ES", now.AddYears(-2), now.AddDays(-1));
        check("detectar certificado caducado", !expired.Usable && expired.Problem!.StartsWith("Caducado"), expired.Problem ?? "");

        var noKey = Issue("CN=SIN CLAVE PRUEBA - 12345678Z, C=ES", now.AddDays(-10), now.AddYears(1), withKey: false);
        check("detectar certificado sin clave privada", !noKey.Usable && noKey.Problem!.StartsWith("Falta la clave"), noKey.Problem ?? "");

        // Diagnóstico: qué hay realmente en este equipo
        var errors = new List<string>();
        var all = CertificateCatalog.LoadAll(errors);
        info($"certificados en el equipo: {all.Count}, válidos para firmar: {all.Count(e => e.Usable)}");
        foreach (var entry in all)
            info($"  [{(entry.Usable ? "OK" : "NO")}] {entry.KindLabel} | {entry.Holder}{(entry.Organization is null ? "" : " | " + entry.Organization)} | " +
                 $"{entry.Issuer} | {entry.StoreLabel} | caduca {entry.NotAfter:dd/MM/yyyy}{(entry.Usable ? "" : " | " + entry.Problem)}");
        foreach (var error in errors) info("  aviso: " + error);
    }

    private static void RunSigningTests(string folder, Action<string, bool, string> check)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Prueba Pliego, O=Pruebas", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        using var temp = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(1));
        using var cert = X509CertificateLoader.LoadPkcs12(temp.Export(X509ContentType.Pfx, "x"), "x",
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);

        // 0) Nombre del sello sin DNI, como en los certificados de la FNMT
        using (var rsa2 = RSA.Create(2048))
        {
            var fnmtLike = new CertificateRequest(
                "OID.2.5.4.42=PRUEBA, OID.2.5.4.4=GARCIA PEREZ, OID.2.5.4.5=IDCES-12345678Z, CN=GARCIA PEREZ PRUEBA - 12345678Z, C=ES",
                rsa2, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
            var cnOnly = new CertificateRequest("CN=GARCIA PEREZ JUAN - 12345678Z", rsa2, HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
            string n1 = PdfSigner.FriendlyName(fnmtLike), n2 = PdfSigner.FriendlyName(cnOnly);
            check("nombre del sello sin DNI", n1 == "Prueba Garcia Perez" && n2 == "Garcia Perez Juan" &&
                                              PdfSigner.TaxId(fnmtLike) == "12345678Z",
                $"'{n1}' / '{n2}' / NIF={PdfSigner.TaxId(fnmtLike)}");
        }

        // 1) Firma visible con firma manuscrita sobre un PDF generado por PDFium (xref clásico)
        byte[] original = File.ReadAllBytes(Path.Combine(folder, "editado.pdf"));
        var handwriting = ImageImport.LoadForPlacement(Path.Combine(folder, "imagen.png"), 600).Pixels;
        byte[] signed1 = PdfSigner.Sign(original, cert, new SignatureRequest
        {
            PageIndex = 0,
            Rectangle = new double[] { 72, 72, 312, 134 },
            Reason = "Conformidad con el presupuesto",
            Location = "Málaga",
            Handwriting = handwriting
        });
        File.WriteAllBytes(Path.Combine(folder, "firmado1.pdf"), signed1);
        var checks1 = PdfSigner.Verify(signed1);
        check("firmar", checks1.Count == 1 && checks1[0].IntegrityOk && checks1[0].CoversWholeDocument,
            $"firmas={checks1.Count} {Describe(checks1)}");
        using (var doc = PdfDocument.Open(Path.Combine(folder, "firmado1.pdf")))
        {
            var stamp = doc.RenderPage(0, 595, 842)!;
            check("PDFium reconoce la firma", doc.SignatureCount == 1 && doc.PageCount == 5,
                $"firmas={doc.SignatureCount} páginas={doc.PageCount}");
            check("sello visible dibujado", InkIn(stamp, 0.13, 0.85, 0.5, 0.9) > 200, $"tinta={InkIn(stamp, 0.13, 0.85, 0.5, 0.9)}");
        }

        // 1b) Sello pequeño (150 x 40 pt): todo debe caber y la firma seguir siendo válida
        byte[] small = PdfSigner.Sign(original, cert, new SignatureRequest
        {
            PageIndex = 0,
            Rectangle = new double[] { 72, 72, 222, 112 },
            Reason = "Visto bueno"
        });
        File.WriteAllBytes(Path.Combine(folder, "firmado_pequeno.pdf"), small);
        var checksSmall = PdfSigner.Verify(small);
        check("sello pequeño", checksSmall.Count == 1 && checksSmall[0].IntegrityOk, Describe(checksSmall));
        check("medidas de Helvetica", Math.Abs(PdfSigner.HelveticaWidth("Hola", false) - 2.056) < 0.001 &&
                                      PdfSigner.HelveticaWidth("Á", true) > 0.7,
            $"Hola={PdfSigner.HelveticaWidth("Hola", false):0.000}");

        // 2) Segunda firma: la primera debe seguir siendo válida
        byte[] signed2 = PdfSigner.Sign(signed1, cert, new SignatureRequest { PageIndex = 1, Rectangle = new double[] { 300, 72, 520, 130 } });
        File.WriteAllBytes(Path.Combine(folder, "firmado2.pdf"), signed2);
        var checks2 = PdfSigner.Verify(signed2);
        check("segunda firma", checks2.Count == 2 && checks2.All(c => c.IntegrityOk) &&
                               !checks2[0].CoversWholeDocument && checks2[1].CoversWholeDocument,
            Describe(checks2));
        using (var doc = PdfDocument.Open(Path.Combine(folder, "firmado2.pdf")))
            check("PDFium reconoce 2 firmas", doc.SignatureCount == 2, $"firmas={doc.SignatureCount}");

        // 3) Manipular el contenido firmado debe invalidar la firma
        byte[] tampered = (byte[])signed2.Clone();
        int at = IndexOf(tampered, Encoding.ASCII.GetBytes("Factura editada"));
        if (at < 0) at = IndexOf(tampered, Encoding.ASCII.GetBytes("/MediaBox"));
        tampered[at + 2] ^= 0x01;
        var checks3 = PdfSigner.Verify(tampered);
        check("detectar manipulación", checks3.Count == 2 && checks3.All(c => !c.IntegrityOk), Describe(checks3));

        // 3b) Sello de tiempo (necesita internet: si no hay conexión se indica como OMITIDA)
        try
        {
            byte[] stamped = PdfSigner.Sign(original, cert, new SignatureRequest
            {
                PageIndex = 0,
                TimestampUrl = SignDialog.DefaultTimestampUrl
            });
            File.WriteAllBytes(Path.Combine(folder, "firmado_sello_tiempo.pdf"), stamped);
            var tsChecks = PdfSigner.Verify(stamped);
            check("sello de tiempo", tsChecks.Count == 1 && tsChecks[0].IntegrityOk && tsChecks[0].TimestampValid == true &&
                                     tsChecks[0].TimestampTime is { } t && Math.Abs((t - DateTimeOffset.Now).TotalMinutes) < 10,
                $"hora={tsChecks.FirstOrDefault()?.TimestampTime} tsa={tsChecks.FirstOrDefault()?.TimestampAuthority}");
        }
        catch (TimestampException ex)
        {
            check("sello de tiempo (OMITIDA: sin conexión)", true, ex.Message);
        }

        // 3c) Validación a largo plazo (DSS)
        string ltvSource = File.Exists(Path.Combine(folder, "firmado_sello_tiempo.pdf"))
            ? Path.Combine(folder, "firmado_sello_tiempo.pdf")
            : Path.Combine(folder, "firmado1.pdf");
        var (withLtv, added) = PdfLtv.AddValidationInfo(File.ReadAllBytes(ltvSource));
        File.WriteAllBytes(Path.Combine(folder, "firmado_ltv.pdf"), withLtv);
        var ltvChecks = PdfSigner.Verify(withLtv);
        var summary = PdfLtv.Summary(withLtv);
        using (var doc = PdfDocument.Open(Path.Combine(folder, "firmado_ltv.pdf")))
            check("LTV (DSS) sin romper la firma", ltvChecks.Count >= 1 && ltvChecks.All(c => c.IntegrityOk) &&
                summary is { Certificates: > 0 } && doc.SignatureCount == ltvChecks.Count,
                $"certificados={summary?.Certificates} CRL={summary?.Crls} (de {Path.GetFileName(ltvSource)})");

        // 4) PDF con object streams y xref en stream (como los de Acrobat)
        string compressed = Path.Combine(folder, "comprimido.pdf");
        SamplePdf.WriteCompressed(compressed, 3);
        using (var doc = PdfDocument.Open(compressed))
            check("abrir PDF con object streams", doc.PageCount == 3 &&
                doc.Search("contrato", false, CancellationToken.None).Count == 2, $"páginas={doc.PageCount}");
        byte[] signed3 = PdfSigner.Sign(File.ReadAllBytes(compressed), cert, new SignatureRequest { PageIndex = 2 });
        File.WriteAllBytes(Path.Combine(folder, "comprimido_firmado.pdf"), signed3);
        var checks4 = PdfSigner.Verify(signed3);
        using (var doc = PdfDocument.Open(Path.Combine(folder, "comprimido_firmado.pdf")))
            check("firmar PDF con object streams (invisible)", checks4.Count == 1 && checks4[0].IntegrityOk &&
                doc.SignatureCount == 1 && doc.PageCount == 3, Describe(checks4));
    }

    private static string Describe(IEnumerable<SignatureCheck> checks) =>
        string.Join(" | ", checks.Select(c => $"{c.Signer}: íntegra={c.IntegrityOk} completa={c.CoversWholeDocument} {c.Problem}"));

    private static int IndexOf(byte[] data, byte[] pattern) => data.AsSpan().IndexOf(pattern);

    /// <summary>Píxeles oscuros dentro de un rectángulo normalizado.</summary>
    /// <summary>Estirar, voltear, girar y cambiar el orden de imágenes (también en una página girada).</summary>
    private static void RunImageTransformTests(PdfDocument doc, string folder, Action<string, bool, string> check)
    {
        PageImageInfo Near(int page, double x, double y) =>
            doc.GetImageObjects(page).OrderBy(i => Math.Abs(i.Bounds.X - x) + Math.Abs(i.Bounds.Y - y)).First();
        bool Close(Rect a, Rect b) => Math.Abs(a.X - b.X) < 0.01 && Math.Abs(a.Y - b.Y) < 0.01 &&
                                      Math.Abs(a.Width - b.Width) < 0.01 && Math.Abs(a.Height - b.Height) < 0.01;

        var image = Near(2, 0.1, 0.6);
        var stretched = new Rect(0.1, 0.6, 0.5, 0.1);
        doc.MapObjects(2, new[] { image.Index }, image.Bounds, stretched);
        image = Near(2, 0.1, 0.6);
        check("estirar imagen (sin mantener proporción)", Close(image.Bounds, stretched), $"{image.Bounds}");

        // Voltear horizontal: el rectángulo azul (arriba a la izquierda en la imagen) pasa a la derecha
        var target = new Rect(0.1, 0.6, 0.4, 0.2);
        doc.MapObjects(2, new[] { image.Index }, image.Bounds, target);
        image = Near(2, 0.1, 0.6);
        int BlueIn(BitmapSource bmp, Rect r)
        {
            var converted = new FormatConvertedBitmap(bmp, PixelFormats.Bgr32, null, 0);
            int w = converted.PixelWidth, h = converted.PixelHeight, stride = w * 4;
            var data = new byte[stride * h];
            converted.CopyPixels(data, stride, 0);
            int count = 0;
            for (int y = (int)(r.Top * h); y < (int)(r.Bottom * h); y++)
                for (int x = (int)(r.Left * w); x < (int)(r.Right * w); x++)
                {
                    int i = y * stride + x * 4;
                    if (data[i] > data[i + 2] + 40) count++;
                }
            return count;
        }
        var leftHalf = new Rect(0.11, 0.61, 0.18, 0.08);
        var rightHalf = new Rect(0.31, 0.61, 0.18, 0.08);
        var page = doc.RenderPage(2, 595, 842)!;
        int blueLeft = BlueIn(page, leftHalf), blueRight = BlueIn(page, rightHalf);
        doc.MapObjects(2, new[] { image.Index }, image.Bounds, image.Bounds, flipHorizontal: true);
        page = doc.RenderPage(2, 595, 842)!;
        int blueLeft2 = BlueIn(page, leftHalf), blueRight2 = BlueIn(page, rightHalf);
        image = Near(2, 0.1, 0.6);
        check("voltear imagen", blueLeft > blueRight * 3 && blueRight2 > blueLeft2 * 3 && Close(image.Bounds, target),
            $"azul izq/der antes={blueLeft}/{blueRight} después={blueLeft2}/{blueRight2} {image.Bounds}");

        // Girar 90°: ancho y alto (en puntos) se intercambian
        var before = image.Bounds;
        var center = new Point(before.X + before.Width / 2, before.Y + before.Height / 2);
        doc.RotateObjects(2, new[] { image.Index }, center, clockwise: true);
        var rotated = Near(2, center.X - before.Height * 842 / 595 / 2, center.Y - before.Width * 595 / 842 / 2).Bounds;
        double wPt = rotated.Width * 595, hPt = rotated.Height * 842;
        check("girar imagen 90°", Math.Abs(wPt - before.Height * 842) < 3 && Math.Abs(hPt - before.Width * 595) < 3 &&
                                  Math.Abs(rotated.X + rotated.Width / 2 - center.X) < 0.01,
            $"{before} → {rotated}");
        doc.RotateObjects(2, new[] { Near(2, rotated.X, rotated.Y).Index }, center, clockwise: false);
        image = Near(2, 0.1, 0.6);
        check("girar imagen y volver", Close(image.Bounds, target), $"{image.Bounds}");

        // Orden: una segunda imagen encima; enviarla al fondo la deja la primera de la lista.
        // Antes se unen los flujos de contenido de la página (PDFium no reordena entre flujos distintos).
        doc.PlaceImage(2, ImageImport.LoadForPlacement(Path.Combine(folder, "imagen.png")), 0.2, 0.65, 0.2, 0.1);
        var merged = ContentMerger.MergePageContents(doc.SaveToBytes(), 2);
        using (var copy = merged is null ? null : PdfDocument.FromSnapshot(merged, doc))
        {
            var d = copy ?? doc;
            PageImageInfo NearIn(double x, double y) =>
                d.GetImageObjects(2).OrderBy(i => Math.Abs(i.Bounds.X - x) + Math.Abs(i.Bounds.Y - y)).First();
            var top = NearIn(0.2, 0.65);
            d.ReorderObjects(2, new[] { top.Index }, toFront: false);
            var back = NearIn(0.2, 0.65);
            // Comprobar que el orden sobrevive a guardar y volver a abrir
            using (var reopened = PdfDocument.FromSnapshot(d.SaveToBytes(), d))
            {
                var backAfterSave = reopened.GetImageObjects(2).OrderBy(i => Math.Abs(i.Bounds.X - 0.2) + Math.Abs(i.Bounds.Y - 0.65)).First();
                d.ReorderObjects(2, new[] { back.Index }, toFront: true);
                var front = NearIn(0.2, 0.65);
                check("enviar al fondo / traer al frente", merged is not null && back.Index == 0 && backAfterSave.Index == 0 &&
                                                           front.Index == top.Index && Close(front.Bounds, top.Bounds),
                    $"flujos unidos={merged is not null} índice {top.Index} → fondo {back.Index} (tras guardar {backAfterSave.Index}) → frente {front.Index}");
            }
        }
        doc.DeleteObjects(2, new[] { Near(2, 0.2, 0.65).Index });

        // En una página girada 90°: estirar sigue haciendo lo que se ve en pantalla
        doc.RotatePages(new[] { 2 }, 1);
        image = doc.GetImageObjects(2).OrderByDescending(i => i.Bounds.Width * i.Bounds.Height).First();
        var want = new Rect(0.2, 0.2, 0.3, 0.15);
        doc.MapObjects(2, new[] { image.Index }, image.Bounds, want);
        var got = doc.GetImageObjects(2).OrderBy(i => Math.Abs(i.Bounds.X - 0.2) + Math.Abs(i.Bounds.Y - 0.2)).First().Bounds;
        check("estirar imagen en página girada", Close(got, want), $"{got}");
        doc.RotatePages(new[] { 2 }, -1);
    }

    /// <summary>«Rellenar como en papel»: marcas ✓ ✗ ● y fecha en un PDF que no es formulario; se guardan en la página.</summary>
    private static void RunMarkTests(string folder, Action<string, bool, string> check)
    {
        string path = Path.Combine(folder, "marcas.pdf");
        File.Copy(Path.Combine(folder, "muestra.pdf"), path, true);
        var spots = new (MarkKind? Kind, double X)[] { (MarkKind.Check, 0.15), (MarkKind.Cross, 0.30), (MarkKind.Dot, 0.45), (null, 0.60) };
        using (var doc = PdfDocument.Open(path))
        {
            var before = doc.RenderPage(0, 595, 842)!;
            foreach (var (kind, x) in spots)
            {
                if (kind is { } k) doc.AddMark(0, x, 0.93, k, 11, System.Windows.Media.Color.FromRgb(16, 16, 16));
                else doc.AddText(0, x, 0.93 - 5.5 / 842, DateTime.Now.ToString("dd/MM/yyyy"), 11, FontChoice.Sans, false);
            }
            var after = doc.RenderPage(0, 595, 842)!;
            foreach (var (kind, x) in spots)
            {
                double half = kind is null ? 0.12 : 0.02;
                int inkBefore = InkIn(before, x - 0.02, 0.915, x + half, 0.945);
                int inkAfter = InkIn(after, x - 0.02, 0.915, x + half, 0.945);
                check($"rellenar: {(kind?.ToString() ?? "fecha")} dibujada en su sitio", inkAfter > inkBefore + 25, $"tinta {inkBefore}→{inkAfter}");
            }
            doc.Save(Path.Combine(folder, "marcas_guardado.pdf"));
        }
        using var reopened = PdfDocument.Open(Path.Combine(folder, "marcas_guardado.pdf"));
        var page = reopened.RenderPage(0, 595, 842)!;
        int ink = InkIn(page, 0.13, 0.915, 0.47, 0.945);
        check("rellenar: las marcas siguen tras guardar y abrir", ink > 100, $"tinta={ink}");
    }

    /// <summary>Herramientas como Acrobat Pro: contraseña, tachado definitivo, OCR, Word y comparar.</summary>
    private static void RunProTests(string folder, Action<string, bool, string> check)
    {
        string P(string name) => Path.Combine(folder, name);

        // Contraseña (AES-256)
        try
        {
            using (var doc = PdfDocument.Open(P("muestra.pdf")))
                File.WriteAllBytes(P("protegido.pdf"), PdfEncryptor.Encrypt(doc.SaveToBytesWithoutSecurity(), "Prueba123", "Duena456", new PdfPermissions(Copy: false)));
            bool asks;
            try
            {
                using var noPassword = PdfDocument.Open(P("protegido.pdf"));
                asks = false;
            }
            catch (Exception)
            {
                asks = true;
            }
            check("contraseña: sin ella no se abre", asks, "");
            using (var opened = PdfDocument.Open(P("protegido.pdf"), "Prueba123"))
                check("contraseña: con ella se abre igual", opened.PageCount == 5 && opened.GetPageText(0).Contains("prueba"), $"páginas={opened.PageCount}");
            using (var asOwner = PdfDocument.Open(P("protegido.pdf"), "Duena456"))
                check("contraseña: la de propietario también abre", asOwner.PageCount == 5, "");
            check("contraseña: el texto no se ve dentro del archivo", !System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(P("protegido.pdf"))).Contains("prueba"), "");
        }
        catch (Exception ex)
        {
            check("contraseña", false, ex.Message);
        }

        // Tachado definitivo
        try
        {
            string redacted = P("tachado.pdf");
            using (var doc = PdfDocument.Open(P("muestra.pdf")))
            {
                string before = doc.GetPageText(0);
                var result = doc.Redact(0, new Rect(0.05, 0.05, 0.9, 0.08));
                check("tachar: borra el texto de la zona", !doc.GetPageText(0).Contains("Pagina 1") && result.Characters > 5,
                    $"letras={result.Characters} antes='{before.Split('\n')[0].Trim()}'");
                check("tachar: conserva el texto de fuera", doc.GetPageText(0).Contains("Documento generado"), "");
                doc.Save(redacted);
            }
            using (var reopened = PdfDocument.Open(redacted))
            {
                var page = reopened.RenderPage(0, 595, 842)!;
                check("tachar: tras guardar sigue borrado y tapado", !reopened.GetPageText(0).Contains("Pagina 1") && InkIn(page, 0.1, 0.07, 0.9, 0.11) > 2000,
                    $"tinta={InkIn(page, 0.1, 0.07, 0.9, 0.11)}");
            }
        }
        catch (Exception ex)
        {
            check("tachar", false, ex.Message);
        }

        // OCR con el motor de Windows sobre un "escaneo" (la página convertida en imagen)
        try
        {
            var engine = OcrService.CreateEngine();
            if (engine is null) check("OCR (OMITIDA: Windows sin OCR en español)", true, "");
            else
            {
                using (var source = PdfDocument.Open(P("muestra.pdf")))
                {
                    var image = source.RenderPageAtDpi(0, 200)!;
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    using var file = File.Create(P("escaneo.png"));
                    encoder.Save(file);
                }
                using var scan = PdfDocument.CreateEmpty();
                scan.InsertImages(new[] { ImageImport.Prepare(P("escaneo.png")) }, 0);
                check("OCR: el escaneo no tiene texto", scan.GetPageText(0).Trim().Length == 0, "");
                var size = scan.GetPageSize(0);
                var picture = scan.RenderPageAtDpi(0, OcrService.DpiFor(size))!;
                var words = Task.Run(() => OcrService.RecognizeAsync(engine, picture)).GetAwaiter().GetResult();
                int added = scan.AddInvisibleText(0, words);
                string text = scan.GetPageText(0);
                check("OCR: reconoce el texto y se puede buscar", added > 3 && text.Contains("prueba", StringComparison.OrdinalIgnoreCase),
                    $"palabras={added} texto='{text.Replace('\n', ' ').Trim()[..Math.Min(60, text.Trim().Length)]}'");
                var look = scan.RenderPage(0, 400, 566)!;
                scan.Save(P("escaneo_ocr.pdf"));
                check("OCR: la página se ve igual (texto invisible)", InkIn(look, 0, 0, 1, 1) > 100, "");

                // M4: el mismo escaneo, pero metido de lado (girado 90°)
                var sideways = new TransformedBitmap(BitmapFrame.Create(new Uri(P("escaneo.png")), BitmapCreateOptions.None, BitmapCacheOption.OnLoad), new System.Windows.Media.RotateTransform(90));
                var encoder90 = new PngBitmapEncoder();
                encoder90.Frames.Add(BitmapFrame.Create(sideways));
                using (var file90 = File.Create(P("escaneo_90.png"))) encoder90.Save(file90);
                using var scan90 = PdfDocument.CreateEmpty();
                scan90.InsertImages(new[] { ImageImport.Prepare(P("escaneo_90.png")) }, 0);
                var picture90 = scan90.RenderPageAtDpi(0, OcrService.DpiFor(scan90.GetPageSize(0)))!;
                var words90 = Task.Run(() => OcrService.RecognizeAsync(engine, picture90)).GetAwaiter().GetResult();
                int added90 = scan90.AddInvisibleText(0, words90);
                string text90 = scan90.GetPageText(0);
                var hits90 = scan90.Search("prueba", false, CancellationToken.None);
                check("OCR de un escaneo girado 90°", added90 > 3 && words90.All(w => w.Quarter == 3) && hits90.Count > 0 &&
                    hits90[0].Rects[0].Height > hits90[0].Rects[0].Width,
                    $"palabras={added90} giro={words90.FirstOrDefault()?.Quarter} calidad={OcrService.Quality(words90):0.00} resultados={hits90.Count} texto='{text90.Replace('\n', ' ').Trim()[..Math.Min(50, text90.Trim().Length)]}'");

                // B4: el resaltado de lo encontrado coincide con la palabra de la imagen (derecha y girada)
                var truth = words.First(w => w.Text.Contains("prueba", StringComparison.OrdinalIgnoreCase)).Box;
                var upright = scan.Search("prueba", false, CancellationToken.None);
                var turned = words90.First(w => w.Text.Contains("prueba", StringComparison.OrdinalIgnoreCase)).Box;
                double fit0 = upright.Count > 0 ? Overlap(upright[0].Rects[0], truth) : 0;
                double fit90 = hits90.Count > 0 ? Overlap(hits90[0].Rects[0], turned) : 0;
                check("OCR: el resaltado cae sobre la palabra (derecha y girada)", fit0 > 0.85 && fit90 > 0.85,
                    $"coincidencia={fit0:0.00}/{fit90:0.00} real={R(truth)} ocr={(upright.Count > 0 ? R(upright[0].Rects[0]) : "-")} " +
                    $"girada real={R(turned)} ocr={(hits90.Count > 0 ? R(hits90[0].Rects[0]) : "-")}");
            }
        }
        catch (Exception ex)
        {
            check("OCR", false, ex.Message);
        }

        // Word: el .docx propio (sin Word) y, si hay Word, la conversión de Word
        try
        {
            WordExporter.WriteSimpleDocx(new[] { "Hola mundo\nSegunda línea", "Página dos & <símbolos>" }, P("sencillo.docx"));
            using var zip = System.IO.Compression.ZipFile.OpenRead(P("sencillo.docx"));
            using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
            string xml = reader.ReadToEnd();
            check("Word: .docx propio válido", xml.Contains("Hola mundo") && xml.Contains("&amp; &lt;símbolos&gt;") && xml.Contains("w:type=\"page\""), "");
            if (WordExporter.WordInstalled)
            {
                using var doc = PdfDocument.Open(P("muestra.pdf"));
                string how = WordExporter.ExportAsync(P("muestra.pdf"), new[] { doc.GetPageText(0) }, P("muestra.docx"), TimeSpan.FromMinutes(2)).GetAwaiter().GetResult();
                check("Word: conversión con Microsoft Word", File.Exists(P("muestra.docx")) && new FileInfo(P("muestra.docx")).Length > 2000, $"método={how}");
            }
        }
        catch (Exception ex)
        {
            check("Word", false, ex.Message);
        }

        // Firma escaneada: el fondo (papel algo gris, como en una foto) se vuelve transparente y se recorta
        {
            int w = 400, h = 200, stride = w * 4;
            var px = new byte[stride * h];
            var rnd = new Random(1);
            for (int i = 0; i < px.Length; i += 4) { byte g = (byte)rnd.Next(205, 225); px[i] = px[i + 1] = px[i + 2] = g; px[i + 3] = 255; }
            for (int x = 120; x < 280; x++)
                for (int y = 95; y < 105 + (x % 7); y++) { int i = y * stride + x * 4; px[i] = 120; px[i + 1] = 40; px[i + 2] = 20; }
            var photo = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
            var clean = HandwritingDialog.CleanScannedSignature(photo);
            bool ok = clean is not null && clean.PixelWidth < 200 && clean.PixelHeight < 40;
            if (clean is not null)
            {
                var c = new FormatConvertedBitmap(clean, PixelFormats.Bgra32, null, 0);
                var corner = new byte[4];
                c.CopyPixels(new Int32Rect(0, 0, 1, 1), corner, 4, 0);
                var middle = new byte[4];
                c.CopyPixels(new Int32Rect(c.PixelWidth / 2, c.PixelHeight / 2, 1, 1), middle, 4, 0);
                ok &= corner[3] == 0 && middle[3] == 255;
            }
            check("firma escaneada: quita el fondo y recorta", ok, $"tamaño={clean?.PixelWidth}x{clean?.PixelHeight}");
        }

        var current = new Version(0, 9, 5);
        check("versión nueva: compara bien las versiones",
            UpdateChecker.IsNewer(UpdateChecker.ParseTag("v0.9.6"), current) && UpdateChecker.IsNewer(UpdateChecker.ParseTag("v1.0"), current) &&
            !UpdateChecker.IsNewer(UpdateChecker.ParseTag("v0.9.5"), current) && !UpdateChecker.IsNewer(UpdateChecker.ParseTag("v0.9.4"), current) &&
            !UpdateChecker.IsNewer(UpdateChecker.ParseTag("cualquier cosa"), current) && UpdateChecker.ParseTag("v0.10.0-beta") == new Version(0, 10, 0),
            $"actual={UpdateChecker.Current}");

        var diff = TextDiff.Words("uno dos tres cuatro", "uno tres cinco cuatro");
        check("comparar: detecta lo quitado y lo añadido",
            diff.Any(d => d.Kind == TextDiff.Kind.Removed && d.Text == "dos") && diff.Any(d => d.Kind == TextDiff.Kind.Added && d.Text == "cinco"), "");
    }

    /// <summary>
    /// Un PDF real exportado desde un procesador de textos (fuentes TrueType incrustadas «a trozos», tabla, negritas):
    /// es el caso difícil al editar. Se edita una cifra, un párrafo con letras que no estaban en la fuente, se guarda,
    /// se vuelve a abrir y se firma (el original y el editado).
    /// </summary>
    private static void RunRealDocumentTests(string folder, Action<string, bool, string> check, Action<string> info)
    {
        string source = Sample(folder, "factura_word.pdf");
        if (!File.Exists(source))
        {
            info("PDF real de muestra no encontrado: " + source);
            return;
        }
        string P(string name) => Path.Combine(folder, name);
        File.Copy(source, P("factura_word.pdf"), true);
        try
        {
            using (var doc = PdfDocument.Open(P("factura_word.pdf")))
            {
                var blocks = doc.GetTextBlocks(0);
                check("PDF real: detecta los bloques de texto", blocks.Count >= 6, $"bloques={blocks.Count}");

                // Cambiar una cifra: solo se toca ese trozo y conserva la fuente incrustada
                var total = blocks.FirstOrDefault(b => b.Text.Contains("1.250,00"));
                bool inPlace = total is not null && doc.TryEditInPlace(0, total, total.Text.Replace("1.250,00", "1.375,50"));
                var totalNow = doc.GetTextBlocks(0).FirstOrDefault(b => b.Text.Contains("1.375,50"));
                check("PDF real: cambiar el importe conservando la fuente",
                    inPlace && totalNow is not null && totalNow.OriginalFontName == total!.OriginalFontName &&
                    doc.Search("1.250,00", true, CancellationToken.None).Count == 0,
                    $"enSitio={inPlace} fuente={total?.OriginalFontName} -> {totalNow?.OriginalFontName}");

                // Reescribir un párrafo con letras que la fuente incrustada no tiene (Ñ, ¿, ü)
                var notes = doc.GetTextBlocks(0).FirstOrDefault(b => b.Text.Contains("Observaciones"));
                if (notes is not null)
                {
                    var layout = new TextLayout("Observaciones: ¿Pingüino? Ñandú. El soporte remoto es de lunes a sábado (ref. #12 & $30).",
                        notes.Origin, notes.Width, notes.FontSize, notes.LineSpacing, notes.Family, notes.Bold, notes.Italic,
                        notes.Color, notes.Align, notes.Ux, notes.Uy, SystemFamily: notes.InstalledFamily, KeepOriginalFont: true,
                        OriginalObjectIndex: notes.MainObjectIndex, OriginalChars: notes.OriginalChars, OriginalFontName: notes.OriginalFontName);
                    string used = doc.ReplaceTextBlock(0, notes.ObjectIndices, layout);
                    string pageText = doc.GetPageText(0).Replace("\r", " ").Replace("\n", " ");
                    int at = pageText.IndexOf("Observaciones", StringComparison.Ordinal);
                    string line = at >= 0 ? pageText.Substring(at, Math.Min(80, pageText.Length - at)) : "";
                    check("PDF real: párrafo con letras nuevas", doc.Search("¿Pingüino? Ñandú. El soporte remoto es de lunes a sábado", true, CancellationToken.None).Count == 1 &&
                                                                 doc.Search("de 9 a 18 horas", true, CancellationToken.None).Count == 0,
                        $"fuente usada='{used}' texto='{line}'");
                    if (FontResolver.IsInstalled("Calibri"))
                        check("PDF real: letras nuevas con la fuente equivalente de Windows", used.Contains("Calibri"), $"fuente usada='{used}'");
                }
                else check("PDF real: párrafo con letras nuevas", false, "no se encontró el párrafo");
                doc.Save(P("factura_editada.pdf"));
            }

            using (var again = PdfDocument.Open(P("factura_editada.pdf")))
            {
                string text = again.GetPageText(0);
                var look = again.RenderPage(0, 595, 842)!;
                long size = new FileInfo(P("factura_editada.pdf")).Length, originalSize = new FileInfo(P("factura_word.pdf")).Length;
                check("PDF real: la fuente se incrusta solo en parte (el archivo no se dispara)", size < originalSize + 150_000,
                    $"original={originalSize / 1024} KB editado={size / 1024} KB");
                check("PDF real: guardado y vuelto a abrir",
                    text.Contains("1.375,50") && text.Contains("Ñandú") && text.Contains("Talleres Ejemplo") && text.Contains("Mantenimiento") &&
                    InkIn(look, 0, 0, 1, 1) > 2000, $"tinta={InkIn(look, 0, 0, 1, 1)}");
            }

            // Firmar el original (tal cual sale del procesador de textos) y el editado
            using var rsa = RSA.Create(2048);
            using var temp = new CertificateRequest("CN=Prueba Pliego, O=Pruebas", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(1));
            using var cert = X509CertificateLoader.LoadPkcs12(temp.Export(X509ContentType.Pfx, "x"), "x",
                X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
            foreach (var (input, output) in new[] { ("factura_word.pdf", "factura_word_firmada.pdf"), ("factura_editada.pdf", "factura_editada_firmada.pdf") })
            {
                byte[] signed = PdfSigner.Sign(File.ReadAllBytes(P(input)), cert, new SignatureRequest
                {
                    PageIndex = 0, Rectangle = new double[] { 320, 60, 540, 120 }, Reason = "Conforme", Location = "Málaga",
                    Style = output.StartsWith("factura_word") ? StampStyle.Formal : StampStyle.Destacado
                });
                File.WriteAllBytes(P(output), signed);
                var checks = PdfSigner.Verify(signed);
                using var signedDoc = PdfDocument.Open(P(output));
                check($"PDF real: firmar {input}", checks.Count == 1 && checks[0].IntegrityOk && checks[0].CoversWholeDocument &&
                                                   signedDoc.SignatureCount == 1 && signedDoc.GetPageText(0).Contains("Talleres Ejemplo"),
                    Describe(checks));
            }
        }
        catch (Exception ex)
        {
            check("PDF real", false, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static string Sample(string folder, string name) =>
        Path.GetFullPath(Path.Combine(folder, "..", "src", "Pliego", "Diagnostics", "Muestras", name));

    /// <summary>Fallos encontrados en las pruebas de Windows 10 (informe del 5/12/2026).</summary>
    /// <summary>Fallos del informe de la 0.9.10 en Windows 10: combinar (A1), permisos (A2), CropBox (M1), enlaces (M3).</summary>
    private static void RunReport0910Tests(string folder, Action<string, bool, string> check)
    {
        string P(string name) => Path.Combine(folder, name);

        // A1 + M3: combinar con formularios (dos veces el mismo, relleno), enlaces y marcadores y uno firmado.
        // Antes, PDFium se caía (el proceso entero) al dibujar los campos copiados.
        try
        {
            string form = P("formulario_relleno.pdf"), links = Sample(folder, "marcadores_enlaces.pdf");
            var merged = PdfDocument.CreateEmpty();
            int at = 0;
            var starts = new List<int>();
            foreach (string file in new[] { P("muestra.pdf"), form, form, links, P("firmado1.pdf") })
            {
                starts.Add(at);
                at += merged.InsertDocument(file, at, null);
            }
            var rebuilt = merged.CompleteImports(bookmarks: true);
            if (rebuilt is not null) merged.Dispose();
            using var doc = rebuilt ?? merged;
            int formPage = starts[1], secondForm = starts[2];
            for (int i = 0; i < doc.PageCount; i++) doc.RenderPage(i, 120, 170);
            var first = doc.GetFormFields(formPage);
            var second = doc.GetFormFields(secondForm);
            bool values = first.Any(f => f.Value == "José Pérez Núñez") && second.Any(f => f.Value == "José Pérez Núñez");
            bool renamed = first.Any(f => f.Name == "nombre") && second.Any(f => f.Name == "nombre_2");
            check("combinar formularios sin cerrarse: campos y valores de cada uno", doc.HasForm && values && renamed,
                $"campos={first.Count}+{second.Count} nombres={string.Join(",", second.Select(f => f.Name))}");
            check("combinar un PDF firmado: la firma no pasa (ya no sería válida)", doc.SignatureCount == 0, $"firmas={doc.SignatureCount}");
            doc.Save(P("combinado.pdf"));

            var reader = new PdfFileReader(File.ReadAllBytes(P("combinado.pdf")));
            var pages = reader.GetPageRefs();
            int linksOk = 0, linksTotal = 0;
            for (int i = starts[3]; i < starts[4]; i++)
                if (reader.Resolve(((PdfDict)reader.Resolve(pages[i])!).Get("Annots")) is PdfArray annots)
                    foreach (var a in annots.Items)
                        if (reader.Resolve(a) is PdfDict link && link.GetName("Subtype") == "Link" && link.Get("A") is null)
                        {
                            linksTotal++;
                            if (reader.Resolve(link.Get("Dest")) is PdfArray d && d.Items[0] is PdfRef target && pages.FindIndex(p => p.Number == target.Number) == i + 1)
                                linksOk++;
                        }
            var outlines = reader.Resolve(reader.Catalog.Get("Outlines")) as PdfDict;
            int marks = 0;
            for (var item = outlines?.Get("First"); item is PdfRef r && marks < 50; item = ((PdfDict)reader.Resolve(r)!).Get("Next")) marks++;
            check("combinar: enlaces internos a su página nueva y un marcador por archivo",
                linksTotal >= 4 && linksOk == linksTotal && marks == 5, $"enlaces={linksOk}/{linksTotal} marcadores={marks}");

            // A1 (0.9.11): grupos de opción (radio) y campos con hijos. PDFium deja el /Parent de los widgets con el
            // número de objeto del PDF de origen, que aquí es otra cosa (una imagen, otro campo…)
            string options = Sample(folder, "formulario_opciones.pdf");
            var withOptions = PdfDocument.CreateEmpty();
            int optStart = withOptions.InsertDocument(P("muestra.pdf"), 0, null);
            withOptions.InsertDocument(options, optStart, null);
            withOptions.InsertDocument(options, optStart + 1, null);
            var rebuiltOptions = withOptions.CompleteImports(bookmarks: true);
            if (rebuiltOptions is not null) withOptions.Dispose();
            using (var optionsDoc = rebuiltOptions ?? withOptions)
            {
                for (int i = 0; i < optionsDoc.PageCount; i++) optionsDoc.RenderPage(i, 120, 170);
                var radios1 = optionsDoc.GetFormFields(optStart).Where(f => f.Kind == FormFieldKind.RadioButton).ToList();
                var radios2 = optionsDoc.GetFormFields(optStart + 1).Where(f => f.Kind == FormFieldKind.RadioButton).ToList();
                optionsDoc.Save(P("combinado_opciones.pdf"));
                var r = new PdfFileReader(File.ReadAllBytes(P("combinado_opciones.pdf")));
                var acro = (PdfDict)r.Resolve(r.Catalog.Get("AcroForm"))!;
                var fieldEntries = ((PdfArray)r.Resolve(acro.Get("Fields"))!).Items.Select(f => r.Resolve(f) as PdfDict).ToList();
                bool allFields = fieldEntries.All(f => f is not null && (f.Get("FT") is not null || f.Get("Kids") is not null) && f.Get("Subtype") is not PdfName { Raw: "Form" });
                var names = fieldEntries.Select(f => (f?.Get("T") as PdfString)?.Text ?? "?").ToList();
                int badParents = 0;
                foreach (var pageRef in r.GetPageRefs())
                    if (r.Resolve(((PdfDict)r.Resolve(pageRef)!).Get("Annots")) is PdfArray annots)
                        foreach (var a in annots.Items)
                            if (r.Resolve(a) is PdfDict w && w.GetName("Subtype") == "Widget" && w.Get("Parent") is { } parent &&
                                (r.Resolve(parent) is not PdfDict pd || (pd.Get("FT") is null && pd.Get("T") is null) || pd.GetName("Subtype") == "Widget"))
                                badParents++;
                check("combinar: grupos de opción con su campo (radio)",
                    allFields && badParents == 0 && radios1.Count == 5 && radios2.Count == 5 &&
                    names.Contains("tipo") && names.Contains("tipo_2") && names.Contains("pago_2"),
                    $"campos={string.Join(",", names)} radio={radios1.Count}+{radios2.Count} padres_mal={badParents}");
            }

            // Insertar un formulario en un documento abierto (Insertar PDF / arrastrar)
            using var open = PdfDocument.Open(P("muestra.pdf"));
            open.InsertDocument(form, 1, null);
            using var inserted = open.CompleteImports(bookmarks: false);
            inserted?.RenderPage(1, 120, 170);
            check("insertar un formulario en un PDF abierto", inserted is not null && inserted.GetFormFields(1).Count > 0, "");
        }
        catch (Exception ex)
        {
            check("combinar formularios", false, ex.ToString());
        }

        // A2: PDF que no permite imprimir, copiar ni modificar (sin contraseña de apertura, como el 05 del informe)
        try
        {
            using (var plain = PdfDocument.Open(P("muestra.pdf")))
                File.WriteAllBytes(P("restringido.pdf"), PdfEncryptor.Encrypt(plain.SaveToBytesWithoutSecurity(), "", "Duena456",
                    new PdfPermissions(Print: false, Copy: false, Edit: false, Comment: true, FillForms: true)));
            using var restricted = PdfDocument.Open(P("restringido.pdf"));
            var p = restricted.Permissions;
            bool rules = !MainWindow.IsAllowed(p, DocAction.Print) && !MainWindow.IsAllowed(p, DocAction.Modify) &&
                         !MainWindow.IsAllowed(p, DocAction.Copy) && !MainWindow.IsAllowed(p, DocAction.Sign) &&
                         MainWindow.IsAllowed(p, DocAction.Annotate);
            check("PDF restringido: imprimir, modificar, copiar y firmar bloqueados; comentar permitido", p.Restricted && rules, p.ToString());
            using var target = PdfDocument.CreateEmpty();
            bool refused;
            try
            {
                target.InsertDocument(P("restringido.pdf"), 0, null);
                refused = false;
            }
            catch (InvalidOperationException)
            {
                refused = true;
            }
            check("PDF restringido: no se puede sacar a otro documento combinando", refused, "");
        }
        catch (Exception ex)
        {
            check("PDF restringido", false, ex.ToString());
        }

        // M1: página con CropBox que no empieza en 0,0 (se veía en blanco). Variantes de prueba en selftest\m1_*.pdf
        foreach (string variant in Directory.GetFiles(folder, "m1_*.pdf"))
            try
            {
                using var doc = PdfDocument.Open(variant);
                var size = doc.GetPageSize(4);
                int ink = InkIn(doc.RenderPage(4, (int)(size.Width / 2), (int)(size.Height / 2))!, 0, 0, 1, 1);
                check($"CropBox desplazado ({Path.GetFileName(variant)})", ink > 500, $"tamaño={size.Width:0}x{size.Height:0} tinta={ink}");
            }
            catch (Exception ex)
            {
                check($"CropBox desplazado ({Path.GetFileName(variant)})", false, ex.Message);
            }
        try
        {
            using var doc = PdfDocument.Open(Sample(folder, "rotadas_cropbox.pdf"));
            var size = doc.GetPageSize(4);
            var look = doc.RenderPage(4, (int)(size.Width / 2), (int)(size.Height / 2))!;
            int ink = InkIn(look, 0, 0, 1, 1);
            using var copy = doc.CreatePrintCopy()!;
            int printInk = InkIn(copy.RenderPage(4, (int)(size.Width / 2), (int)(size.Height / 2))!, 0, 0, 1, 1);
            string text = doc.GetPageText(4);
            check("página con CropBox desplazado: se ve y se imprime", ink > 500 && printInk > 500 && text.Contains("ARRIBA-DERECHA"),
                $"tamaño={size.Width:0}x{size.Height:0} tinta={ink} impresión={printInk}");
        }
        catch (Exception ex)
        {
            check("página con CropBox", false, ex.ToString());
        }
    }

    private static void RunWindows10ReportTests(string folder, Action<string, bool, string> check, Action<string> info)
    {
        string P(string name) => Path.Combine(folder, name);

        // A1: números de página y marca de agua con fuentes compartidas entre páginas o heredadas del árbol de páginas
        foreach (string sample in new[] { "marcadores_enlaces.pdf", "recursos_heredados.pdf", "fuente_sin_usar.pdf" })
        {
            string source = Sample(folder, sample);
            if (!File.Exists(source)) { info("Falta la muestra " + sample); continue; }
            try
            {
                string output = P("R_numeros_marca_" + sample);
                using (var doc = PdfDocument.Open(source))
                {
                    for (int i = 0; i < doc.PageCount; i++) doc.RenderPage(i, 200, 280); // como la vista: páginas ya cargadas
                    doc.AddPageNumbers("Página {n} de {total}", PageNumberPosition.BottomCenter, 10, 1);
                    doc.AddWatermark("BORRADOR", System.Windows.Media.Color.FromRgb(200, 30, 30), 0.25);
                    var raw = PdfResourceCheck.MissingFonts(doc.SaveToBytes());
                    if (raw.Count > 0) info($"{sample}: PDFium dejaba sin fuente {raw.Count} referencias (se reparan al guardar)");
                    doc.Save(output);
                }
                var missing = PdfResourceCheck.MissingFonts(File.ReadAllBytes(output));
                using var again = PdfDocument.Open(output);
                bool texts = Enumerable.Range(0, again.PageCount).All(i => again.GetPageText(i).Contains($"Página {i + 1} de {again.PageCount}"));
                check($"números de página y marca de agua: fuentes en los recursos ({sample})", missing.Count == 0 && texts,
                    missing.Count == 0 ? "" : string.Join(", ", missing.Take(6)));
            }
            catch (Exception ex)
            {
                check($"números de página y marca de agua ({sample})", false, ex.Message);
            }
        }

        // A5: resaltar arrastrando el ratón a lo largo de la línea (arrastre fino, sin pasar por el centro de las letras)
        try
        {
            using var doc = PdfDocument.Open(P("muestra.pdf"));
            // «Pagina 1 de prueba»: x=72, línea base y=760, 28 pt → se arrastra a 2 puntos por encima de la línea base
            double y = (842.0 - 762) / 842;
            int lines = doc.AddTextMarkup(0, new Rect(90.0 / 595, y, 200.0 / 595, 1.0 / 842), MarkupKind.Highlight, Colors.Yellow);
            int underline = doc.AddTextMarkup(0, new Rect(75.0 / 595, (842.0 - 727) / 842, 120.0 / 595, 0.5 / 842), MarkupKind.Underline, Colors.Blue);
            check("resaltar y subrayar arrastrando a lo largo de la línea", lines >= 1 && underline >= 1, $"resaltado={lines} subrayado={underline}");
        }
        catch (Exception ex)
        {
            check("resaltar arrastrando", false, ex.Message);
        }

        RunReport0910Tests(folder, check);

        // M5: permisos de un PDF restringido (el «protegido.pdf» de las pruebas no permite copiar)
        try
        {
            using var user = PdfDocument.Open(P("protegido.pdf"), "Prueba123");
            using var owner = PdfDocument.Open(P("protegido.pdf"), "Duena456");
            check("PDF restringido: se leen sus permisos", user.Permissions is { Copy: false, Restricted: true } && !owner.Permissions.Restricted,
                $"usuario={user.Permissions} propietario={owner.Permissions}");
        }
        catch (Exception ex)
        {
            check("PDF restringido: permisos", false, ex.Message);
        }

        // M9: las notas, formas y dibujos llevan su apariencia (/AP) para que los vean otros lectores
        try
        {
            string text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(P("comentarios.pdf")));
            int annots = System.Text.RegularExpressions.Regex.Matches(text, @"/Subtype\s*/(Text|Square|Circle|Ink)\b").Count;
            int withAp = System.Text.RegularExpressions.Regex.Matches(text, @"/AP\s*<<").Count;
            check("comentarios con apariencia (/AP)", annots > 0 && withAp >= annots, $"anotaciones={annots} con /AP={withAp}");
        }
        catch (Exception ex)
        {
            check("comentarios con apariencia", false, ex.Message);
        }

        // M8: imprimir en vectores, a «Microsoft Print to PDF» dejando el resultado en un archivo
        try
        {
            string? printer = null;
            string? why = null;
            try
            {
                using var server = new System.Printing.LocalPrintServer();
                printer = server.GetPrintQueues().Select(q => q.FullName)
                    .FirstOrDefault(n => n.Equals("Microsoft Print to PDF", StringComparison.OrdinalIgnoreCase));
                if (printer is null) why = "no está «Microsoft Print to PDF»";
            }
            catch (Exception ex)
            {
                why = "el servicio de impresión (Cola de impresión) no responde: " + ex.Message;
            }
            if (printer is null) check($"impresión en vectores (OMITIDA: {why})", true, "");
            else
            {
                string output = P("impreso_vectores.pdf");
                if (File.Exists(output)) File.Delete(output);
                using var source = PdfDocument.Open(P("muestra.pdf"));
                var pages = Enumerable.Range(0, source.PageCount).ToList();
                bool sent;
                using (var copy = source.CreatePrintCopy()!)
                    sent = VectorPrinter.Print(copy, printer, null, pages, true, "Pliego autoprueba", output);
                PdfDocument? printed = null;
                long size = 0;
                for (int i = 0; sent && i < 80 && printed is null; i++)
                {
                    Thread.Sleep(500);
                    try
                    {
                        if (!File.Exists(output) || (size = new FileInfo(output).Length) == 0) continue;
                        var candidate = PdfDocument.Open(output);
                        if (candidate.PageCount == pages.Count) printed = candidate;
                        else candidate.Dispose();
                    }
                    catch (Exception)
                    {
                        // la cola de impresión aún lo está escribiendo
                    }
                }
                using (printed)
                {
                    var look = printed?.RenderPage(0, 400, 566);
                    check("impresión en vectores (Microsoft Print to PDF)",
                        sent && printed is not null && size < 150_000L * pages.Count && look is not null && InkIn(look, 0, 0, 1, 1) > 100,
                        $"enviado={sent} páginas={printed?.PageCount}/{pages.Count} tamaño={size / 1024} KB");
                }
            }
        }
        catch (Exception ex)
        {
            check("impresión en vectores", false, ex.Message);
        }

        // A2/A3: editar una línea con fuente incrustada «a trozos» añadiendo letras que no tiene, y añadir texto con
        // símbolos y chino: nada debe salir como «ÿ» ni como cuadros, y lo que ya estaba no se puede perder
        string multi = Sample(folder, "multialfabeto.pdf");
        if (File.Exists(multi))
        {
            try
            {
                string output = P("R_edicion_multialfabeto.pdf");
                string wanted = "Símbolos: → ✓ ✗ Жизнь ÷ ½ ß Ж æ € 中文";
                using (var doc = PdfDocument.Open(multi))
                {
                    var block = doc.GetTextBlocks(0).First(b => b.Text.Contains("Símbolos"));
                    var layout = new TextLayout(wanted, block.Origin, block.Width + 200, block.FontSize, block.LineSpacing, block.Family,
                        block.Bold, block.Italic, block.Color, block.Align, block.Ux, block.Uy, SystemFamily: block.InstalledFamily,
                        KeepOriginalFont: true, OriginalObjectIndex: block.MainObjectIndex, OriginalChars: block.OriginalChars,
                        OriginalFontName: block.OriginalFontName);
                    doc.ReplaceTextBlock(0, block.ObjectIndices, layout);
                    doc.AddText(0, 0.12, 0.5, "Añadido: Ж ✓ → 中文 €", 12, FontChoice.Sans, false);
                    doc.Save(output);
                }
                using var again = PdfDocument.Open(output);
                string text = again.GetPageText(0).Replace("\r", "").Replace("\n", " ");
                var missing = PdfResourceCheck.MissingFonts(File.ReadAllBytes(output));
                bool kept = wanted.Split(' ').All(w => text.Contains(w));
                bool clean = !text.Contains('\uFFFE') && !text.Contains('\uFFFD') && text.Contains("✓ ✗");
                check("editar texto con letras que la fuente no tiene: no se pierde nada", kept && clean && !text.Contains('ÿ') && missing.Count == 0,
                    $"texto='{text.Substring(0, Math.Min(140, text.Length))}' {string.Join(",", missing)}");
                check("añadir texto con símbolos y chino", text.Contains("Ж") && text.Contains("✓") && text.Contains("中文") && text.Contains("→"),
                    $"texto='{text.Substring(0, Math.Min(140, text.Length))}'");
                var look = again.RenderPage(0, 595, 842)!;
                check("editar texto multialfabeto: se ve", InkIn(look, 0.1, 0.08, 0.7, 0.14) > 200, $"tinta={InkIn(look, 0.1, 0.08, 0.7, 0.14)}");
            }
            catch (Exception ex)
            {
                check("editar texto multialfabeto", false, ex.GetType().Name + ": " + ex.Message);
            }
        }
    }

    /// <summary>Intersección sobre unión de dos recuadros (1 = iguales).</summary>
    private static double Overlap(Rect a, Rect b)
    {
        var i = Rect.Intersect(a, b);
        if (i.IsEmpty) return 0;
        double inter = i.Width * i.Height;
        return inter / (a.Width * a.Height + b.Width * b.Height - inter);
    }

    private static string R(Rect r) => FormattableString.Invariant($"[{r.X:0.000},{r.Y:0.000} {r.Width:0.000}x{r.Height:0.000}]");

    private static int InkIn(BitmapSource bitmap, double x0, double y0, double x1, double y1)
    {
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr32, null, 0);
        int width = converted.PixelWidth, height = converted.PixelHeight, stride = width * 4;
        var data = new byte[stride * height];
        converted.CopyPixels(data, stride, 0);
        int count = 0;
        for (int y = (int)(y0 * height); y < (int)(y1 * height); y++)
            for (int x = (int)(x0 * width); x < (int)(x1 * width); x++)
            {
                int i = y * stride + x * 4;
                if (data[i] < 220 || data[i + 1] < 220 || data[i + 2] < 220) count++;
            }
        return count;
    }

    private static bool IsNormalized(Rect r) =>
        r.X >= 0 && r.Y >= 0 && r.Width > 0 && r.Height > 0 && r.Right <= 1.001 && r.Bottom <= 1.001;

    private static int FirstPageWith(PdfDocument doc, string text) =>
        doc.Search(text, true, CancellationToken.None).Select(h => h.PageIndex).DefaultIfEmpty(-1).First();

    /// <summary>True si el bitmap tiene algo dibujado (no es todo blanco).</summary>
    private static bool HasInk(BitmapSource bitmap)
    {
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr32, null, 0);
        int stride = converted.PixelWidth * 4;
        var data = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(data, stride, 0);
        int dark = 0;
        for (int i = 0; i < data.Length; i += 4)
            if (data[i] < 200 || data[i + 1] < 200 || data[i + 2] < 200) dark++;
        return dark > 50;
    }

    private static void WriteTestImage(string path, bool jpeg)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (jpeg) dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 900, 600));
            dc.DrawRectangle(Brushes.SteelBlue, null, new Rect(40, 40, 400, 250));
            dc.DrawEllipse(Brushes.OrangeRed, null, new Point(620, 330), 180, 180);
            var text = new FormattedText(jpeg ? "Foto de prueba" : "Imagen PNG", System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 48, Brushes.Black, 1.0);
            dc.DrawText(text, new Point(60, 480));
        }
        var bitmap = new RenderTargetBitmap(900, 600, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder { QualityLevel = 90 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}

/// <summary>Genera un PDF de texto sencillo, escrito a mano (útil para pruebas).</summary>
internal static class SamplePdf
{
    private static string PageContent(int i)
    {
        var content = new StringBuilder();
        content.Append($"BT /F1 28 Tf 72 760 Td (Pagina {i} de prueba) Tj ET\n");
        content.Append("BT /F1 14 Tf 72 720 Td (Documento generado por la autoprueba de Pliego.) Tj ET\n");
        if (i == 2 || i == 3)
            content.Append("BT /F1 14 Tf 72 690 Td (Este texto incluye la palabra contrato para buscar.) Tj ET\n");
        content.Append("0.2 0.4 0.8 rg 72 400 200 120 re f\n");
        return content.ToString();
    }

    /// <summary>Página con un título centrado en negrita y dos párrafos (para probar la edición por párrafos).</summary>
    public static void WriteParagraphs(string path)
    {
        var content = new StringBuilder();
        // Título centrado: Helvetica-Bold 18 pt, ancho aproximado calculado con las métricas reales de la fuente
        string title = "Titulo centrado";
        double titleWidth = title.Sum(ch => HelveticaBoldWidth(ch)) * 18 / 1000.0;
        content.Append($"BT /F2 18 Tf {((595 - titleWidth) / 2).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} 770 Td ({title}) Tj ET\n");
        string[] lines =
        {
            "Esta es la primera linea de un parrafo de prueba que ocupa",
            "varias lineas seguidas con el mismo margen izquierdo y",
            "el mismo interlineado, como en un documento de Word que",
            "termina aqui en la cuarta linea del parrafo."
        };
        for (int i = 0; i < lines.Length; i++)
            content.Append($"BT /F1 12 Tf 72 {700 - i * 15} Td ({lines[i]}) Tj ET\n");
        content.Append("BT /F1 12 Tf 72 560 Td (Segundo parrafo separado por un espacio grande.) Tj ET\n");
        content.Append("BT /F1 12 Tf 72 545 Td (Tiene dos lineas.) Tj ET\n");
        string stream = content.ToString();

        var objects = new SortedDictionary<int, string>
        {
            [1] = "<< /Type /Catalog /Pages 2 0 R >>",
            [2] = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            [3] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R /F2 6 0 R >> >> /Contents 4 0 R >>",
            [4] = $"<< /Length {Encoding.ASCII.GetByteCount(stream)} >>\nstream\n{stream}endstream",
            [5] = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            [6] = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>"
        };
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new long[7];
        foreach (var (id, body) in objects)
        {
            offsets[id] = pdf.Length;
            pdf.Append($"{id} 0 obj\n{body}\nendobj\n");
        }
        long xref = pdf.Length;
        pdf.Append("xref\n0 7\n0000000000 65535 f \n");
        for (int id = 1; id < 7; id++) pdf.Append($"{offsets[id]:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size 7 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(pdf.ToString()));
    }

    /// <summary>Formulario sencillo: un campo de texto, una casilla y una lista desplegable.</summary>
    public static void WriteForm(string path)
    {
        string content = "BT /F1 12 Tf 50 775 Td (Nombre:) Tj ET\nBT /F1 12 Tf 50 742 Td (Acepto:) Tj ET\nBT /F1 12 Tf 50 705 Td (Provincia:) Tj ET\n";
        string on = "0 0 0 RG 1.5 w 2 2 m 12 12 l S 2 12 m 12 2 l S\n";
        var objects = new SortedDictionary<int, string>
        {
            [1] = "<< /Type /Catalog /Pages 2 0 R /AcroForm 5 0 R >>",
            [2] = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            [3] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 8 0 R >> >> /Contents 4 0 R /Annots [6 0 R 7 0 R 9 0 R] >>",
            [4] = $"<< /Length {content.Length} >>\nstream\n{content}endstream",
            [5] = "<< /Fields [6 0 R 7 0 R 9 0 R] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv 8 0 R >> >> >>",
            [6] = "<< /Type /Annot /Subtype /Widget /FT /Tx /T (nombre) /Rect [120 768 400 790] /P 3 0 R /DA (/Helv 12 Tf 0 g) /V () /F 4 /MK << /BC [0 0 0] >> >>",
            [7] = "<< /Type /Annot /Subtype /Widget /FT /Btn /T (acepto) /Rect [120 738 134 752] /P 3 0 R /V /Off /AS /Off /F 4 /MK << /BC [0 0 0] >> /AP << /N << /Yes 10 0 R /Off 11 0 R >> >> >>",
            [8] = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            [9] = "<< /Type /Annot /Subtype /Widget /FT /Ch /Ff 131072 /T (provincia) /Rect [120 698 300 718] /P 3 0 R /Opt [(Malaga) (Sevilla) (Granada)] /V (Malaga) /DA (/Helv 11 Tf 0 g) /F 4 /MK << /BC [0 0 0] >> >>",
            [10] = $"<< /Type /XObject /Subtype /Form /BBox [0 0 14 14] /Length {on.Length} >>\nstream\n{on}endstream",
            [11] = "<< /Type /XObject /Subtype /Form /BBox [0 0 14 14] /Length 0 >>\nstream\n\nendstream"
        };
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new long[12];
        foreach (var (id, body) in objects)
        {
            offsets[id] = pdf.Length;
            pdf.Append($"{id} 0 obj\n{body}\nendobj\n");
        }
        long xref = pdf.Length;
        pdf.Append("xref\n0 12\n0000000000 65535 f \n");
        for (int id = 1; id < 12; id++) pdf.Append($"{offsets[id]:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size 12 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(pdf.ToString()));
    }

    // Anchos (1/1000 em) de Helvetica-Bold para las letras del título de prueba
    private static int HelveticaBoldWidth(char c) => c switch
    {
        ' ' => 278, 'T' => 611, 'i' => 278, 't' => 333, 'u' => 611, 'l' => 278, 'o' => 611,
        'c' => 556, 'e' => 556, 'n' => 611, 'r' => 389, 'a' => 556, 'd' => 611,
        _ => 556
    };

    /// <summary>
    /// Igual que <see cref="Write"/> pero con los diccionarios dentro de un object stream y la
    /// tabla de referencias en un xref stream comprimido (formato habitual de Acrobat).
    /// </summary>
    public static void WriteCompressed(string path, int pageCount)
    {
        int objStmId = 4 + 2 * pageCount;
        int xrefId = objStmId + 1;
        var dictionaries = new SortedDictionary<int, string>
        {
            [1] = "<< /Type /Catalog /Pages 2 0 R >>",
            [3] = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"
        };
        var kids = new List<string>();
        for (int i = 1; i <= pageCount; i++)
        {
            int pageId = 3 + i, contentId = 3 + pageCount + i;
            kids.Add($"{pageId} 0 R");
            dictionaries[pageId] = $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> /Contents {contentId} 0 R >>";
        }
        dictionaries[2] = $"<< /Type /Pages /Kids [{string.Join(" ", kids)}] /Count {pageCount} >>";

        // Object stream: cabecera "num offset ..." + objetos
        var body = new StringBuilder();
        var header = new StringBuilder();
        var indexInStream = new Dictionary<int, int>();
        int k = 0;
        foreach (var (id, text) in dictionaries)
        {
            header.Append($"{id} {body.Length} ");
            body.Append(text).Append('\n');
            indexInStream[id] = k++;
        }
        string headerText = header.ToString().TrimEnd() + "\n";
        byte[] objStmData = Deflate(Encoding.ASCII.GetBytes(headerText + body));

        var w = new PdfWriter();
        w.Raw("%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n");
        var offsets = new Dictionary<int, long>();
        for (int i = 1; i <= pageCount; i++)
        {
            int contentId = 3 + pageCount + i;
            byte[] content = Deflate(Encoding.ASCII.GetBytes(PageContent(i)));
            offsets[contentId] = w.Position;
            w.Raw($"{contentId} 0 obj\n<< /Length {content.Length} /Filter /FlateDecode >>\nstream\n");
            w.Bytes(content);
            w.Raw("\nendstream\nendobj\n");
        }
        offsets[objStmId] = w.Position;
        w.Raw($"{objStmId} 0 obj\n<< /Type /ObjStm /N {dictionaries.Count} /First {Encoding.ASCII.GetByteCount(headerText)} /Length {objStmData.Length} /Filter /FlateDecode >>\nstream\n");
        w.Bytes(objStmData);
        w.Raw("\nendstream\nendobj\n");

        long xrefOffset = w.Position;
        offsets[xrefId] = xrefOffset;
        var rows = new MemoryStream();
        for (int id = 0; id <= xrefId; id++)
        {
            if (id == 0) Row(rows, 0, 0, 65535);
            else if (indexInStream.TryGetValue(id, out int idx)) Row(rows, 2, objStmId, idx);
            else Row(rows, 1, offsets[id], 0);
        }
        byte[] xrefData = Deflate(rows.ToArray());
        w.Raw($"{xrefId} 0 obj\n<< /Type /XRef /Size {xrefId + 1} /W [1 4 2] /Root 1 0 R /Length {xrefData.Length} /Filter /FlateDecode >>\nstream\n");
        w.Bytes(xrefData);
        w.Raw($"\nendstream\nendobj\nstartxref\n{xrefOffset}\n%%EOF\n");
        File.WriteAllBytes(path, w.ToArray());
    }

    private static void Row(MemoryStream rows, int type, long field2, int field3)
    {
        rows.WriteByte((byte)type);
        for (int shift = 24; shift >= 0; shift -= 8) rows.WriteByte((byte)(field2 >> shift));
        rows.WriteByte((byte)(field3 >> 8));
        rows.WriteByte((byte)field3);
    }

    private static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(output, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            z.Write(data, 0, data.Length);
        return output.ToArray();
    }

    public static void Write(string path, int pageCount)
    {
        var objects = new SortedDictionary<int, string>
        {
            [1] = "<< /Type /Catalog /Pages 2 0 R >>",
            [3] = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"
        };

        var kids = new List<string>();
        int next = 4;
        for (int i = 1; i <= pageCount; i++)
        {
            int pageId = next++;
            int contentId = next++;
            kids.Add($"{pageId} 0 R");

            var content = new StringBuilder();
            content.Append($"BT /F1 28 Tf 72 760 Td (Pagina {i} de prueba) Tj ET\n");
            content.Append("BT /F1 14 Tf 72 720 Td (Documento generado por la autoprueba de Pliego.) Tj ET\n");
            if (i == 2 || i == 3)
                content.Append("BT /F1 14 Tf 72 690 Td (Este texto incluye la palabra contrato para buscar.) Tj ET\n");
            content.Append("0.2 0.4 0.8 rg 72 400 200 120 re f\n");
            string stream = content.ToString();

            objects[pageId] = $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] " +
                              $"/Resources << /Font << /F1 3 0 R >> >> /Contents {contentId} 0 R >>";
            objects[contentId] = $"<< /Length {Encoding.ASCII.GetByteCount(stream)} >>\nstream\n{stream}endstream";
        }
        objects[2] = $"<< /Type /Pages /Kids [{string.Join(" ", kids)}] /Count {pageCount} >>";

        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new long[next];
        foreach (var (id, body) in objects)
        {
            offsets[id] = pdf.Length;
            pdf.Append($"{id} 0 obj\n{body}\nendobj\n");
        }

        long xref = pdf.Length;
        pdf.Append($"xref\n0 {next}\n0000000000 65535 f \n");
        for (int id = 1; id < next; id++) pdf.Append($"{offsets[id]:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {next} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");

        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(pdf.ToString()));
    }
}
