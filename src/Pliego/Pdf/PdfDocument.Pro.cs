using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using static Pliego.Pdf.PdfiumNative;

namespace Pliego.Pdf;

/// <summary>Resultado de tachar una zona: qué se ha borrado de verdad del PDF.</summary>
public sealed record RedactionResult(int Characters, int Images, int Drawings, int Annotations, int Groups);

/// <summary>Una palabra reconocida por OCR: texto y caja en la página mostrada (de 0 a 1).</summary>
/// <summary>
/// Palabra reconocida. Box: su recuadro en la página (normalizado, como se ve en pantalla). Quarter: cuántos cuartos de
/// vuelta (a la derecha) hubo que girar la imagen para leerla; 0 si el texto está derecho.
/// </summary>
public sealed record OcrWord(string Text, Rect Box, int Quarter = 0);

/// <summary>
/// Herramientas "Pro" como las de Acrobat: tachar de forma definitiva, añadir la capa de texto del OCR y leer el
/// texto de una página para comparar documentos.
/// </summary>
public sealed partial class PdfDocument
{
    [DllImport("pdfium.dll")] private static extern IntPtr FPDFText_GetTextObject(IntPtr textPage, int index);
    [DllImport("pdfium.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FPDFText_GetCharOrigin(IntPtr textPage, int index, out double x, out double y);
    [DllImport("pdfium.dll")] private static extern int FPDFText_GetText(IntPtr textPage, int start, int count, [Out] ushort[] buffer);

    private const int PageObjText = 1, PageObjPath = 2, PageObjImage = 3, PageObjForm = 5;

    /// <summary>
    /// Tacha una zona de forma definitiva (como «Redactar» en Acrobat): borra del PDF el texto que hay debajo
    /// (letra a letra: lo de fuera se conserva), pinta de negro esa parte de las imágenes, quita los dibujos y los
    /// comentarios que caen dentro y pone un recuadro negro encima. Lo borrado ya no se puede copiar ni buscar.
    /// </summary>
    public RedactionResult Redact(int pageIndex, Rect area)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                var a = MapToPage(page, area.Left, area.Top);
                var b = MapToPage(page, area.Right, area.Bottom);
                double left = Math.Min(a.X, b.X), right = Math.Max(a.X, b.X), bottom = Math.Min(a.Y, b.Y), top = Math.Max(a.Y, b.Y);
                bool Inside(double x, double y) => x >= left && x <= right && y >= bottom && y <= top;
                bool Overlaps(float l, float bt, float r, float t) => l < right && r > left && bt < top && t > bottom;

                var topLevel = new HashSet<IntPtr>();
                for (int i = 0, n = FPDFPage_CountObjects(page); i < n; i++) topLevel.Add(FPDFPage_GetObject(page, i));

                // 1) Letras: a qué objeto pertenece cada una y si cae dentro
                var letters = new Dictionary<IntPtr, List<(string Text, bool Hit, double X, double Y)>>();
                IntPtr textPage = FPDFText_LoadPage(page);
                if (textPage != IntPtr.Zero)
                {
                    try
                    {
                        for (int i = 0, n = FPDFText_CountChars(textPage); i < n; i++)
                        {
                            IntPtr obj = FPDFText_GetTextObject(textPage, i);
                            if (obj == IntPtr.Zero) continue;
                            uint code = FPDFText_GetUnicode(textPage, i);
                            string text = code is > 0 and < 0x110000 and not (>= 0xD800 and <= 0xDFFF) ? char.ConvertFromUtf32((int)code) : "";
                            FPDFText_GetCharBox(textPage, i, out double l, out double r, out double bt, out double t);
                            bool hit = Inside((l + r) / 2, (bt + t) / 2);
                            FPDFText_GetCharOrigin(textPage, i, out double ox, out double oy);
                            if (!letters.TryGetValue(obj, out var list)) letters[obj] = list = new();
                            list.Add((text, hit, ox, oy));
                        }
                    }
                    finally
                    {
                        FPDFText_ClosePage(textPage);
                    }
                }

                int characters = 0, images = 0, drawings = 0, groups = 0, annotations = 0;
                bool nestedText = false;
                foreach (var (obj, list) in letters)
                {
                    int hits = list.Count(c => c.Hit);
                    if (hits == 0) continue;
                    characters += hits;
                    if (!topLevel.Contains(obj))
                    {
                        nestedText = true; // texto dentro de un grupo (Form XObject): se quita el grupo entero
                        continue;
                    }
                    // Se rehacen los trozos de fuera de la zona, cada uno desde su propia posición
                    int start = 0;
                    while (start < list.Count)
                    {
                        if (list[start].Hit)
                        {
                            start++;
                            continue;
                        }
                        int end = start;
                        var run = new StringBuilder();
                        while (end < list.Count && !list[end].Hit) run.Append(list[end++].Text);
                        if (run.ToString().Trim().Length > 0)
                        {
                            IntPtr piece = CloneTextAt(obj, run.ToString(), list[start].X, list[start].Y);
                            if (piece != IntPtr.Zero) FPDFPage_InsertObject(page, piece);
                        }
                        start = end;
                    }
                    FPDFPage_RemoveObject(page, obj);
                    FPDFPageObj_Destroy(obj);
                    topLevel.Remove(obj);
                }

                // 2) Imágenes, dibujos y grupos
                foreach (IntPtr obj in topLevel.ToList())
                {
                    if (FPDFPageObj_GetBounds(obj, out float l, out float bt, out float r, out float t) == 0 || !Overlaps(l, bt, r, t)) continue;
                    int type = FPDFPageObj_GetType(obj);
                    bool remove = false;
                    if (type == PageObjImage)
                    {
                        images++;
                        remove = !BlackOutImage(obj, left, bottom, right, top);
                    }
                    else if (type == PageObjPath && l >= left - 0.5 && r <= right + 0.5 && bt >= bottom - 0.5 && t <= top + 0.5)
                    {
                        drawings++;
                        remove = true;
                    }
                    else if (type == PageObjForm && nestedText)
                    {
                        groups++;
                        remove = true;
                    }
                    else if (type == PageObjText)
                    {
                        // texto sin letras reconocibles (p. ej. tipografías raras) que toca la zona: fuera
                        remove = true;
                    }
                    if (remove)
                    {
                        FPDFPage_RemoveObject(page, obj);
                        FPDFPageObj_Destroy(obj);
                    }
                }

                // 3) Comentarios y campos de formulario que tocan la zona
                for (int i = FPDFPage_GetAnnotCount(page) - 1; i >= 0; i--)
                {
                    IntPtr annot = FPDFPage_GetAnnot(page, i);
                    if (annot == IntPtr.Zero) continue;
                    bool overlaps = FPDFAnnot_GetRect(annot, out var rect) &&
                                    Overlaps(Math.Min(rect.Left, rect.Right), Math.Min(rect.Bottom, rect.Top),
                                        Math.Max(rect.Left, rect.Right), Math.Max(rect.Bottom, rect.Top));
                    FPDFPage_CloseAnnot(annot);
                    if (overlaps && FPDFPage_RemoveAnnot(page, i)) annotations++;
                }

                // 4) Recuadro negro
                IntPtr box = FPDFPageObj_CreateNewPath((float)left, (float)bottom);
                FPDFPath_LineTo(box, (float)right, (float)bottom);
                FPDFPath_LineTo(box, (float)right, (float)top);
                FPDFPath_LineTo(box, (float)left, (float)top);
                FPDFPath_Close(box);
                FPDFPageObj_SetFillColor(box, 0, 0, 0, 255);
                FPDFPath_SetDrawMode(box, 1, false);
                FPDFPage_InsertObject(page, box);

                FPDFPage_GenerateContent(page);
                Touch();
                return new RedactionResult(characters, images, drawings, annotations, groups);
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Copia el estilo de un texto (fuente, tamaño, color, giro) con otro contenido en otra posición.</summary>
    private IntPtr CloneTextAt(IntPtr source, string text, double x, double y)
    {
        IntPtr font = FPDFTextObj_GetFont(source);
        if (font == IntPtr.Zero || FPDFTextObj_GetFontSize(source, out float size) == 0) return IntPtr.Zero;
        IntPtr copy = FPDFPageObj_CreateTextObj(_doc, font, size);
        if (copy == IntPtr.Zero) return IntPtr.Zero;
        if (FPDFText_SetText(copy, text) == 0)
        {
            FPDFPageObj_Destroy(copy);
            return IntPtr.Zero;
        }
        if (FPDFPageObj_GetFillColor(source, out uint r, out uint g, out uint b, out uint a) != 0)
            FPDFPageObj_SetFillColor(copy, r, g, b, a);
        int mode = FPDFTextObj_GetTextRenderMode(source);
        if (mode >= 0) FPDFTextObj_SetTextRenderMode(copy, mode);
        if (FPDFPageObj_GetMatrix(source, out var matrix) == 0) matrix = new FS_MATRIX { A = 1, D = 1 };
        matrix.E = (float)x;
        matrix.F = (float)y;
        FPDFPageObj_SetMatrix(copy, ref matrix);
        return copy;
    }

    /// <summary>Pinta de negro los píxeles de la imagen que caen dentro de la zona (solo imágenes sin girar).</summary>
    private static bool BlackOutImage(IntPtr obj, double left, double bottom, double right, double top)
    {
        if (FPDFPageObj_GetMatrix(obj, out var m) == 0 || Math.Abs(m.B) > 1e-3 || Math.Abs(m.C) > 1e-3 ||
            Math.Abs(m.A) < 1e-6 || Math.Abs(m.D) < 1e-6) return false;
        IntPtr bitmap = FPDFImageObj_GetBitmap(obj);
        if (bitmap == IntPtr.Zero) return false;
        try
        {
            int w = FPDFBitmap_GetWidth(bitmap), h = FPDFBitmap_GetHeight(bitmap), stride = FPDFBitmap_GetStride(bitmap);
            int bpp = FPDFBitmap_GetFormat(bitmap) switch { 1 => 1, 2 => 3, 3 => 4, 4 => 4, _ => 0 };
            if (bpp == 0 || w <= 0 || h <= 0) return false;
            // La imagen ocupa [E, E+A] x [F, F+D]; la fila 0 es la de arriba
            double x0 = Math.Min(m.E, m.E + m.A), x1 = Math.Max(m.E, m.E + m.A);
            double y0 = Math.Min(m.F, m.F + m.D), y1 = Math.Max(m.F, m.F + m.D);
            int u0 = (int)Math.Floor((Math.Max(left, x0) - x0) / (x1 - x0) * w);
            int u1 = (int)Math.Ceiling((Math.Min(right, x1) - x0) / (x1 - x0) * w);
            int v0 = (int)Math.Floor((y1 - Math.Min(top, y1)) / (y1 - y0) * h);
            int v1 = (int)Math.Ceiling((y1 - Math.Max(bottom, y0)) / (y1 - y0) * h);
            if (m.A < 0) (u0, u1) = (w - u1, w - u0);
            if (m.D < 0) (v0, v1) = (h - v1, h - v0);
            u0 = Math.Clamp(u0, 0, w);
            u1 = Math.Clamp(u1, 0, w);
            v0 = Math.Clamp(v0, 0, h);
            v1 = Math.Clamp(v1, 0, h);
            IntPtr buffer = FPDFBitmap_GetBuffer(bitmap);
            var row = new byte[stride];
            for (int v = v0; v < v1; v++)
            {
                Marshal.Copy(buffer + v * stride, row, 0, stride);
                for (int u = u0; u < u1; u++)
                {
                    int p = u * bpp;
                    for (int k = 0; k < bpp; k++) row[p + k] = 0;
                    if (bpp == 4) row[p + 3] = 255;
                }
                Marshal.Copy(row, 0, buffer + v * stride, stride);
            }
            return FPDFImageObj_SetBitmap(IntPtr.Zero, 0, obj, bitmap) != 0;
        }
        finally
        {
            FPDFBitmap_Destroy(bitmap);
        }
    }

    /// <summary>
    /// Añade la capa de texto invisible del OCR (como Acrobat en un escaneo): no cambia cómo se ve la página, pero
    /// el texto se puede buscar, seleccionar y copiar. Devuelve cuántas palabras se han puesto.
    /// </summary>
    public int AddInvisibleText(int pageIndex, IReadOnlyList<OcrWord> words)
    {
        if (words.Count == 0) return 0;
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                IntPtr font = FPDFText_LoadStandardFont(_doc, "Helvetica");
                if (font == IntPtr.Zero) return 0;
                int added = 0;
                foreach (var word in words)
                {
                    if (string.IsNullOrWhiteSpace(word.Text)) continue;
                    // Esquinas de la palabra según el sentido de lectura (abajo-izquierda, abajo-derecha, arriba-izquierda)
                    var (L, T, R, B) = (word.Box.Left, word.Box.Top, word.Box.Right, word.Box.Bottom);
                    var (p0, p1, p2) = (word.Quarter & 3) switch
                    {
                        1 => (new Point(R, B), new Point(R, T), new Point(L, B)),
                        2 => (new Point(R, T), new Point(L, T), new Point(R, B)),
                        3 => (new Point(L, T), new Point(L, B), new Point(R, T)),
                        _ => (new Point(L, B), new Point(R, B), new Point(L, T)),
                    };
                    var bl = MapToPage(page, p0.X, p0.Y);
                    var br = MapToPage(page, p1.X, p1.Y);
                    var tl = MapToPage(page, p2.X, p2.Y);
                    Vector across = br - bl, up = tl - bl;
                    double width = across.Length, height = up.Length;
                    if (width < 0.5 || height < 0.5) continue;
                    float size = (float)(height * 0.86);
                    IntPtr obj = FPDFPageObj_CreateTextObj(_doc, font, size);
                    if (obj == IntPtr.Zero) continue;
                    if (FPDFText_SetText(obj, word.Text) == 0 ||
                        FPDFPageObj_GetBounds(obj, out float l, out float b, out float r, out float t) == 0 || r - l < 0.01)
                    {
                        FPDFPageObj_Destroy(obj);
                        continue;
                    }
                    // Las letras invisibles ocupan exactamente el recuadro de la palabra en la imagen: así, al buscar o
                    // seleccionar, el resaltado cae justo encima de la palabra (también en escaneos girados)
                    double stretch = width / (r - l);
                    double lift = t - b > 0.01 ? height / (t - b) : 1;
                    var x = Normalize(across);
                    var y = Normalize(up);
                    var origin = t - b > 0.01
                        ? bl - x * (l * stretch) - y * (b * lift)
                        : bl + y * (height * 0.2);
                    var matrix = new FS_MATRIX
                    {
                        A = (float)(x.X * stretch), B = (float)(x.Y * stretch),
                        C = (float)(y.X * lift), D = (float)(y.Y * lift),
                        E = (float)origin.X, F = (float)origin.Y
                    };
                    FPDFPageObj_SetMatrix(obj, ref matrix);
                    FPDFTextObj_SetTextRenderMode(obj, 3); // invisible
                    FPDFPage_InsertObject(page, obj);
                    added++;
                }
                if (added > 0)
                {
                    FPDFPage_GenerateContent(page);
                    Touch();
                }
                return added;
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Texto de una página, en orden de lectura (para comparar documentos o saber si es un escaneo).</summary>
    public string GetPageText(int pageIndex)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                IntPtr textPage = FPDFText_LoadPage(page);
                if (textPage == IntPtr.Zero) return "";
                try
                {
                    int count = FPDFText_CountChars(textPage);
                    if (count <= 0) return "";
                    var buffer = new ushort[count + 1];
                    int written = FPDFText_GetText(textPage, 0, count, buffer);
                    var chars = new char[Math.Max(0, written - 1)];
                    for (int i = 0; i < chars.Length; i++) chars[i] = (char)buffer[i];
                    return new string(chars);
                }
                finally
                {
                    FPDFText_ClosePage(textPage);
                }
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>El documento tal como quedaría guardado, pero sin contraseña (para volver a cifrarlo con otra).</summary>
    public byte[] SaveToBytesWithoutSecurity()
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            using var memory = new MemoryStream();
            Exception? writeError = null;
            WriteBlockCallback callback = (_, data, size) =>
            {
                try
                {
                    if (size == 0) return 1;
                    var chunk = new byte[size];
                    Marshal.Copy(data, chunk, 0, (int)size);
                    memory.Write(chunk, 0, chunk.Length);
                    return 1;
                }
                catch (Exception ex)
                {
                    writeError = ex;
                    return 0;
                }
            };
            var writer = new FPDF_FILEWRITE { Version = 1, WriteBlock = Marshal.GetFunctionPointerForDelegate(callback) };
            const uint removeSecurity = 3;
            bool ok = FPDF_SaveAsCopy(_doc, ref writer, removeSecurity) != 0 && writeError is null;
            GC.KeepAlive(callback);
            if (!ok) throw new IOException("No se pudo generar el PDF.", writeError);
            return memory.ToArray();
        }
    }
}
