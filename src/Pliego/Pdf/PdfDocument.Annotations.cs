using System.Text;
using System.Windows;
using System.Windows.Media;
using static Pliego.Pdf.PdfiumNative;

namespace Pliego.Pdf;

public enum MarkupKind { Highlight = 9, Underline = 10, StrikeOut = 12 }

public enum ShapeKind { Rectangle = 5, Ellipse = 6 }

/// <summary>Un comentario (anotación) de la página: nota, resaltado, forma, dibujo…</summary>
public sealed record AnnotationInfo(int PageIndex, int Index, int Subtype, string KindLabel, Rect Bounds, string Contents);

/// <summary>
/// Comentarios como los de Acrobat: resaltar, subrayar y tachar texto, notas adhesivas, rectángulos, círculos
/// y dibujo a mano. Son anotaciones PDF estándar: se ven en cualquier lector y se pueden borrar sin tocar el texto.
/// PDFium genera su apariencia al dibujar la página.
/// </summary>
public sealed partial class PdfDocument
{
    private const int AnnotText = 1, AnnotSquare = 5, AnnotCircle = 6, AnnotInk = 15;
    private const int FlagPrint = 4, FlagNoZoom = 8, FlagNoRotate = 16;

    private static string Author => Environment.UserName;

    /// <summary>
    /// Resalta, subraya o tacha el texto que cae dentro del rectángulo (normalizado de pantalla).
    /// Devuelve cuántas líneas se han marcado (0 si no había texto).
    /// </summary>
    public int AddTextMarkup(int pageIndex, Rect area, MarkupKind kind, Color color)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            IntPtr textPage = FPDFText_LoadPage(page);
            try
            {
                var box = PageRect(page, area);
                int count = FPDFText_CountChars(textPage);
                var boxes = new (double L, double R, double B, double T)?[count];
                for (int i = 0; i < count; i++)
                    if (FPDFText_GetCharBox(textPage, i, out double l, out double r, out double b, out double t) && (r - l > 0 || t - b > 0))
                        boxes[i] = (l, r, b, t);

                var selected = new List<int>();
                if (box.Height < 14 || box.Width < 6)
                {
                    // Arrastre fino a lo largo de una línea (lo normal, como en Acrobat): de la letra donde empieza a la
                    // letra donde acaba, aunque el ratón no pase justo por el centro de cada una
                    double y = box.Top + box.Height / 2;
                    int first = Nearest(box.Left, y), last = Nearest(box.Right, y);
                    if (first >= 0 && last >= 0)
                        for (int i = Math.Min(first, last); i <= Math.Max(first, last); i++)
                            if (boxes[i] is not null) selected.Add(i);
                }
                else
                {
                    // Rectángulo sobre varias líneas: todas las letras que toca (no hace falta cubrirlas enteras)
                    for (int i = 0; i < count; i++)
                        if (boxes[i] is { } c && c.R >= box.Left && c.L <= box.Right && c.T >= box.Top && c.B <= box.Bottom)
                            selected.Add(i);
                }
                if (selected.Count == 0) return 0;

                // Letra más cercana a un punto (como mucho a 12 puntos), dando más peso a la distancia vertical
                int Nearest(double x, double y)
                {
                    int best = -1;
                    double bestDistance = double.MaxValue;
                    for (int i = 0; i < count; i++)
                    {
                        if (boxes[i] is not { } c) continue;
                        double dx = x < c.L ? c.L - x : x > c.R ? x - c.R : 0;
                        double dy = y < c.B ? c.B - y : y > c.T ? y - c.T : 0;
                        double distance = dx + dy * 3;
                        if (distance < bestDistance) { bestDistance = distance; best = i; }
                    }
                    return bestDistance <= 12 ? best : -1;
                }

                // Tramos seguidos de caracteres (se toleran los espacios entre palabras)
                var rects = new List<(double L, double T, double R, double B)>();
                int start = selected[0], previous = selected[0];
                void Flush(int from, int to)
                {
                    int n = FPDFText_CountRects(textPage, from, to - from + 1);
                    for (int k = 0; k < n; k++)
                        if (FPDFText_GetRect(textPage, k, out double l, out double t, out double r, out double b) != 0)
                            rects.Add((l, t, r, b));
                }
                foreach (int index in selected.Skip(1))
                {
                    if (index - previous > 2)
                    {
                        Flush(start, previous);
                        start = index;
                    }
                    previous = index;
                }
                Flush(start, previous);
                if (rects.Count == 0) return 0;

                IntPtr annot = FPDFPage_CreateAnnot(page, (int)kind);
                if (annot == IntPtr.Zero) throw new InvalidOperationException("No se pudo crear el comentario.");
                try
                {
                    foreach (var (l, t, r, b) in rects)
                    {
                        var quad = new FS_QUADPOINTSF
                        {
                            X1 = (float)l, Y1 = (float)t, X2 = (float)r, Y2 = (float)t,
                            X3 = (float)l, Y3 = (float)b, X4 = (float)r, Y4 = (float)b
                        };
                        FPDFAnnot_AppendAttachmentPoints(annot, ref quad);
                    }
                    var union = new FS_RECTF
                    {
                        Left = (float)rects.Min(x => x.L), Right = (float)rects.Max(x => x.R),
                        Top = (float)rects.Max(x => x.T), Bottom = (float)rects.Min(x => x.B)
                    };
                    FPDFAnnot_SetRect(annot, ref union);
                    FPDFAnnot_SetColor(annot, 0, color.R, color.G, color.B, 255);
                    FPDFAnnot_SetFlags(annot, FlagPrint);
                    FPDFAnnot_SetStringValue(annot, "T", Author);
                }
                finally
                {
                    FPDFPage_CloseAnnot(annot);
                }
                Touch();
                return rects.Count;
            }
            finally
            {
                FPDFText_ClosePage(textPage);
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Nota adhesiva (el icono de bocadillo) en un punto de la página.</summary>
    public void AddNote(int pageIndex, double fx, double fy, string text, Color color)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                var p = MapToPage(page, fx, fy);
                IntPtr annot = FPDFPage_CreateAnnot(page, AnnotText);
                if (annot == IntPtr.Zero) throw new InvalidOperationException("No se pudo crear la nota.");
                try
                {
                    var rect = new FS_RECTF { Left = (float)p.X, Top = (float)p.Y, Right = (float)p.X + 20, Bottom = (float)p.Y - 20 };
                    FPDFAnnot_SetRect(annot, ref rect);
                    FPDFAnnot_SetColor(annot, 0, color.R, color.G, color.B, 255);
                    FPDFAnnot_SetStringValue(annot, "Contents", text);
                    FPDFAnnot_SetStringValue(annot, "T", Author);
                    FPDFAnnot_SetFlags(annot, FlagPrint | FlagNoZoom | FlagNoRotate);
                    // Icono de nota (hoja con líneas) para los lectores e impresoras que no lo dibujan solos
                    double x = rect.Left, y = rect.Bottom;
                    SetAppearance(annot,
                        $"q {Rgb(color)} rg 0.25 0.25 0.25 RG 0.8 w {N(x + 1)} {N(y + 1)} 18 18 re B " +
                        $"0.25 0.25 0.25 RG 0.9 w {N(x + 4)} {N(y + 14)} m {N(x + 16)} {N(y + 14)} l {N(x + 4)} {N(y + 10)} m {N(x + 16)} {N(y + 10)} l " +
                        $"{N(x + 4)} {N(y + 6)} m {N(x + 12)} {N(y + 6)} l S Q");
                }
                finally
                {
                    FPDFPage_CloseAnnot(annot);
                }
                Touch();
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Rectángulo o círculo (solo el borde) para señalar algo.</summary>
    public void AddShape(int pageIndex, Rect area, ShapeKind kind, Color color, float width = 2)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                var box = PageRect(page, area);
                IntPtr annot = FPDFPage_CreateAnnot(page, (int)kind);
                if (annot == IntPtr.Zero) throw new InvalidOperationException("No se pudo crear la forma.");
                try
                {
                    var rect = new FS_RECTF { Left = (float)box.Left, Right = (float)box.Right, Top = (float)box.Bottom, Bottom = (float)box.Top };
                    // (en coordenadas PDF el eje Y sube: Rect.Bottom es el borde de arriba)
                    FPDFAnnot_SetRect(annot, ref rect);
                    FPDFAnnot_SetColor(annot, 0, color.R, color.G, color.B, 255);
                    FPDFAnnot_SetBorder(annot, 0, 0, width);
                    FPDFAnnot_SetFlags(annot, FlagPrint);
                    FPDFAnnot_SetStringValue(annot, "T", Author);
                    double h = width / 2.0, l = rect.Left + h, b = rect.Bottom + h, w = rect.Right - rect.Left - width, hgt = rect.Top - rect.Bottom - width;
                    SetAppearance(annot, kind == ShapeKind.Ellipse
                        ? $"q {Rgb(color)} RG {N(width)} w {Ellipse(l, b, w, hgt)} S Q"
                        : $"q {Rgb(color)} RG {N(width)} w {N(l)} {N(b)} {N(w)} {N(hgt)} re S Q");
                }
                finally
                {
                    FPDFPage_CloseAnnot(annot);
                }
                Touch();
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    private static string N(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
    private static string Rgb(Color c) => $"{N(c.R / 255.0)} {N(c.G / 255.0)} {N(c.B / 255.0)}";

    /// <summary>Elipse con cuatro curvas de Bézier, dentro del rectángulo dado.</summary>
    private static string Ellipse(double x, double y, double w, double h)
    {
        const double k = 0.5523;
        double cx = x + w / 2, cy = y + h / 2, rx = w / 2, ry = h / 2;
        return $"{N(cx + rx)} {N(cy)} m " +
               $"{N(cx + rx)} {N(cy + k * ry)} {N(cx + k * rx)} {N(cy + ry)} {N(cx)} {N(cy + ry)} c " +
               $"{N(cx - k * rx)} {N(cy + ry)} {N(cx - rx)} {N(cy + k * ry)} {N(cx - rx)} {N(cy)} c " +
               $"{N(cx - rx)} {N(cy - k * ry)} {N(cx - k * rx)} {N(cy - ry)} {N(cx)} {N(cy - ry)} c " +
               $"{N(cx + k * rx)} {N(cy - ry)} {N(cx + rx)} {N(cy - k * ry)} {N(cx + rx)} {N(cy)} c";
    }

    /// <summary>
    /// Guarda cómo se dibuja la anotación (/AP). Pliego y Acrobat la dibujan aunque no la tenga, pero otros lectores,
    /// navegadores e impresoras no: sin ella, las notas y las formas no aparecen.
    /// </summary>
    private static void SetAppearance(IntPtr annot, string content)
    {
        try
        {
            FPDFAnnot_SetAP(annot, 0, content);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Apariencia de la anotación");
        }
    }

    /// <summary>Trazo a mano alzada. Los puntos son normalizados de pantalla.</summary>
    public void AddInk(int pageIndex, IReadOnlyList<Point> points, Color color, float width = 2)
    {
        if (points.Count < 2) return;
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                var pdf = points.Select(p => MapToPage(page, p.X, p.Y)).ToList();
                IntPtr annot = FPDFPage_CreateAnnot(page, AnnotInk);
                if (annot == IntPtr.Zero) throw new InvalidOperationException("No se pudo crear el dibujo.");
                try
                {
                    var stroke = pdf.Select(p => new FS_POINTF { X = (float)p.X, Y = (float)p.Y }).ToArray();
                    FPDFAnnot_AddInkStroke(annot, stroke, (nuint)stroke.Length);
                    float pad = width + 2;
                    var rect = new FS_RECTF
                    {
                        Left = (float)pdf.Min(p => p.X) - pad, Right = (float)pdf.Max(p => p.X) + pad,
                        Bottom = (float)pdf.Min(p => p.Y) - pad, Top = (float)pdf.Max(p => p.Y) + pad
                    };
                    FPDFAnnot_SetRect(annot, ref rect);
                    FPDFAnnot_SetColor(annot, 0, color.R, color.G, color.B, 255);
                    FPDFAnnot_SetBorder(annot, 0, 0, width);
                    FPDFAnnot_SetFlags(annot, FlagPrint);
                    FPDFAnnot_SetStringValue(annot, "T", Author);
                    var path = new System.Text.StringBuilder($"q {Rgb(color)} RG {N(width)} w 1 J 1 j {N(pdf[0].X)} {N(pdf[0].Y)} m ");
                    foreach (var point in pdf.Skip(1)) path.Append($"{N(point.X)} {N(point.Y)} l ");
                    SetAppearance(annot, path.Append("S Q").ToString());
                }
                finally
                {
                    FPDFPage_CloseAnnot(annot);
                }
                Touch();
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Comentarios de la página (sin campos de formulario, enlaces ni ventanas emergentes).</summary>
    public List<AnnotationInfo> GetAnnotations(int pageIndex)
    {
        var result = new List<AnnotationInfo>();
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                int count = FPDFPage_GetAnnotCount(page);
                for (int i = 0; i < count; i++)
                {
                    IntPtr annot = FPDFPage_GetAnnot(page, i);
                    if (annot == IntPtr.Zero) continue;
                    try
                    {
                        int subtype = FPDFAnnot_GetSubtype(annot);
                        string? label = subtype switch
                        {
                            1 => "Nota", 3 => "Texto libre", 4 => "Línea", 5 => "Rectángulo", 6 => "Círculo",
                            7 => "Polígono", 8 => "Polilínea", 9 => "Resaltado", 10 => "Subrayado", 11 => "Subrayado ondulado",
                            12 => "Tachado", 13 => "Sello", 14 => "Marca de inserción", 15 => "Dibujo", _ => null
                        };
                        if (label is null || !FPDFAnnot_GetRect(annot, out var r)) continue;
                        result.Add(new AnnotationInfo(pageIndex, i, subtype, label,
                            NormalizedBounds(page, Math.Min(r.Left, r.Right), Math.Min(r.Top, r.Bottom), Math.Max(r.Left, r.Right), Math.Max(r.Top, r.Bottom)),
                            ReadAnnotString(annot, "Contents")));
                    }
                    finally
                    {
                        FPDFPage_CloseAnnot(annot);
                    }
                }
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
        return result;
    }

    public void SetAnnotationContents(int pageIndex, int index, string text)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                IntPtr annot = FPDFPage_GetAnnot(page, index);
                if (annot == IntPtr.Zero) throw new InvalidOperationException("No se encontró el comentario.");
                try
                {
                    FPDFAnnot_SetStringValue(annot, "Contents", text);
                }
                finally
                {
                    FPDFPage_CloseAnnot(annot);
                }
                Touch();
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    public void DeleteAnnotation(int pageIndex, int index)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                if (!FPDFPage_RemoveAnnot(page, index)) throw new InvalidOperationException("No se pudo borrar el comentario.");
                Touch();
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    private static string ReadAnnotString(IntPtr annot, string key)
    {
        uint length = FPDFAnnot_GetStringValue(annot, key, null, 0);
        if (length <= 2) return string.Empty;
        var buffer = new byte[length];
        FPDFAnnot_GetStringValue(annot, key, buffer, length);
        return Encoding.Unicode.GetString(buffer, 0, (int)length - 2);
    }

    /// <summary>Rectángulo normalizado de pantalla → rectángulo en coordenadas PDF (X a la derecha, Y hacia arriba).</summary>
    private static Rect PageRect(IntPtr page, Rect area)
    {
        var a = MapToPage(page, area.Left, area.Top);
        var b = MapToPage(page, area.Right, area.Bottom);
        return new Rect(new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)), new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
    }
}
