using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pliego.Pdf;

/// <summary>Píxeles de 4 bytes: BGRx (sin transparencia) o BGRA (con transparencia, alfa no premultiplicado).</summary>
public sealed record PixelData(byte[] Data, int Width, int Height, int Stride, bool HasAlpha = false);

/// <summary>Imagen lista para incrustar en una página PDF (medidas en puntos).</summary>
public sealed class PreparedImage
{
    public double PageWidth { get; init; }
    public double PageHeight { get; init; }
    public double DrawWidth { get; init; }
    public double DrawHeight { get; init; }
    public double OffsetX { get; init; }
    public double OffsetY { get; init; }

    /// <summary>Si la imagen es JPEG se incrusta comprimida tal cual (archivos mucho más pequeños).</summary>
    public byte[]? Jpeg { get; init; }

    /// <summary>Para el resto de formatos, píxeles sin pérdida (PDFium los comprime con Flate).</summary>
    public PixelData? Pixels { get; init; }

    /// <summary>Tamaño en píxeles de la imagen final (tras girar y reducir).</summary>
    public int PixelWidth { get; init; }
    public int PixelHeight { get; init; }
}

/// <summary>
/// Convierte archivos de imagen en páginas A4: respeta la orientación EXIF de las fotos,
/// elige vertical u horizontal según la imagen y la reduce a 200 ppp como máximo.
/// </summary>
public static class ImageImport
{
    private const double A4Short = 595.28;
    private const double A4Long = 841.89;
    private const double Margin = 18;
    private const double MaxDpi = 200;

