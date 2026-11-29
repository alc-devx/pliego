using System.Windows;
using System.Windows.Media;
using static Pliego.Pdf.PdfiumNative;

namespace Pliego.Pdf;

/// <summary>Una tabla para dibujar en la página.</summary>
public sealed class TableSpec
{
    public TableSpec(string[,] cells) => Cells = cells;

    /// <summary>Texto de cada celda [fila, columna]. La fila 0 es la cabecera si <see cref="HeaderRow"/>.</summary>
    public string[,] Cells { get; }

    public int Rows => Cells.GetLength(0);
    public int Columns => Cells.GetLength(1);
    public bool HeaderRow { get; init; } = true;
    public Color? HeaderColor { get; init; } = Color.FromRgb(0x1F, 0x4E, 0x79);
    public bool Striped { get; init; } = true;
    public float FontSize { get; init; } = 10;
    public FontChoice Font { get; init; } = FontChoice.Sans;
    public float BorderWidth { get; init; } = 0.75f;
}

public enum PageNumberPosition { BottomCenter, BottomRight, BottomLeft, TopRight, TopCenter }

/// <summary>Tablas, números de página y marcas de agua: contenido nuevo dibujado con objetos PDF normales.</summary>
public sealed partial class PdfDocument
{
    /// <summary>
    /// Dibuja una tabla con su esquina superior izquierda y su ancho en <paramref name="area"/> (normalizado de
    /// pantalla). La altura sale del texto. Devuelve la altura que ha ocupado (normalizada).
    /// Después, cada celda se puede editar como cualquier otro texto.
    /// </summary>
    public double AddTable(int pageIndex, Rect area, TableSpec spec)
    {
        if (spec.Rows == 0 || spec.Columns == 0) return 0;
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                var (origin, right, down, widthPt) = Frame(page, area.X, area.Y, area.Width);
                double heightPagePt = (MapToPage(page, 0, 1) - MapToPage(page, 0, 0)).Length;
                float size = spec.FontSize;
                double pad = size * 0.45, line = size * 1.22;
                string regular = StandardFontName(spec.Font, false, false), bold = StandardFontName(spec.Font, true, false);
                double colWidth = widthPt / spec.Columns;

                // Repartir el texto de cada celda en líneas que quepan en su columna
                var lines = new List<string>[spec.Rows, spec.Columns];
                var rowHeights = new double[spec.Rows];
                for (int r = 0; r < spec.Rows; r++)
                {
                    bool header = spec.HeaderRow && r == 0;
                    for (int c = 0; c < spec.Columns; c++)
                    {
                        lines[r, c] = WrapText(spec.Cells[r, c] ?? "", header ? bold : regular, size, colWidth - 2 * pad);
                        rowHeights[r] = Math.Max(rowHeights[r], Math.Max(1, lines[r, c].Count) * line + 2 * pad);
                    }
                }
                double total = rowHeights.Sum();

                Point At(double x, double y) => origin + right * x + down * y;

                // Fondos: cabecera y filas alternas
                double y0 = 0;
                for (int r = 0; r < spec.Rows; r++)
                {
                    Color? fill = spec.HeaderRow && r == 0 ? spec.HeaderColor
                        : spec.Striped && (r - (spec.HeaderRow ? 1 : 0)) % 2 == 1 ? Color.FromRgb(0xF1, 0xF4, 0xF8) : null;
                    if (fill is { } f)
                    {
                        IntPtr box = Polygon(new[] { At(0, y0), At(widthPt, y0), At(widthPt, y0 + rowHeights[r]), At(0, y0 + rowHeights[r]) });
                        FPDFPageObj_SetFillColor(box, f.R, f.G, f.B, 255);
                        FPDFPath_SetDrawMode(box, 1, false);
                        FPDFPage_InsertObject(page, box);
                    }
                    y0 += rowHeights[r];
                }

                // Líneas de la cuadrícula
                var start = At(0, 0);
                IntPtr grid = FPDFPageObj_CreateNewPath((float)start.X, (float)start.Y);
                double y = 0;
                for (int r = 0; r <= spec.Rows; r++)
                {
                    var a = At(0, y);
                    var b = At(widthPt, y);
                    FPDFPath_MoveTo(grid, (float)a.X, (float)a.Y);
                    FPDFPath_LineTo(grid, (float)b.X, (float)b.Y);
                    if (r < spec.Rows) y += rowHeights[r];
                }
                for (int c = 0; c <= spec.Columns; c++)
                {
                    var a = At(c * colWidth, 0);
                    var b = At(c * colWidth, total);
                    FPDFPath_MoveTo(grid, (float)a.X, (float)a.Y);
                    FPDFPath_LineTo(grid, (float)b.X, (float)b.Y);
                }
                FPDFPageObj_SetStrokeColor(grid, 0x6B, 0x77, 0x85, 255);
                FPDFPageObj_SetStrokeWidth(grid, spec.BorderWidth);
                FPDFPath_SetDrawMode(grid, 0, true);
                FPDFPage_InsertObject(page, grid);

                // Texto
                y = 0;
                var up = -down;
                for (int r = 0; r < spec.Rows; r++)
                {
                    bool header = spec.HeaderRow && r == 0;
                    bool lightText = header && spec.HeaderColor is { } hc && (hc.R * 0.299 + hc.G * 0.587 + hc.B * 0.114) < 140;
                    string font = header ? bold : regular;
                    for (int c = 0; c < spec.Columns; c++)
                    {
                        var cellLines = lines[r, c];
                        for (int k = 0; k < cellLines.Count; k++)
                        {
                            if (cellLines[k].Length == 0) continue;
                            double offset = pad;
                            if (header) offset = Math.Max(pad, (colWidth - MeasureText(font, size, cellLines[k])) / 2);
                            var baseline = At(c * colWidth + offset, y + pad + size * 0.85 + k * line);
                            IntPtr text = CreateText(font, size, cellLines[k]);
                            byte shade = lightText ? (byte)255 : (byte)0x1A;
                            FPDFPageObj_SetFillColor(text, shade, shade, shade, 255);
                            FPDFPageObj_Transform(text, right.X, right.Y, up.X, up.Y, baseline.X, baseline.Y);
                            FPDFPage_InsertObject(page, text);
                        }
                    }
                    y += rowHeights[r];
                }

                FPDFPage_GenerateContent(page);
                Touch();
                return heightPagePt <= 0 ? 0 : total / heightPagePt;
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Pone el número de página en cada una (o en las indicadas). Formato: {n} número, {total} páginas.</summary>
    public void AddPageNumbers(string format, PageNumberPosition position, float size, int firstNumber, IReadOnlyCollection<int>? onlyPages = null)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            int total = PageCount;
            for (int i = 0; i < total; i++)
            {
                if (onlyPages is not null && !onlyPages.Contains(i)) continue;
                string text = format.Replace("{n}", (i + firstNumber).ToString()).Replace("{total}", (total + firstNumber - 1).ToString());
                IntPtr page = LoadPageOrThrow(i);
                try
                {
                    var (origin, right, down, widthPt) = Frame(page, 0, 0, 1);
                    double heightPt = (MapToPage(page, 0, 1) - MapToPage(page, 0, 0)).Length;
                    double margin = Math.Min(36, heightPt * 0.05);
                    double width = MeasureText("Helvetica", size, text);
                    double x = position switch
                    {
                        PageNumberPosition.BottomLeft => margin,
                        PageNumberPosition.BottomRight or PageNumberPosition.TopRight => widthPt - margin - width,
                        _ => (widthPt - width) / 2
                    };
                    double y = position is PageNumberPosition.TopRight or PageNumberPosition.TopCenter ? margin : heightPt - margin + size * 0.3;
                    var baseline = origin + right * x + down * y;
                    var up = -down;
                    IntPtr obj = CreateText("Helvetica", size, text);
                    FPDFPageObj_SetFillColor(obj, 0x40, 0x40, 0x40, 255);
                    FPDFPageObj_Transform(obj, right.X, right.Y, up.X, up.Y, baseline.X, baseline.Y);
                    FPDFPage_InsertObject(page, obj);
                    FPDFPage_GenerateContent(page);
                }
                finally
                {
                    FPDF_ClosePage(page);
                }
            }
            Touch();
        }
    }

    /// <summary>Marca de agua en diagonal (por ejemplo «BORRADOR» o «COPIA»), semitransparente, en todas las páginas.</summary>
    public void AddWatermark(string text, Color color, double opacity, IReadOnlyCollection<int>? onlyPages = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lock (Sync)
        {
            ThrowIfDisposed();
            for (int i = 0; i < PageCount; i++)
            {
                if (onlyPages is not null && !onlyPages.Contains(i)) continue;
                IntPtr page = LoadPageOrThrow(i);
                try
                {
                    var (origin, right, down, widthPt) = Frame(page, 0, 0, 1);
                    double heightPt = (MapToPage(page, 0, 1) - MapToPage(page, 0, 0)).Length;
                    // Diagonal de abajo-izquierda a arriba-derecha, ocupando ~75 % de la diagonal
                    var dirScreen = new Vector(widthPt, -heightPt);
                    double diagonal = dirScreen.Length;
                    dirScreen /= diagonal;
                    var dir = right * dirScreen.X + down * dirScreen.Y;          // a lo largo del texto
                    var normal = right * dirScreen.Y + down * -dirScreen.X;       // "arriba" del texto (perpendicular)
                    double widthAt100 = MeasureText("Helvetica-Bold", 100, text);
                    float size = (float)Math.Clamp(100 * diagonal * 0.75 / Math.Max(1, widthAt100), 12, 220);
                    double textWidth = widthAt100 * size / 100;
                    var center = origin + right * (widthPt / 2) + down * (heightPt / 2);
                    var baseline = center - dir * (textWidth / 2) - normal * (size * 0.35);
                    IntPtr obj = CreateText("Helvetica-Bold", size, text);
                    FPDFPageObj_SetFillColor(obj, color.R, color.G, color.B, (uint)Math.Clamp(opacity * 255, 10, 255));
                    FPDFPageObj_Transform(obj, dir.X, dir.Y, normal.X, normal.Y, baseline.X, baseline.Y);
                    FPDFPage_InsertObject(page, obj);
                    FPDFPage_GenerateContent(page);
                }
                finally
                {
                    FPDF_ClosePage(page);
                }
            }
            Touch();
        }
    }

    // ------------------------------------------------------------------ ayudas

    /// <summary>
    /// Origen (esquina superior izquierda en pantalla) y vectores unitarios "derecha" y "abajo" de la pantalla
    /// expresados en coordenadas PDF, más el ancho en puntos. Así lo dibujado sale derecho aunque la página esté girada.
    /// </summary>
    private static (Point Origin, Vector Right, Vector Down, double WidthPt) Frame(IntPtr page, double fx, double fy, double fw)
    {
        var origin = MapToPage(page, fx, fy);
        var rightPoint = MapToPage(page, Math.Min(1, fx + fw), fy);
        var downPoint = MapToPage(page, fx, Math.Min(1, fy + 0.05));
        var rightVector = rightPoint - origin;
        double width = rightVector.Length;
        return (origin, Normalize(rightVector), Normalize(downPoint - origin), width);
    }

    private static IntPtr Polygon(IReadOnlyList<Point> points)
    {
        IntPtr path = FPDFPageObj_CreateNewPath((float)points[0].X, (float)points[0].Y);
        foreach (var p in points.Skip(1)) FPDFPath_LineTo(path, (float)p.X, (float)p.Y);
        FPDFPath_Close(path);
        return path;
    }

    /// <summary>Ancho en puntos de un texto con una fuente estándar (se mide creando el objeto sin ponerlo en la página).</summary>
    private double MeasureText(string font, float size, string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        IntPtr obj = CreateText(font, size, text);
        try
        {
            FPDFPageObj_GetBounds(obj, out float left, out _, out float right, out _);
            double width = right - left;
            // Los espacios del principio y del final no cuentan en el contorno de la tinta
            int spaces = text.Length - text.TrimEnd().Length + (text.Length - text.TrimStart().Length);
            return width + spaces * size * 0.28;
        }
        finally
        {
            FPDFPageObj_Destroy(obj);
        }
    }

    private List<string> WrapText(string text, string font, float size, double maxWidth)
    {
        var result = new List<string>();
        foreach (string paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            var words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                result.Add("");
                continue;
            }
            string current = "";
            foreach (string word in words)
            {
                string candidate = current.Length == 0 ? word : current + " " + word;
                if (current.Length > 0 && MeasureText(font, size, candidate) > maxWidth)
                {
                    result.Add(current);
                    current = word;
                }
                else
                {
                    current = candidate;
                }
            }
            result.Add(current);
        }
        return result;
    }
}
