using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using static Pliego.Pdf.PdfiumNative;

namespace Pliego.Pdf;

public enum MarkKind
{
    Check,
    Cross,
    Dot
}

/// <summary>
/// «Rellenar y firmar» como en Acrobat: marcar casillas de un PDF que no es un formulario (✓, ✗, ●).
/// La marca se dibuja en la propia página (no es un comentario): se ve y se imprime igual en cualquier programa.
/// </summary>
public sealed partial class PdfDocument
{
    [DllImport("pdfium.dll")] private static extern int FPDFPageObj_SetLineJoin(IntPtr pageObject, int lineJoin);
    [DllImport("pdfium.dll")] private static extern int FPDFPageObj_SetLineCap(IntPtr pageObject, int lineCap);
    [DllImport("pdfium.dll")] private static extern int FPDFPath_BezierTo(IntPtr path, float x1, float y1, float x2, float y2, float x3, float y3);

    /// <summary>
    /// Dibuja una marca centrada en (fx, fy) (posición en la página mostrada, de 0 a 1). sizePt es el lado de la casilla.
    /// </summary>
    public void AddMark(int pageIndex, double fx, double fy, MarkKind kind, double sizePt, Color color)
    {
        sizePt = Math.Clamp(sizePt, 4, 72);
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                // Vectores "derecha" y "abajo" de la pantalla en coordenadas PDF: la marca sale derecha aunque la página esté girada
                var center = MapToPage(page, fx, fy);
                var right = Normalize(MapToPage(page, Math.Min(1, fx + 0.05), fy) - center);
                var down = Normalize(MapToPage(page, fx, Math.Min(1, fy + 0.05)) - center);
                if (fx + 0.05 > 1) right = -Normalize(MapToPage(page, fx - 0.05, fy) - center);
                if (fy + 0.05 > 1) down = -Normalize(MapToPage(page, fx, fy - 0.05) - center);
                Point At(double x, double y) => center + right * (x * sizePt) + down * (y * sizePt);

                IntPtr path;
                if (kind == MarkKind.Dot)
                {
                    // Círculo relleno con cuatro curvas de Bézier
                    const double r = 0.28, k = 0.5523 * 0.28;
                    var p0 = At(r, 0);
                    path = FPDFPageObj_CreateNewPath((float)p0.X, (float)p0.Y);
                    Curve(path, At(r, k), At(k, r), At(0, r));
                    Curve(path, At(-k, r), At(-r, k), At(-r, 0));
                    Curve(path, At(-r, -k), At(-k, -r), At(0, -r));
                    Curve(path, At(k, -r), At(r, -k), At(r, 0));
                    FPDFPath_Close(path);
                    FPDFPageObj_SetFillColor(path, color.R, color.G, color.B, 255);
                    FPDFPath_SetDrawMode(path, 1, false);
                }
                else
                {
                    var start = kind == MarkKind.Check ? At(-0.38, 0.02) : At(-0.34, -0.34);
                    path = FPDFPageObj_CreateNewPath((float)start.X, (float)start.Y);
                    if (kind == MarkKind.Check)
                    {
                        Line(path, At(-0.12, 0.30));
                        Line(path, At(0.40, -0.36));
                    }
                    else
                    {
                        Line(path, At(0.34, 0.34));
                        Move(path, At(-0.34, 0.34));
                        Line(path, At(0.34, -0.34));
                    }
                    FPDFPageObj_SetStrokeColor(path, color.R, color.G, color.B, 255);
                    FPDFPageObj_SetStrokeWidth(path, (float)Math.Max(0.8, sizePt * 0.13));
                    FPDFPageObj_SetLineJoin(path, 1); // redondeado
                    FPDFPageObj_SetLineCap(path, 1);
                    FPDFPath_SetDrawMode(path, 0, true);
                }
                FPDFPage_InsertObject(page, path);
                FPDFPage_GenerateContent(page);
                Touch();
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }

        static void Line(IntPtr path, Point p) => FPDFPath_LineTo(path, (float)p.X, (float)p.Y);
        static void Move(IntPtr path, Point p) => FPDFPath_MoveTo(path, (float)p.X, (float)p.Y);
        static void Curve(IntPtr path, Point a, Point b, Point c) =>
            FPDFPath_BezierTo(path, (float)a.X, (float)a.Y, (float)b.X, (float)b.Y, (float)c.X, (float)c.Y);
    }
}
