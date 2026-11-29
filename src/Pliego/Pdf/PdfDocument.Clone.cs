using System.Runtime.InteropServices;
using System.Windows;
using static Pliego.Pdf.PdfiumNative;

namespace Pliego.Pdf;

/// <summary>
/// Copias exactas de objetos de la página (texto e imágenes): misma fuente, tamaño, color, giro…
/// Cada trozo de texto se copia tal cual, así un párrafo con palabras en negrita o en otro color queda igual.
/// </summary>
public sealed partial class PdfDocument
{
    [DllImport("pdfium.dll")] private static extern int FPDFPageObj_SetMatrix(IntPtr pageObject, ref FS_MATRIX matrix);
    [DllImport("pdfium.dll")] private static extern int FPDFTextObj_GetTextRenderMode(IntPtr textObject);
    [DllImport("pdfium.dll")] private static extern int FPDFTextObj_SetTextRenderMode(IntPtr textObject, int mode);
    [DllImport("pdfium.dll")] private static extern int FPDFPageObj_GetStrokeColor(IntPtr pageObject, out uint r, out uint g, out uint b, out uint a);
    [DllImport("pdfium.dll")] private static extern int FPDFPageObj_GetStrokeWidth(IntPtr pageObject, out float width);

    /// <summary>
    /// Duplica los objetos indicados desplazándolos (dx, dy) en puntos de la página (eje Y hacia arriba).
    /// Devuelve los índices de las copias (van al final de la lista de objetos).
    /// </summary>
    public List<int> DuplicateObjects(int pageIndex, IReadOnlyList<int> indices, double dx, double dy)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            IntPtr textPage = FPDFText_LoadPage(page);
            var created = new List<int>();
            try
            {
                int before = FPDFPage_CountObjects(page);
                var copies = new List<IntPtr>();
                foreach (int index in indices.Distinct().OrderBy(i => i))
                {
                    IntPtr obj = FPDFPage_GetObject(page, index);
                    if (obj == IntPtr.Zero) continue;
                    IntPtr copy = FPDFPageObj_GetType(obj) switch
                    {
                        FPDF_PAGEOBJ_TEXT => CloneText(obj, textPage),
                        FPDF_PAGEOBJ_IMAGE => CloneImage(page, obj),
                        _ => IntPtr.Zero
                    };
                    if (copy == IntPtr.Zero) continue;
                    FPDFPageObj_Transform(copy, 1, 0, 0, 1, dx, dy);
                    copies.Add(copy);
                }
                foreach (var copy in copies) FPDFPage_InsertObject(page, copy);
                for (int i = 0; i < copies.Count; i++) created.Add(before + i);
                if (copies.Count > 0)
                {
                    FPDFPage_GenerateContent(page);
                    Touch();
                }
                return created;
            }
            finally
            {
                if (textPage != IntPtr.Zero) FPDFText_ClosePage(textPage);
                FPDF_ClosePage(page);
            }
        }
    }

    private IntPtr CloneText(IntPtr obj, IntPtr textPage)
    {
        string text = ReadText(obj, textPage);
        if (text.Length == 0 || text.Contains('�')) return IntPtr.Zero; // sin mapa de caracteres: no se puede copiar fiel
        IntPtr font = FPDFTextObj_GetFont(obj);
        if (font == IntPtr.Zero || FPDFTextObj_GetFontSize(obj, out float size) == 0) return IntPtr.Zero;
        // El tamaño "real" ya va en la matriz del objeto: se crea con el tamaño de la fuente y se copia la matriz
        IntPtr copy = FPDFPageObj_CreateTextObj(_doc, font, size);
        if (copy == IntPtr.Zero) return IntPtr.Zero;
        if (FPDFText_SetText(copy, text) == 0)
        {
            FPDFPageObj_Destroy(copy);
            return IntPtr.Zero;
        }
        if (FPDFPageObj_GetFillColor(obj, out uint r, out uint g, out uint b, out uint a) != 0)
            FPDFPageObj_SetFillColor(copy, r, g, b, a);
        if (FPDFPageObj_GetStrokeColor(obj, out r, out g, out b, out a) != 0)
            FPDFPageObj_SetStrokeColor(copy, r, g, b, a);
        if (FPDFPageObj_GetStrokeWidth(obj, out float width) != 0) FPDFPageObj_SetStrokeWidth(copy, width);
        int mode = FPDFTextObj_GetTextRenderMode(obj);
        if (mode >= 0) FPDFTextObj_SetTextRenderMode(copy, mode);
        if (FPDFPageObj_GetMatrix(obj, out var matrix) != 0) FPDFPageObj_SetMatrix(copy, ref matrix);
        return copy;
    }

    private IntPtr CloneImage(IntPtr page, IntPtr obj)
    {
        // La imagen tal como se ve (con su transparencia) a su resolución original
        IntPtr bitmap = FPDFImageObj_GetBitmap(obj);
        if (bitmap == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            IntPtr copy = FPDFPageObj_NewImageObj(_doc);
            if (copy == IntPtr.Zero) return IntPtr.Zero;
            if (FPDFImageObj_SetBitmap(IntPtr.Zero, 0, copy, bitmap) == 0)
            {
                FPDFPageObj_Destroy(copy);
                return IntPtr.Zero;
            }
            if (FPDFPageObj_GetMatrix(obj, out var matrix) != 0) FPDFPageObj_SetMatrix(copy, ref matrix);
            return copy;
        }
        finally
        {
            FPDFBitmap_Destroy(bitmap);
        }
    }

    /// <summary>Pasa un desplazamiento en la pantalla (fracción de la página mostrada) a puntos de la página.</summary>
    public Vector DisplayOffsetToPage(int pageIndex, double dfx, double dfy)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                var a = MapToPage(page, 0.5, 0.5);
                var b = MapToPage(page, 0.5 + dfx, 0.5 + dfy);
                return b - a;
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>
    /// Edición «como Acrobat»: si el cambio cae dentro de un único trozo de texto (una palabra, un número, una fecha…)
    /// y la fuente del PDF tiene todas las letras nuevas, se cambia solo ese trozo. Así se conservan exactamente su
    /// fuente, tamaño, color y posición, y el resto del párrafo no se toca. Si no se puede, devuelve false
    /// (y quien llama reescribe el bloque entero).
    /// </summary>
    public bool TryEditInPlace(int pageIndex, TextBlockInfo block, string newText)
    {
        string oldText = block.Text;
        if (newText == oldText || block.Spans.Count == 0 || newText.Contains('\n')) return false;

        // Una sola zona cambiada: lo que hay entre el principio común y el final común
        int prefix = 0;
        while (prefix < oldText.Length && prefix < newText.Length && oldText[prefix] == newText[prefix]) prefix++;
        int suffix = 0;
        while (suffix < oldText.Length - prefix && suffix < newText.Length - prefix &&
               oldText[oldText.Length - 1 - suffix] == newText[newText.Length - 1 - suffix]) suffix++;
        int oldEnd = oldText.Length - suffix;
        string inserted = newText.Substring(prefix, newText.Length - suffix - prefix);

        // El trozo que contiene la zona (si solo se escribe, el trozo donde está el cursor: sigue su estilo, como en Word)
        TextSpan? span = block.Spans.FirstOrDefault(sp => prefix >= sp.Start && oldEnd <= sp.Start + sp.Length &&
                                                          (oldEnd > prefix || prefix > sp.Start || sp.Start == 0));
        if (span is null) return false;
        if (!span.Horizontal) return false;

        // Letras disponibles en esa fuente (si falta alguna, la fuente incrustada no podría escribirla)
        var chars = block.CharsByFont.GetValueOrDefault(span.FontName);
        if (chars is null || inserted.Any(c => c != ' ' && !chars.Contains(c))) return false;
        if (inserted.Contains(' ') && !chars.Contains(' ')) return false;

        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            IntPtr textPage = FPDFText_LoadPage(page);
            try
            {
                IntPtr obj = FPDFPage_GetObject(page, span.ObjectIndex);
                if (obj == IntPtr.Zero || FPDFPageObj_GetType(obj) != FPDF_PAGEOBJ_TEXT) return false;
                string current = ReadText(obj, textPage);
                string piece = oldText.Substring(span.Start, span.Length);
                int at = current.IndexOf(piece, StringComparison.Ordinal);
                if (at < 0) return false;
                int from = at + (prefix - span.Start), to = at + (oldEnd - span.Start);
                string replaced = current[..from] + inserted + current[to..];

                FPDFPageObj_GetBounds(obj, out float l0, out _, out float r0, out _);
                // Los que van detrás en la misma línea (se guardan antes: borrar un objeto cambia los índices)
                var followers = block.Spans
                    .Where(sp => sp.Line == span.Line && sp.Start > span.Start && sp.ObjectIndex != span.ObjectIndex)
                    .Select(sp => sp.ObjectIndex).Distinct()
                    .Select(i => FPDFPage_GetObject(page, i)).Where(o => o != IntPtr.Zero).ToList();
                if (replaced.Trim().Length == 0)
                {
                    FPDFPage_RemoveObject(page, obj);
                    FPDFPageObj_Destroy(obj);
                }
                else if (FPDFText_SetText(obj, replaced) == 0) return false;

                // Lo que va detrás en la misma línea se corre lo que haya crecido o encogido el trozo
                float r1 = l0;
                if (replaced.Trim().Length > 0) FPDFPageObj_GetBounds(obj, out _, out _, out r1, out _);
                double delta = r1 - r0;
                if (Math.Abs(delta) > 0.01)
                {
                    foreach (IntPtr o in followers) FPDFPageObj_Transform(o, 1, 0, 0, 1, delta, 0);
                }
                FPDFPage_GenerateContent(page);
                Touch();
                return true;
            }
            finally
            {
                if (textPage != IntPtr.Zero) FPDFText_ClosePage(textPage);
                FPDF_ClosePage(page);
            }
        }
    }
}
