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
                var selected = new List<int>();
                for (int i = 0; i < count; i++)
                {
                    if (!FPDFText_GetCharBox(textPage, i, out double l, out double r, out double b, out double t)) continue;
                    if (r - l <= 0 && t - b <= 0) continue;
                    double cx = (l + r) / 2, cy = (b + t) / 2;
                    if (box.Contains(cx, cy)) selected.Add(i);
                }
                if (selected.Count == 0) return 0;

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
