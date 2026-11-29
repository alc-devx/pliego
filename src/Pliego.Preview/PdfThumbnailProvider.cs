using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Pliego.Preview;

/// <summary>Miniatura de la primera página para los iconos del Explorador (vistas de iconos medianos y grandes).</summary>
[ComVisible(true)]
[Guid(Clsid)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class PdfThumbnailProvider : IThumbnailProvider, IInitializeWithStream
{
    public const string Clsid = "2871c3f5-4e93-4f9e-b1a7-b829dbbb1f53";
    private const uint WTSAT_RGB = 1;
    private byte[]? _data;

    public void Initialize(IStream stream, uint grfMode)
    {
        try
        {
            _data = ComStreams.ReadAll(stream);
        }
        finally
        {
            Marshal.ReleaseComObject(stream);
        }
    }

    public void GetThumbnail(uint cx, out IntPtr phbmp, out uint pdwAlpha)
    {
        phbmp = IntPtr.Zero;
        pdwAlpha = WTSAT_RGB;
        if (_data is null || cx == 0) throw new COMException("Sin datos", unchecked((int)0x80004005));
        using var document = new Pdfium.Document(_data);
        if (document.PageCount == 0) throw new COMException("Sin páginas", unchecked((int)0x80004005));
        var size = document.Sizes[0];
        double scale = cx / Math.Max(size.Width, size.Height);
        int w = Math.Max(1, (int)Math.Round(size.Width * scale));
        int h = Math.Max(1, (int)Math.Round(size.Height * scale));
        var image = document.Render(0, w, h) ?? throw new COMException("No se pudo dibujar", unchecked((int)0x80004005));

        // Mapa de bits de Windows (DIB) con los píxeles de la página
        var header = new Native.BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
            biWidth = image.Width,
            biHeight = -image.Height,
            biPlanes = 1,
            biBitCount = 32
        };
        IntPtr bitmap = Native.CreateDIBSection(IntPtr.Zero, ref header, Native.DIB_RGB_COLORS, out IntPtr bits, IntPtr.Zero, 0);
        if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) throw new COMException("Sin memoria", unchecked((int)0x8007000E));
        Marshal.Copy(image.Pixels, 0, bits, image.Pixels.Length);
        phbmp = bitmap;
    }
}