    public static readonly string[] Extensions =
        { ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic" };

    public const string DialogFilter =
        "Imágenes|*.jpg;*.jpeg;*.jfif;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic|Todos los archivos (*.*)|*.*";

    public static bool IsImageFile(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Páginas que trae una imagen: un TIFF de escáner puede tener varias; el resto, una.</summary>
    public static int PageCount(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            return decoder is TiffBitmapDecoder ? Math.Max(1, decoder.Frames.Count) : 1;
        }
        catch (Exception)
        {
            return 1;
        }
    }

    public static PreparedImage Prepare(string path, int page = 0)
    {
        byte[] fileBytes = File.ReadAllBytes(path);
        using var stream = new MemoryStream(fileBytes);

        var decoder = BitmapDecoder.Create(stream,
            BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.OnLoad);
        BitmapFrame frame = decoder.Frames[Math.Clamp(page, 0, decoder.Frames.Count - 1)];
        bool isJpeg = decoder is JpegBitmapDecoder;

        BitmapSource source = frame;
        int orientation = ReadOrientation(frame);
        bool transformed = false;
        double angle = orientation switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
        if (angle != 0)
        {
            source = new TransformedBitmap(source, new RotateTransform(angle));
            transformed = true;
        }

        double widthPx = source.PixelWidth;
        double heightPx = source.PixelHeight;
        bool landscape = widthPx > heightPx;
        double pageWidth = landscape ? A4Long : A4Short;
        double pageHeight = landscape ? A4Short : A4Long;

        double scale = Math.Min((pageWidth - 2 * Margin) / widthPx, (pageHeight - 2 * Margin) / heightPx);
        double drawWidth = widthPx * scale;
        double drawHeight = heightPx * scale;

        int maxPixelWidth = (int)Math.Ceiling(drawWidth / 72.0 * MaxDpi);
        if (source.PixelWidth > maxPixelWidth * 1.05)
        {
            double factor = (double)maxPixelWidth / source.PixelWidth;
            source = new TransformedBitmap(source, new ScaleTransform(factor, factor));
            transformed = true;
        }

        byte[]? jpeg = null;
        PixelData? pixels = null;
        if (isJpeg)
        {
            jpeg = transformed ? EncodeJpeg(source) : fileBytes;
        }
        else
        {
            pixels = ToPixels(source);
        }

        return new PreparedImage
        {
            PixelWidth = source.PixelWidth,
            PixelHeight = source.PixelHeight,
            PageWidth = pageWidth,
            PageHeight = pageHeight,
            DrawWidth = drawWidth,
            DrawHeight = drawHeight,
            OffsetX = (pageWidth - drawWidth) / 2,
            OffsetY = (pageHeight - drawHeight) / 2,
            Jpeg = jpeg,
            Pixels = pixels
        };
    }

    /// <summary>
    /// Carga una imagen para colocarla sobre una página existente (logo, sello, firma manuscrita).
    /// Conserva la transparencia de los PNG. Limita el tamaño a <paramref name="maxSide"/> píxeles.
    /// </summary>
    public static PreparedImage LoadForPlacement(string path, int maxSide = 1600)
    {
        byte[] fileBytes = File.ReadAllBytes(path);
        using var stream = new MemoryStream(fileBytes);
        var decoder = BitmapDecoder.Create(stream,
            BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.OnLoad);
        BitmapFrame frame = decoder.Frames[0];
        bool isJpeg = decoder is JpegBitmapDecoder;

        BitmapSource source = frame;
        bool transformed = false;
        double angle = ReadOrientation(frame) switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
        if (angle != 0)
        {
            source = new TransformedBitmap(source, new RotateTransform(angle));
            transformed = true;
        }
        int longest = Math.Max(source.PixelWidth, source.PixelHeight);
        if (longest > maxSide)
        {
            double factor = (double)maxSide / longest;
            source = new TransformedBitmap(source, new ScaleTransform(factor, factor));
            transformed = true;
        }

        return new PreparedImage
        {
            PixelWidth = source.PixelWidth,
            PixelHeight = source.PixelHeight,
            Jpeg = isJpeg ? (transformed ? EncodeJpeg(source) : fileBytes) : null,
            Pixels = isJpeg ? null : ToPixelsKeepAlpha(source)
        };
    }

    /// <summary>BGRA con alfa sin premultiplicar si la imagen tiene transparencia; si no, BGRx.</summary>
    public static PixelData ToPixelsKeepAlpha(BitmapSource source)
    {
        if (!HasAlpha(source)) return ToPixels(source);
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int stride = converted.PixelWidth * 4;
        var data = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(data, stride, 0);
        return new PixelData(data, converted.PixelWidth, converted.PixelHeight, stride, HasAlpha: true);
    }

    private static bool HasAlpha(BitmapSource source) =>
        source.Format == PixelFormats.Bgra32 || source.Format == PixelFormats.Pbgra32 ||
        source.Format == PixelFormats.Rgba64 || source.Format == PixelFormats.Prgba64 ||
        source.Format == PixelFormats.Rgba128Float || source.Format == PixelFormats.Prgba128Float ||
        (source.Format == PixelFormats.Indexed8 && source.Palette?.Colors.Any(c => c.A < 255) == true);

    /// <summary>Plan B si PDFium no acepta un JPEG: se decodifica a píxeles.</summary>
    public static PixelData DecodeToPixels(byte[] imageBytes)
    {
        using var stream = new MemoryStream(imageBytes);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        return ToPixels(decoder.Frames[0]);
    }

    /// <summary>Convierte a BGRx. Las zonas transparentes se componen sobre fondo blanco.</summary>
    public static PixelData ToPixels(BitmapSource source)
    {
        bool hasAlpha = HasAlpha(source);

        int width = source.PixelWidth;
        int height = source.PixelHeight;
        int stride = width * 4;
        var data = new byte[stride * height];

        if (hasAlpha)
        {
            var premultiplied = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
            premultiplied.CopyPixels(data, stride, 0);
            for (int i = 0; i < data.Length; i += 4)
            {
                int inverse = 255 - data[i + 3];
                data[i] = (byte)Math.Min(255, data[i] + inverse);
                data[i + 1] = (byte)Math.Min(255, data[i + 1] + inverse);
                data[i + 2] = (byte)Math.Min(255, data[i + 2] + inverse);
                data[i + 3] = 255;
            }
        }
        else
        {
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
            converted.CopyPixels(data, stride, 0);
        }

        return new PixelData(data, width, height, stride);
    }

    private static byte[] EncodeJpeg(BitmapSource source)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    private static int ReadOrientation(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata metadata &&
                metadata.ContainsQuery("System.Photo.Orientation") &&
                metadata.GetQuery("System.Photo.Orientation") is ushort value)
            {
                return value;
            }
        }
        catch
        {
            // Metadatos ilegibles: se usa la orientación tal cual
        }
        return 1;
    }
}
