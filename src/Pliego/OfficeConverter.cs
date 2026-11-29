using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Pliego;

/// <summary>
/// Convierte documentos de Word, Excel y PowerPoint a PDF con el Office instalado en el equipo (el mismo motor
/// que «Guardar como PDF», así el resultado es idéntico). Si no hay Office, usa LibreOffice si está instalado.
///
/// Excel: cada hoja se ajusta al ancho de la página (y en horizontal si es más ancha que alta), para que las
/// columnas no se corten en varias hojas, que es el problema típico al pasar un Excel a PDF.
/// El archivo original nunca se modifica (se abre en solo lectura).
/// </summary>
public static class OfficeConverter
{
    public static readonly string[] WordExtensions = { ".doc", ".docx", ".docm", ".rtf", ".odt", ".txt" };
    public static readonly string[] ExcelExtensions = { ".xls", ".xlsx", ".xlsm", ".xlsb", ".ods", ".csv" };
    public static readonly string[] PowerPointExtensions = { ".ppt", ".pptx", ".pptm", ".odp" };

    public static bool IsSupported(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return WordExtensions.Contains(ext) || ExcelExtensions.Contains(ext) || PowerPointExtensions.Contains(ext);
    }

    public static string FileFilter =>
        "Documentos de Office|" + string.Join(";", WordExtensions.Concat(ExcelExtensions).Concat(PowerPointExtensions).Select(e => "*" + e)) +
        "|Word|" + string.Join(";", WordExtensions.Select(e => "*" + e)) +
        "|Excel|" + string.Join(";", ExcelExtensions.Select(e => "*" + e)) +
        "|PowerPoint|" + string.Join(";", PowerPointExtensions.Select(e => "*" + e));

    /// <summary>¿Qué hay instalado para convertir? (para informar al usuario)</summary>
    public static string? AvailableEngine()
    {
        if (Type.GetTypeFromProgID("Word.Application") is not null || Type.GetTypeFromProgID("Excel.Application") is not null)
            return "Microsoft Office";
        return FindLibreOffice() is not null ? "LibreOffice" : null;
    }

    /// <summary>PDF de salida junto al original («Informe.xlsx» → «Informe.pdf», o «Informe (2).pdf» si ya existe).</summary>
    public static string OutputPathFor(string input)
    {
        string folder = Path.GetDirectoryName(input) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string name = Path.GetFileNameWithoutExtension(input);
        string path = Path.Combine(folder, name + ".pdf");
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{name} ({i}).pdf");
        return path;
    }

