using System.Runtime.InteropServices;
using System.Windows;
using static Pliego.Pdf.PdfiumNative;

namespace Pliego.Pdf;

/// <summary>Texto encontrado bajo el ratón. Bounds va normalizado (0..1) respecto a la página mostrada.</summary>
public sealed record TextObjectInfo(int PageIndex, int ObjectIndex, string Text, float FontSize, Rect Bounds);

public enum FontChoice { Sans, Serif, Mono }

/// <summary>Edición del contenido de las páginas: texto e imágenes.</summary>
public sealed partial class PdfDocument
{
    /// <summary>Número de firmas digitales que contiene el documento.</summary>
    public int SignatureCount
    {
        get
        {
            lock (Sync)
            {
                ThrowIfDisposed();
                try { return FPDF_GetSignatureCount(_doc); }
                catch (EntryPointNotFoundException) { return 0; }
            }
        }
    }

    /// <summary>Convierte un punto normalizado de la página mostrada (0..1, origen arriba a la izquierda) a coordenadas PDF.</summary>
    public Point ToPdfPoint(int pageIndex, double fx, double fy)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                return MapToPage(page, fx, fy);
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>
    /// Punto PDF bajo (fx, fy) y los vectores unitarios "derecha" y "arriba" de la pantalla en coordenadas PDF
    /// (para escribir texto derecho aunque la página esté girada).
    /// </summary>
    public (Point Point, Vector Ux, Vector Uy) GetDisplayAxes(int pageIndex, double fx, double fy)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                var origin = MapToPage(page, fx, fy);
                var right = MapToPage(page, fx + 0.05, fy);
                var up = MapToPage(page, fx, fy - 0.05);
                return (origin, Normalize(right - origin), Normalize(up - origin));
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Rectángulo normalizado de pantalla → [x1 y1 x2 y2] en coordenadas PDF.</summary>
    public double[] ToPdfRect(int pageIndex, Rect normalized)
    {
        var a = ToPdfPoint(pageIndex, normalized.Left, normalized.Top);
        var b = ToPdfPoint(pageIndex, normalized.Right, normalized.Bottom);
        return new[] { Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y) };
    }

    /// <summary>Busca el bloque de texto que hay en un punto de la página.</summary>
    public TextObjectInfo? FindTextObject(int pageIndex, double fx, double fy)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            IntPtr textPage = FPDFText_LoadPage(page);
            try
            {
                var point = MapToPage(page, fx, fy);
                int count = FPDFPage_CountObjects(page);
                int best = -1;
                double bestArea = double.MaxValue;
                const float tolerance = 2f;

                for (int i = 0; i < count; i++)
                {
                    IntPtr obj = FPDFPage_GetObject(page, i);
                    if (FPDFPageObj_GetType(obj) != FPDF_PAGEOBJ_TEXT) continue;
                    if (FPDFPageObj_GetBounds(obj, out float l, out float b, out float r, out float t) == 0) continue;
                    if (point.X < l - tolerance || point.X > r + tolerance || point.Y < b - tolerance || point.Y > t + tolerance)
                        continue;
                    double area = Math.Max(1, (r - l) * (t - b));
                    if (area < bestArea)
                    {
                        bestArea = area;
                        best = i;
                    }
                }

                if (best < 0) return null;

                IntPtr found = FPDFPage_GetObject(page, best);
                string text = ReadText(found, textPage);
                FPDFTextObj_GetFontSize(found, out float size);
                FPDFPageObj_GetBounds(found, out float left, out float bottom, out float right, out float top);
                return new TextObjectInfo(pageIndex, best, text, size, NormalizedBounds(page, left, bottom, right, top));
            }
            finally
            {
                if (textPage != IntPtr.Zero) FPDFText_ClosePage(textPage);
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Sustituye el texto de un bloque. Con texto vacío, el bloque se elimina.</summary>
    public void ReplaceText(int pageIndex, int objectIndex, string newText)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                IntPtr obj = FPDFPage_GetObject(page, objectIndex);
                if (obj == IntPtr.Zero || FPDFPageObj_GetType(obj) != FPDF_PAGEOBJ_TEXT)
                    throw new InvalidOperationException("El texto ya no está en la página.");

                if (!string.IsNullOrEmpty(newText))
                {
                    FPDFPageObj_GetMatrix(obj, out FS_MATRIX m);
                    if (FPDFTextObj_GetFontSize(obj, out float size) == 0 || size <= 0) size = 12;
                    if (FPDFPageObj_GetFillColor(obj, out uint r, out uint g, out uint b, out uint a) == 0)
                    {
                        r = g = b = 0;
                        a = 255;
                    }
                    IntPtr font = FPDFTextObj_GetFont(obj);
                    int flags = font == IntPtr.Zero ? -1 : FPDFFont_GetFlags(font);
                    int weight = font == IntPtr.Zero ? -1 : FPDFFont_GetWeight(font);
                    string name = font == IntPtr.Zero ? string.Empty : ReadFontName(font);

                    IntPtr created = CreateText(PickStandardFont(flags, weight, name), size, newText);
                    FPDFPageObj_SetFillColor(created, r, g, b, a);
                    FPDFPageObj_Transform(created, m.A, m.B, m.C, m.D, m.E, m.F);
                    FPDFPage_InsertObject(page, created);
                }

                FPDFPage_RemoveObject(page, obj);
                FPDFPageObj_Destroy(obj);
                FPDFPage_GenerateContent(page);
                Touch();
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Añade texto nuevo. (fx, fy) es la esquina superior izquierda en la página mostrada.</summary>
    public void AddText(int pageIndex, double fx, double fy, string text, float size, FontChoice family, bool bold,
        byte red = 0, byte green = 0, byte blue = 0)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                // Vectores "derecha" y "arriba" de la pantalla expresados en coordenadas PDF
                // (así el texto sale derecho aunque la página esté girada).
                var origin = MapToPage(page, fx, fy);
                var right = MapToPage(page, Math.Min(1, fx + 0.05), fy);
                var up = MapToPage(page, fx, Math.Max(0, fy - 0.05));
                var ux = Normalize(right - origin);
                var uy = Normalize(up - origin);

                // Mismo camino que el resto del texto nuevo: fuentes estándar si bastan y, si no, las de Windows con
                // respaldo para símbolos, chino, etc. (nada sale como cuadros vacíos)
                var layout = new TextLayout(text.Replace("\r\n", "\n"), origin - uy * (size * 0.85), 100_000, size, size * 1.25, family,
                    bold, false, System.Windows.Media.Color.FromRgb(red, green, blue), TextAlign.Left, ux, uy);
                WriteLayout(page, layout);

                FPDFPage_GenerateContent(page);
                Touch();
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Coloca una imagen sobre la página. (fx, fy, fw, fh) es el rectángulo normalizado de pantalla.</summary>
    public void PlaceImage(int pageIndex, PreparedImage image, double fx, double fy, double fw, double fh)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                IntPtr imageObject = FPDFPageObj_NewImageObj(_doc);
                if (imageObject == IntPtr.Zero) throw new InvalidOperationException("No se pudo crear la imagen.");

                bool loaded = image.Jpeg is { } jpeg && LoadJpeg(imageObject, jpeg);
                if (!loaded)
                {
                    var pixels = image.Pixels ?? ImageImport.DecodeToPixels(image.Jpeg!);
                    loaded = LoadPixels(imageObject, pixels);
                }
                if (!loaded)
                {
                    FPDFPageObj_Destroy(imageObject);
                    throw new InvalidOperationException("No se pudo incrustar la imagen.");
                }

                var p0 = MapToPage(page, fx, fy + fh);        // abajo izquierda
                var p1 = MapToPage(page, fx + fw, fy + fh);   // abajo derecha
                var p2 = MapToPage(page, fx, fy);             // arriba izquierda
                FPDFImageObj_SetMatrix(imageObject, p1.X - p0.X, p1.Y - p0.Y, p2.X - p0.X, p2.Y - p0.Y, p0.X, p0.Y);
                FPDFPage_InsertObject(page, imageObject);
                FPDFPage_GenerateContent(page);
                Touch();
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    // ---------------------------------------------------------------------

    private const int MapSize = 10000;

    private IntPtr LoadPageOrThrow(int pageIndex)
    {
        IntPtr page = FPDF_LoadPage(_doc, pageIndex);
        if (page == IntPtr.Zero) throw new InvalidOperationException($"No se pudo cargar la página {pageIndex + 1}.");
        return page;
    }

    private static Point MapToPage(IntPtr page, double fx, double fy)
    {
        FPDF_DeviceToPage(page, 0, 0, MapSize, MapSize, 0,
            (int)Math.Round(fx * MapSize), (int)Math.Round(fy * MapSize), out double x, out double y);
        return new Point(x, y);
    }

    private static Rect NormalizedBounds(IntPtr page, double left, double bottom, double right, double top)
    {
        FPDF_PageToDevice(page, 0, 0, MapSize, MapSize, 0, left, top, out int x1, out int y1);
        FPDF_PageToDevice(page, 0, 0, MapSize, MapSize, 0, right, bottom, out int x2, out int y2);
        return new Rect(Math.Min(x1, x2) / (double)MapSize, Math.Min(y1, y2) / (double)MapSize,
            Math.Abs(x2 - x1) / (double)MapSize, Math.Abs(y2 - y1) / (double)MapSize);
    }

    private static Vector Normalize(Vector v) => v.Length < 1e-9 ? new Vector(1, 0) : v / v.Length;

    private IntPtr CreateText(string standardFont, float size, string text)
    {
        // Letras que las fuentes estándar no tienen (Ж, →…): la equivalente de Windows, incrustada en parte
        if (text.Any(c => !FontResolver.IsWinAnsi(c)))
        {
            var choice = standardFont.StartsWith("Times", StringComparison.Ordinal) ? FontChoice.Serif
                : standardFont.StartsWith("Courier", StringComparison.Ordinal) ? FontChoice.Mono : FontChoice.Sans;
            bool bold = standardFont.Contains("Bold", StringComparison.Ordinal);
            bool italic = standardFont.Contains("Italic", StringComparison.Ordinal) || standardFont.Contains("Oblique", StringComparison.Ordinal);
            IntPtr system = GetSystemFont(FontResolver.WindowsFamilyFor(choice), bold, italic, text);
            if (system != IntPtr.Zero)
            {
                IntPtr created = FPDFPageObj_CreateTextObj(_doc, system, size);
                if (created != IntPtr.Zero && FPDFText_SetText(created, text) != 0) return created;
                if (created != IntPtr.Zero) FPDFPageObj_Destroy(created);
            }
        }
        IntPtr font = FPDFText_LoadStandardFont(_doc, standardFont);
        if (font == IntPtr.Zero) throw new InvalidOperationException("No se pudo cargar la fuente " + standardFont);
        try
        {
            IntPtr textObject = FPDFPageObj_CreateTextObj(_doc, font, size);
            if (textObject == IntPtr.Zero) throw new InvalidOperationException("No se pudo crear el texto.");
            if (FPDFText_SetText(textObject, text) == 0)
            {
                FPDFPageObj_Destroy(textObject);
                throw new InvalidOperationException("No se pudo escribir el texto.");
            }
            return textObject;
        }
        finally
        {
            FPDFFont_Close(font);
        }
    }

    private static string ReadText(IntPtr textObject, IntPtr textPage)
    {
        uint bytes = FPDFTextObj_GetText(textObject, textPage, IntPtr.Zero, 0);
        if (bytes <= 2) return string.Empty;
        IntPtr buffer = Marshal.AllocHGlobal((int)bytes);
        try
        {
            FPDFTextObj_GetText(textObject, textPage, buffer, bytes);
            return (Marshal.PtrToStringUni(buffer, (int)(bytes / 2) - 1) ?? string.Empty).Replace("\0", "");
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string ReadFontName(IntPtr font)
    {
        foreach (var getter in new Func<IntPtr, IntPtr, uint, uint>[] { FPDFFont_GetBaseFontName, FPDFFont_GetFontName })
        {
            try
            {
                uint length = getter(font, IntPtr.Zero, 0);
                if (length == 0) continue;
                IntPtr buffer = Marshal.AllocHGlobal((int)length);
                try
                {
                    getter(font, buffer, length);
                    return Marshal.PtrToStringAnsi(buffer) ?? string.Empty;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch (EntryPointNotFoundException)
            {
                // Esta versión de PDFium no tiene la función: probamos la otra
            }
        }
        return string.Empty;
    }

    /// <summary>Elige una de las 14 fuentes estándar de PDF parecida a la original (por indicadores y por nombre).</summary>
    private static string PickStandardFont(int flags, int weight, string fontName)
    {
        // Los subconjuntos incrustados llevan prefijo "ABCDEF+": se ignora
        string name = fontName.Contains('+') ? fontName[(fontName.IndexOf('+') + 1)..] : fontName;
        string lower = name.ToLowerInvariant();

        bool known = flags >= 0;
        bool fixedPitch = (known && (flags & 1) != 0) ||
                          lower.Contains("courier") || lower.Contains("mono") || lower.Contains("consolas");
        bool serif = (known && (flags & 2) != 0) ||
                     lower.Contains("times") || lower.Contains("serif") && !lower.Contains("sans") ||
                     lower.Contains("georgia") || lower.Contains("garamond") || lower.Contains("cambria") ||
                     lower.Contains("book");
        bool italic = (known && (flags & 64) != 0) || lower.Contains("italic") || lower.Contains("oblique");
        bool bold = weight >= 600 || (known && (flags & (1 << 18)) != 0) ||
                    lower.Contains("bold") || lower.Contains("black") || lower.Contains("heavy") ||
                    lower.Contains("semibold") || lower.Contains("demi");

        if (fixedPitch)
            return bold ? (italic ? "Courier-BoldOblique" : "Courier-Bold") : (italic ? "Courier-Oblique" : "Courier");
        if (serif)
            return bold ? (italic ? "Times-BoldItalic" : "Times-Bold") : (italic ? "Times-Italic" : "Times-Roman");
        return bold ? (italic ? "Helvetica-BoldOblique" : "Helvetica-Bold") : (italic ? "Helvetica-Oblique" : "Helvetica");
    }
}
