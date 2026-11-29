using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static Pliego.Pdf.PdfiumNative;

namespace Pliego.Pdf;

/// <summary>Imagen de una página. Bounds va normalizado (0..1) respecto a la página mostrada.</summary>
public sealed record PageImageInfo(int Index, Rect Bounds);

/// <summary>Mover, escalar, borrar y exportar objetos de página (imágenes y bloques de texto).</summary>
public sealed partial class PdfDocument
{
    public List<PageImageInfo> GetImageObjects(int pageIndex)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                var result = new List<PageImageInfo>();
                int count = FPDFPage_CountObjects(page);
                for (int i = 0; i < count; i++)
                {
                    IntPtr obj = FPDFPage_GetObject(page, i);
                    if (FPDFPageObj_GetType(obj) != FPDF_PAGEOBJ_IMAGE) continue;
                    if (FPDFPageObj_GetBounds(obj, out float l, out float b, out float r, out float t) == 0) continue;
                    var bounds = NormalizedBounds(page, l, b, r, t);
                    if (bounds.Width < 0.002 || bounds.Height < 0.002) continue;
                    result.Add(new PageImageInfo(i, bounds));
                }
                return result;
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Desplaza objetos: de un punto normalizado de pantalla a otro.</summary>
    public void MoveObjects(int pageIndex, IReadOnlyList<int> indices, Point from, Point to)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                var a = MapToPage(page, from.X, from.Y);
                var b = MapToPage(page, to.X, to.Y);
                TransformAll(page, indices, 1, 0, 0, 1, b.X - a.X, b.Y - a.Y);
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Escala objetos manteniendo fijo un punto (normalizado de pantalla), p. ej. la esquina superior izquierda.</summary>
    public void ScaleObjects(int pageIndex, IReadOnlyList<int> indices, Point anchor, double factor)
    {
        if (factor <= 0.01 || double.IsNaN(factor)) return;
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                var p = MapToPage(page, anchor.X, anchor.Y);
                TransformAll(page, indices, factor, 0, 0, factor, p.X - factor * p.X, p.Y - factor * p.Y);
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>
    /// Lleva los objetos del rectángulo <paramref name="from"/> al rectángulo <paramref name="to"/> (normalizados
    /// de pantalla): mover, escalar, estirar y voltear en una sola operación. Funciona también en páginas giradas.
    /// </summary>
    public void MapObjects(int pageIndex, IReadOnlyList<int> indices, Rect from, Rect to, bool flipHorizontal = false, bool flipVertical = false)
    {
        if (from.Width <= 0 || from.Height <= 0 || to.Width <= 0 || to.Height <= 0) return;
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                // Tres esquinas de origen y destino (en pantalla) → en coordenadas PDF
                var p0 = MapToPage(page, from.Left, from.Top);
                var p1 = MapToPage(page, from.Right, from.Top);
                var p2 = MapToPage(page, from.Left, from.Bottom);
                double l = flipHorizontal ? to.Right : to.Left, r = flipHorizontal ? to.Left : to.Right;
                double t = flipVertical ? to.Bottom : to.Top, b = flipVertical ? to.Top : to.Bottom;
                var q0 = MapToPage(page, l, t);
                var q1 = MapToPage(page, r, t);
                var q2 = MapToPage(page, l, b);

                // Matriz lineal L con L·u = U y L·v = V; después la traslación
                Vector u = p1 - p0, v = p2 - p0, U = q1 - q0, V = q2 - q0;
                double det = u.X * v.Y - v.X * u.Y;
                if (Math.Abs(det) < 1e-9) return;
                // inversa de [u v]
                double i00 = v.Y / det, i01 = -v.X / det, i10 = -u.Y / det, i11 = u.X / det;
                double a = U.X * i00 + V.X * i10, c = U.X * i01 + V.X * i11;
                double bb = U.Y * i00 + V.Y * i10, d = U.Y * i01 + V.Y * i11;
                double e = q0.X - (a * p0.X + c * p0.Y);
                double f = q0.Y - (bb * p0.X + d * p0.Y);
                TransformAll(page, indices, a, bb, c, d, e, f);
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Gira los objetos 90° (positivo = sentido horario en pantalla) alrededor de un punto normalizado.</summary>
    public void RotateObjects(int pageIndex, IReadOnlyList<int> indices, Point center, bool clockwise)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                var c = MapToPage(page, center.X, center.Y);
                // En PDF (eje Y hacia arriba), horario: (x, y) → (y, -x)
                if (clockwise)
                    TransformAll(page, indices, 0, -1, 1, 0, c.X - c.Y, c.X + c.Y);
                else
                    TransformAll(page, indices, 0, 1, -1, 0, c.X + c.Y, c.Y - c.X);
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Traer al frente (dibujar encima de todo) o enviar al fondo (debajo de todo).</summary>
    public void ReorderObjects(int pageIndex, IReadOnlyList<int> indices, bool toFront)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                var selected = new HashSet<int>(indices);
                int count = FPDFPage_CountObjects(page);
                var all = new List<IntPtr>(count);
                for (int i = 0; i < count; i++) all.Add(FPDFPage_GetObject(page, i));
                // Se quitan los que tienen que ir detrás de los demás y se vuelven a añadir al final (encima)
                var moving = toFront
                    ? all.Where((_, i) => selected.Contains(i)).ToList()
                    : all.Where((_, i) => !selected.Contains(i)).ToList();
                foreach (var obj in moving) FPDFPage_RemoveObject(page, obj);
                foreach (var obj in moving) FPDFPage_InsertObject(page, obj);
                FPDFPage_GenerateContent(page);
                Touch();
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Giro de la página en grados (0, 90, 180, 270), para mostrar recortes como se ven.</summary>
    public int GetPageRotation(int pageIndex)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                return FPDFPage_GetRotation(page) * 90;
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    public void DeleteObjects(int pageIndex, IReadOnlyList<int> indices)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                foreach (int index in indices.Distinct().OrderByDescending(i => i))
                {
                    IntPtr obj = FPDFPage_GetObject(page, index);
                    if (obj == IntPtr.Zero) continue;
                    FPDFPage_RemoveObject(page, obj);
                    FPDFPageObj_Destroy(obj);
                }
                FPDFPage_GenerateContent(page);
                Touch();
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>La imagen tal como se ve (con su máscara aplicada), para guardarla o copiarla.</summary>
    public BitmapSource? GetImageBitmap(int pageIndex, int index)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                IntPtr obj = FPDFPage_GetObject(page, index);
                if (obj == IntPtr.Zero || FPDFPageObj_GetType(obj) != FPDF_PAGEOBJ_IMAGE) return null;
                // Resolución original de la imagen
                int nativeWidth = 0;
                IntPtr raw = FPDFImageObj_GetBitmap(obj);
                if (raw != IntPtr.Zero)
                {
                    nativeWidth = FPDFBitmap_GetWidth(raw);
                    FPDFBitmap_Destroy(raw);
                }

                // GetRenderedBitmap dibuja a 72 ppp según el tamaño en la página (con transparencia):
                // se amplía el objeto temporalmente para obtenerla a su resolución original.
                FPDFPageObj_GetBounds(obj, out float l, out float b, out float r, out float t);
                double shown = Math.Max(1, r - l);
                double factor = nativeWidth > 0 ? Math.Clamp(nativeWidth / shown, 1, 10) : 1;
                if (factor > 1.01) FPDFPageObj_Transform(obj, factor, 0, 0, factor, 0, 0);
                IntPtr bitmap;
                try
                {
                    bitmap = FPDFImageObj_GetRenderedBitmap(_doc, page, obj);
                }
                finally
                {
                    if (factor > 1.01) FPDFPageObj_Transform(obj, 1 / factor, 0, 0, 1 / factor, 0, 0);
                }
                if (bitmap == IntPtr.Zero) return null;
                try
                {
                    return ToBitmapSource(bitmap);
                }
                finally
                {
                    FPDFBitmap_Destroy(bitmap);
                }
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    private static BitmapSource? ToBitmapSource(IntPtr bitmap)
    {
        int width = FPDFBitmap_GetWidth(bitmap);
        int height = FPDFBitmap_GetHeight(bitmap);
        int stride = FPDFBitmap_GetStride(bitmap);
        if (width <= 0 || height <= 0) return null;
        var format = FPDFBitmap_GetFormat(bitmap) switch
        {
            1 => PixelFormats.Gray8,
            2 => PixelFormats.Bgr24,
            3 => PixelFormats.Bgr32,
            _ => PixelFormats.Bgra32
        };
        var source = BitmapSource.Create(width, height, 96, 96, format, null,
            FPDFBitmap_GetBuffer(bitmap), stride * height, stride);
        source.Freeze();
        return source;
    }

    private void TransformAll(IntPtr page, IReadOnlyList<int> indices, double a, double b, double c, double d, double e, double f)
    {
        foreach (int index in indices.Distinct())
        {
            IntPtr obj = FPDFPage_GetObject(page, index);
            if (obj != IntPtr.Zero) FPDFPageObj_Transform(obj, a, b, c, d, e, f);
        }
        FPDFPage_GenerateContent(page);
        Touch();
    }

    /// <summary>Renderiza una página a la resolución indicada (para imprimir o exportar).</summary>
    public BitmapSource? RenderPageAtDpi(int index, double dpi)
    {
        var size = GetPageSize(index);
        int width = Math.Max(1, (int)Math.Round(size.Width / 72.0 * dpi));
        int height = Math.Max(1, (int)Math.Round(size.Height / 72.0 * dpi));
        const double maxPixels = 60_000_000;
        if ((double)width * height > maxPixels)
        {
            double f = Math.Sqrt(maxPixels / ((double)width * height));
            width = (int)(width * f);
            height = (int)(height * f);
        }
        var bitmap = RenderPage(index, width, height);
        if (bitmap is null) return null;
        var withDpi = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, dpi, dpi, bitmap.Format, null,
            CopyPixels(bitmap, out int stride), stride);
        withDpi.Freeze();
        return withDpi;
    }

    private static byte[] CopyPixels(BitmapSource bitmap, out int stride)
    {
        stride = (bitmap.PixelWidth * bitmap.Format.BitsPerPixel + 7) / 8;
        var data = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(data, stride, 0);
        return data;
    }
}
