using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Pliego.Preview;

/// <summary>Lo mínimo de PDFium para dibujar páginas (vista previa y miniaturas).</summary>
internal static class Pdfium
{
    private const string Dll = "pdfium";
    public static readonly object Sync = new();
    private static bool _initialized;

    static Pdfium()
    {
        // En prevhost.exe el directorio de trabajo es otro: pdfium.dll se carga de nuestra carpeta.
        NativeLibrary.SetDllImportResolver(typeof(Pdfium).Assembly, (name, _, _) =>
        {
            if (name != Dll) return IntPtr.Zero;
            string folder = Path.GetDirectoryName(typeof(Pdfium).Assembly.Location) ?? AppContext.BaseDirectory;
            return NativeLibrary.Load(Path.Combine(folder, "pdfium.dll"));
        });
    }

    [DllImport(Dll)] private static extern void FPDF_InitLibrary();
    [DllImport(Dll)] private static extern IntPtr FPDF_LoadMemDocument64(IntPtr data, nuint size, [MarshalAs(UnmanagedType.LPStr)] string? password);
    [DllImport(Dll)] private static extern void FPDF_CloseDocument(IntPtr document);
    [DllImport(Dll)] private static extern uint FPDF_GetLastError();
    [DllImport(Dll)] private static extern int FPDF_GetPageCount(IntPtr document);
    [DllImport(Dll)] private static extern int FPDF_GetPageSizeByIndex(IntPtr document, int index, out double width, out double height);
    [DllImport(Dll)] private static extern IntPtr FPDF_LoadPage(IntPtr document, int index);
    [DllImport(Dll)] private static extern void FPDF_ClosePage(IntPtr page);
    [DllImport(Dll)] private static extern IntPtr FPDFBitmap_Create(int width, int height, int alpha);
    [DllImport(Dll)] private static extern void FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);
    [DllImport(Dll)] private static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);
    [DllImport(Dll)] private static extern int FPDFBitmap_GetStride(IntPtr bitmap);
    [DllImport(Dll)] private static extern void FPDFBitmap_Destroy(IntPtr bitmap);
    [DllImport(Dll)] private static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int x, int y, int w, int h, int rotate, int flags);

    private const int FPDF_ANNOT = 0x01, FPDF_LCD_TEXT = 0x02;
    public const uint ErrorPassword = 4;

    public static void Init()
    {
        lock (Sync)
        {
            if (_initialized) return;
            FPDF_InitLibrary();
            _initialized = true;
        }
    }

    /// <summary>Documento abierto desde memoria (la copia sigue viva mientras el documento esté abierto).</summary>
    public sealed class Document : IDisposable
    {
        private IntPtr _doc, _buffer;

        public Document(byte[] data)
        {
            Init();
            lock (Sync)
            {
                _buffer = Marshal.AllocHGlobal(data.Length);
                Marshal.Copy(data, 0, _buffer, data.Length);
                _doc = FPDF_LoadMemDocument64(_buffer, (nuint)data.Length, null);
                if (_doc == IntPtr.Zero)
                {
                    uint error = FPDF_GetLastError();
                    Marshal.FreeHGlobal(_buffer);
                    _buffer = IntPtr.Zero;
                    throw new InvalidDataException(error == ErrorPassword
                        ? "Este PDF está protegido con contraseña."
                        : "No se puede leer este PDF.");
                }
                PageCount = FPDF_GetPageCount(_doc);
                Sizes = new SizeF[PageCount];
                for (int i = 0; i < PageCount; i++)
                {
                    FPDF_GetPageSizeByIndex(_doc, i, out double w, out double h);
                    Sizes[i] = new SizeF((float)w, (float)h);
                }
            }
        }

        public int PageCount { get; }

        /// <summary>Tamaño de cada página en puntos (1/72 de pulgada), ya girada.</summary>
        public SizeF[] Sizes { get; }

        public Bitmap? Render(int index, int width, int height)
        {
            if (width <= 0 || height <= 0 || width * (long)height > 60_000_000) return null;
            lock (Sync)
            {
                if (_doc == IntPtr.Zero) return null;
                IntPtr page = FPDF_LoadPage(_doc, index);
                if (page == IntPtr.Zero) return null;
                IntPtr bitmap = FPDFBitmap_Create(width, height, 0);
                try
                {
                    if (bitmap == IntPtr.Zero) return null;
                    FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                    FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, FPDF_ANNOT | FPDF_LCD_TEXT);
                    int stride = FPDFBitmap_GetStride(bitmap);
                    var result = new Bitmap(width, height, PixelFormat.Format32bppRgb);
                    var data = result.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                    try
                    {
                        IntPtr src = FPDFBitmap_GetBuffer(bitmap);
                        var row = new byte[width * 4];
                        for (int y = 0; y < height; y++)
                        {
                            Marshal.Copy(src + y * stride, row, 0, row.Length);
                            Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, row.Length);
                        }
                    }
                    finally
                    {
                        result.UnlockBits(data);
                    }
                    return result;
                }
                finally
                {
                    if (bitmap != IntPtr.Zero) FPDFBitmap_Destroy(bitmap);
                    FPDF_ClosePage(page);
                }
            }
        }

        public void Dispose()
        {
            lock (Sync)
            {
                if (_doc != IntPtr.Zero) FPDF_CloseDocument(_doc);
                _doc = IntPtr.Zero;
                if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
            }
        }
    }
}