    /// <summary>Convierte en un hilo aparte (Office necesita un hilo STA) con un tiempo máximo.</summary>
    public static Task<string> ConvertAsync(string input, string output, TimeSpan timeout)
    {
        var done = new TaskCompletionSource<string>();
        var thread = new Thread(() =>
        {
            try
            {
                Convert(input, output);
                done.TrySetResult(output);
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
        }) { IsBackground = true, Name = "Conversión a PDF" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return Task.WhenAny(done.Task, Task.Delay(timeout)).ContinueWith(t =>
            t.Result == done.Task ? done.Task.Result : throw new TimeoutException("La conversión está tardando demasiado."));
    }

    private static void Convert(string input, string output)
    {
        string ext = Path.GetExtension(input).ToLowerInvariant();
        Exception? officeError = null;
        try
        {
            if (ExcelExtensions.Contains(ext) && TryExcel(input, output)) return;
            if (WordExtensions.Contains(ext) && TryWord(input, output)) return;
            if (PowerPointExtensions.Contains(ext) && TryPowerPoint(input, output)) return;
        }
        catch (Exception ex)
        {
            officeError = ex;
            Logger.Error(ex, "Conversión con Office");
        }

        if (FindLibreOffice() is { } soffice)
        {
            ConvertWithLibreOffice(soffice, input, output);
            return;
        }
        if (officeError is not null)
            throw new InvalidOperationException(Friendly(officeError), officeError);
        throw new InvalidOperationException(
            "Para convertir documentos de Office a PDF hace falta tener instalado Microsoft Office o LibreOffice (gratuito).");
    }

    private static string Friendly(Exception ex)
    {
        string message = ex is COMException or TargetInvocationException ? (ex.InnerException?.Message ?? ex.Message) : ex.Message;
        if (message.Contains("impresora", StringComparison.OrdinalIgnoreCase) || message.Contains("printer", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("PageSetup", StringComparison.OrdinalIgnoreCase))
            return "Office necesita una impresora instalada (vale «Microsoft Print to PDF») para calcular las páginas. " +
                   "Comprueba que el servicio de impresión de Windows está activo. Detalle: " + message;
        return "Office no pudo convertir el documento: " + message;
    }

    private static object? Create(string progId)
    {
        var type = Type.GetTypeFromProgID(progId);
        return type is null ? null : Activator.CreateInstance(type);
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

    private static bool TryExcel(string input, string output)
    {
        dynamic? app = Create("Excel.Application");
        if (app is null) return false;
        dynamic? book = null;
        try
        {
            app.Visible = false;
            app.DisplayAlerts = false;
            app.ScreenUpdating = false;
            book = app.Workbooks.Open(input, 0, true); // sin actualizar vínculos, solo lectura
            dynamic sheets = book.Worksheets;
            int count = (int)sheets.Count;
            for (int i = 1; i <= count; i++)
            {
                dynamic sheet = sheets.Item(i);
                try
                {
                    if ((int)sheet.Visible == -1) // xlSheetVisible (las ocultas no se tocan, Excel no las exporta)
                    {
                        dynamic used = sheet.UsedRange;
                        double width = (double)used.Width, height = (double)used.Height;
                        dynamic setup = sheet.PageSetup;
                        setup.Zoom = false;
                        setup.FitToPagesWide = 1;     // todas las columnas en el ancho de la página
                        setup.FitToPagesTall = false; // las filas que hagan falta
                        if (width > height * 0.9) setup.Orientation = 2; // xlLandscape
                        setup.CenterHorizontally = true;
                        Release(setup);
                        Release(used);
                    }
                }
                catch (Exception ex)
                {
                    // Sin impresora, Excel no deja tocar la página: se exporta como esté
                    Logger.Error(ex, "Ajuste de página de Excel");
                }
                Release(sheet);
            }
            Release(sheets);
            book.ExportAsFixedFormat(0, output, 0, true, false); // xlTypePDF, calidad estándar, propiedades, respetar áreas de impresión
            return File.Exists(output);
        }
        finally
        {
            try
            {
                book?.Close(false);
            }
            catch (Exception)
            {
                // nada
            }
            try
            {
                app.Quit();
            }
            catch (Exception)
            {
                // nada
            }
            Release(book);
            Release(app);
        }
    }

    private static bool TryWord(string input, string output)
    {
        dynamic? app = Create("Word.Application");
        if (app is null) return false;
        dynamic? doc = null;
        try
        {
            app.Visible = false;
            app.DisplayAlerts = 0; // wdAlertsNone
            doc = app.Documents.Open(input, false, true, false); // sin confirmar conversión, solo lectura, sin recientes
            doc.ExportAsFixedFormat(output, 17); // wdExportFormatPDF
            return File.Exists(output);
        }
        finally
        {
            try
            {
                doc?.Close(false);
            }
            catch (Exception)
            {
                // nada
            }
            try
            {
                app.Quit(false);
            }
            catch (Exception)
            {
                // nada
            }
            Release(doc);
            Release(app);
        }
    }

    private static bool TryPowerPoint(string input, string output)
    {
        dynamic? app = Create("PowerPoint.Application");
        if (app is null) return false;
        dynamic? presentation = null;
        try
        {
            presentation = app.Presentations.Open(input, -1, 0, 0); // solo lectura, sin título, sin ventana
            presentation.SaveAs(output, 32); // ppSaveAsPDF
            return File.Exists(output);
        }
        finally
        {
            try
            {
                presentation?.Close();
            }
            catch (Exception)
            {
                // nada
            }
            try
            {
                if ((int)app.Presentations.Count == 0) app.Quit();
            }
            catch (Exception)
            {
                // nada
            }
            Release(presentation);
            Release(app);
        }
    }

    private static string? FindLibreOffice()
    {
        foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string path = Path.Combine(Environment.GetFolderPath(root), "LibreOffice", "program", "soffice.exe");
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private static void ConvertWithLibreOffice(string soffice, string input, string output)
    {
        string temp = Path.Combine(Path.GetTempPath(), "pliego-office-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var start = new ProcessStartInfo(soffice)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in new[] { "--headless", "--norestore", "--convert-to", "pdf", "--outdir", temp, input })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo abrir LibreOffice.");
            if (!process.WaitForExit(120_000))
            {
                try
                {
                    process.Kill(true);
                }
                catch (Exception)
                {
                    // nada
                }
                throw new TimeoutException("LibreOffice está tardando demasiado.");
            }
            string produced = Path.Combine(temp, Path.GetFileNameWithoutExtension(input) + ".pdf");
            if (!File.Exists(produced)) throw new InvalidOperationException("LibreOffice no pudo convertir el documento.");
            File.Copy(produced, output, overwrite: false);
        }
        finally
        {
            try
            {
                Directory.Delete(temp, true);
            }
            catch (Exception)
            {
                // nada
            }
        }
    }
}
