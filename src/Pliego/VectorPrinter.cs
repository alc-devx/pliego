using System.Runtime.InteropServices;
using System.Windows;
using Pliego.Pdf;

namespace Pliego;

/// <summary>
/// Impresión en vectores con la impresión clásica de Windows (GDI): PDFium dibuja cada página directamente en la
/// impresora, como hacen Acrobat y Chrome. El texto y las líneas salen nítidos a la resolución de la impresora y el
/// trabajo pesa mucho menos que mandando cada página como una imagen de 300 ppp.
/// </summary>
public static class VectorPrinter
{
    /// <param name="devMode">Configuración de la impresora (copias, color…) o null para la de siempre.</param>
    /// <param name="outputFile">Para impresoras de archivo («Microsoft Print to PDF»): dónde dejar el resultado sin preguntar.</param>
    /// <returns>false si la impresora no admite este modo (no se ha mandado nada): hay que imprimir como imagen.</returns>
    public static bool Print(PdfDocument doc, string printerName, byte[]? devMode, IReadOnlyList<int> pages, bool fit,
        string jobName, string? outputFile = null)
    {
        IntPtr mode = IntPtr.Zero;
        IntPtr dc = IntPtr.Zero;
        try
        {
            if (devMode is { Length: > 0 })
            {
                mode = Marshal.AllocHGlobal(devMode.Length);
                Marshal.Copy(devMode, 0, mode, devMode.Length);
            }
            dc = CreateDC("WINSPOOL", printerName, null, mode);
            if (dc == IntPtr.Zero) return Fail($"CreateDC «{printerName}»");

            double dpiX = GetDeviceCaps(dc, LOGPIXELSX), dpiY = GetDeviceCaps(dc, LOGPIXELSY);
            double areaW = GetDeviceCaps(dc, HORZRES), areaH = GetDeviceCaps(dc, VERTRES);
            if (dpiX <= 0 || dpiY <= 0 || areaW <= 0 || areaH <= 0) return Fail("la impresora no informa del tamaño del papel");

            var info = new DOCINFO { cbSize = Marshal.SizeOf<DOCINFO>(), lpszDocName = jobName, lpszOutput = outputFile };
            if (StartDoc(dc, ref info) <= 0) return Fail("StartDoc");
            try
            {
                foreach (int index in pages)
                {
                    var size = doc.GetPageSize(index); // en puntos, ya girada según la página
                    bool rotate = (size.Width > size.Height) != (areaW > areaH);
                    double contentW = (rotate ? size.Height : size.Width) / 72.0 * dpiX;
                    double contentH = (rotate ? size.Width : size.Height) / 72.0 * dpiY;
                    double scale = fit ? Math.Min(areaW / contentW, areaH / contentH) : 1;
                    if (!fit && (contentW > areaW || contentH > areaH)) scale = Math.Min(areaW / contentW, areaH / contentH);
                    int w = (int)Math.Round(contentW * scale), h = (int)Math.Round(contentH * scale);
                    int x = (int)Math.Round((areaW - w) / 2), y = (int)Math.Round((areaH - h) / 2);
                    if (StartPage(dc) <= 0) throw new InvalidOperationException("La impresora no aceptó una página.");
                    doc.RenderToDevice(index, dc, x, y, w, h, rotate ? 1 : 0);
                    if (EndPage(dc) <= 0) throw new InvalidOperationException("La impresora no aceptó una página.");
                }
                if (EndDoc(dc) <= 0) throw new InvalidOperationException("La impresora no terminó el trabajo.");
                return true;
            }
            catch
            {
                AbortDoc(dc);
                throw;
            }
        }
        finally
        {
            if (dc != IntPtr.Zero) DeleteDC(dc);
            if (mode != IntPtr.Zero) Marshal.FreeHGlobal(mode);
        }
    }

    private static bool Fail(string what)
    {
        Logger.Info($"Impresión en vectores no disponible ({what}, error {Marshal.GetLastWin32Error()}): se imprime como imagen");
        return false;
    }

    /// <summary>Configuración de la impresora (copias, color, intercalar…) en el formato de la impresión clásica.</summary>
    public static byte[]? DevModeFor(System.Printing.PrintQueue queue, System.Printing.PrintTicket ticket)
    {
        try
        {
            using var converter = new System.Printing.Interop.PrintTicketConverter(queue.FullName, queue.ClientPrintSchemaVersion);
            return converter.ConvertPrintTicketToDevMode(ticket, System.Printing.Interop.BaseDevModeType.UserDefault);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "No se pudo convertir la configuración de la impresora");
            return null;
        }
    }

    private const int HORZRES = 8, VERTRES = 10, LOGPIXELSX = 88, LOGPIXELSY = 90;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DOCINFO
    {
        public int cbSize;
        public string lpszDocName;
        public string? lpszOutput;
        public string? lpszDatatype;
        public int fwType;
    }

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateDC(string driver, string device, string? output, IntPtr devMode);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int StartDoc(IntPtr dc, ref DOCINFO info);
    [DllImport("gdi32.dll")] private static extern int StartPage(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int EndPage(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int EndDoc(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int AbortDoc(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr dc, int index);
}
