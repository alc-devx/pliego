using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static Pliego.Pdf.PdfiumNative;

namespace Pliego.Pdf;

/// <summary>Error al abrir un PDF, con el código que devuelve PDFium.</summary>
public sealed class PdfOpenException : Exception
{
    public uint ErrorCode { get; }
    public bool IsPasswordError => ErrorCode == FPDF_ERR_PASSWORD;

    public PdfOpenException(uint code) : base(Describe(code)) => ErrorCode = code;

    private static string Describe(uint code) => code switch
    {
        FPDF_ERR_FILE => "No se pudo leer el archivo.",
        FPDF_ERR_FORMAT => "El archivo no es un PDF válido o está dañado.",
        FPDF_ERR_PASSWORD => "El PDF está protegido con contraseña o la contraseña no es correcta.",
        FPDF_ERR_SECURITY => "El PDF usa un sistema de seguridad no compatible.",
        _ => $"No se pudo abrir el PDF (código {code})."
    };
}

/// <summary>Un resultado de búsqueda. Los rectángulos van normalizados (0..1) respecto a la página mostrada.</summary>
public sealed record SearchHit(int PageIndex, IReadOnlyList<Rect> Rects);

/// <summary>
/// Documento PDF abierto en memoria. Todas las operaciones de PDFium pasan por un
/// único lock global, porque PDFium no es seguro entre hilos.
/// El archivo se carga entero en memoria: así se puede guardar encima del original.
/// </summary>
public sealed partial class PdfDocument : IDisposable
{
    private static readonly object Sync = new();
    private static bool s_libraryReady;

    private const int NormSize = 10000; // resolución para normalizar coordenadas de búsqueda

    private IntPtr _doc;
    private IntPtr _buffer;
    private IntPtr _formInfo;   // FPDF_FORMFILLINFO (todo a cero salvo la versión)
    private IntPtr _form;       // entorno de formularios de PDFium

    public string? FilePath { get; private set; }
    public bool IsModified { get; private set; }

    /// <summary>Bytes exactos del archivo tal como se abrió o se guardó por última vez (null si es nuevo).</summary>
    public byte[]? OriginalBytes { get; private set; }

    /// <summary>Contraseña con la que se abrió (para reabrir instantáneas de deshacer).</summary>
    public string? Password { get; private set; }

    /// <summary>Cambia con cada modificación del contenido (sirve para invalidar cachés).</summary>
    public int EditVersion { get; private set; }

    private void Touch()
    {
        IsModified = true;
        EditVersion++;
    }
    public string DisplayName => FilePath is null ? "Sin título.pdf" : Path.GetFileName(FilePath);

    private PdfDocument(IntPtr doc, IntPtr buffer, string? path)
    {
        _doc = doc;
        _buffer = buffer;
        FilePath = path;
        InitForms();
    }

    // Sin entorno de formularios, PDFium no dibuja los campos (valores de formularios,
    // sellos de firma...). Se crea con todas las devoluciones de llamada a null (versión 1).
    private void InitForms()
    {
        try
        {
            const int size = 64 * 8;
            _formInfo = Marshal.AllocHGlobal(size);
            for (int i = 0; i < size; i += 8) Marshal.WriteInt64(_formInfo, i, 0);
            Marshal.WriteInt32(_formInfo, 0, 1); // version = 1
            _form = FPDFDOC_InitFormFillEnvironment(_doc, _formInfo);
        }
        catch (EntryPointNotFoundException)
        {
            _form = IntPtr.Zero;
        }
    }

    // Llamar siempre dentro del lock
    private static void EnsureLibrary()
    {
        if (s_libraryReady) return;
        FPDF_InitLibrary();
        s_libraryReady = true;
    }

    public static PdfDocument Open(string path, string? password = null)
    {
        byte[] bytes = File.ReadAllBytes(path);
        // Recursos compartidos entre páginas: se separan antes de editar (ver PdfResourceUnsharer)
        byte[] working = bytes;
        if (password is null)
        {
            try { working = Low.PdfResourceUnsharer.Unshare(bytes) ?? bytes; }
            catch (Exception ex) { Logger.Info("No se separaron los recursos de las páginas: " + ex.Message); }
        }
        var doc = OpenBytes(working, password, Path.GetFullPath(path));
        doc.OriginalBytes = bytes;
        return doc;
    }

    /// <summary>Reabre una instantánea (deshacer) conservando ruta, original y contraseña.</summary>
    public static PdfDocument FromSnapshot(byte[] snapshot, PdfDocument template)
    {
        var doc = OpenBytes(snapshot, template.Password, template.FilePath);
        doc.OriginalBytes = template.OriginalBytes;
        doc.IsModified = true;
        return doc;
    }

    private static PdfDocument OpenBytes(byte[] bytes, string? password, string? path)
    {
        if (bytes.Length == 0) throw new PdfOpenException(FPDF_ERR_FORMAT);

        IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, buffer, bytes.Length);

        lock (Sync)
        {
            EnsureLibrary();
            IntPtr doc = FPDF_LoadMemDocument64(buffer, (nuint)bytes.Length, password);
            if (doc == IntPtr.Zero)
            {
                uint error = FPDF_GetLastError();
                Marshal.FreeHGlobal(buffer);
                throw new PdfOpenException(error);
            }
            return new PdfDocument(doc, buffer, path) { Password = password };
        }
    }

    /// <summary>Lo que el autor de un PDF protegido permite hacer (sin la contraseña de propietario).</summary>
    public sealed record DocPermissions(bool Print, bool Modify, bool Copy, bool Annotate, bool FillForms)
    {
        public bool Restricted => !(Print && Modify && Copy && Annotate && FillForms);
    }

    public DocPermissions Permissions
    {
        get
        {
            lock (Sync)
            {
                ThrowIfDisposed();
                // Sin cifrar no hay restricciones (y un documento nuevo, sin leer de archivo, daría 0: «nada permitido»)
                if (FPDF_GetSecurityHandlerRevision(_doc) < 0) return new DocPermissions(true, true, true, true, true);
                uint p = FPDF_GetDocPermissions(_doc);
                return new DocPermissions(Print: (p & 4) != 0, Modify: (p & 8) != 0, Copy: (p & 16) != 0,
                    Annotate: (p & 32) != 0, FillForms: (p & 256) != 0 || (p & 32) != 0);
            }
        }
    }

    public static PdfDocument CreateEmpty()
    {
        lock (Sync)
        {
            EnsureLibrary();
            IntPtr doc = FPDF_CreateNewDocument();
            if (doc == IntPtr.Zero) throw new InvalidOperationException("No se pudo crear un documento nuevo.");
            return new PdfDocument(doc, IntPtr.Zero, null) { IsModified = true };
        }
    }

    public int PageCount
    {
        get
        {
            lock (Sync)
            {
                ThrowIfDisposed();
                return FPDF_GetPageCount(_doc);
            }
        }
    }

    /// <summary>Tamaño de la página en puntos (1/72 de pulgada), ya con el giro aplicado.</summary>
    public Size GetPageSize(int index)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            if (FPDF_GetPageSizeByIndex(_doc, index, out double w, out double h) == 0 || w <= 0 || h <= 0)
                return new Size(595, 842);
            return new Size(w, h);
        }
    }

    /// <summary>Renderiza una página a un bitmap del tamaño indicado (píxeles). Devuelve un bitmap congelado.</summary>
    public BitmapSource? RenderPage(int index, int pixelWidth, int pixelHeight)
    {
        if (pixelWidth < 1 || pixelHeight < 1) return null;

        lock (Sync)
        {
            if (_doc == IntPtr.Zero) return null;
            if (index < 0 || index >= FPDF_GetPageCount(_doc)) return null;

            IntPtr page = FPDF_LoadPage(_doc, index);
            if (page == IntPtr.Zero) return null;
            if (_form != IntPtr.Zero) FORM_OnAfterLoadPage(page, _form);

            IntPtr bitmap = FPDFBitmap_Create(pixelWidth, pixelHeight, 0);
            if (bitmap == IntPtr.Zero)
            {
                if (_form != IntPtr.Zero) FORM_OnBeforeClosePage(page, _form);
                FPDF_ClosePage(page);
                return null;
            }

            try
            {
                FPDFBitmap_FillRect(bitmap, 0, 0, pixelWidth, pixelHeight, 0xFFFFFFFF);
                FPDF_RenderPageBitmap(bitmap, page, 0, 0, pixelWidth, pixelHeight, 0,
                    FPDF_ANNOT | FPDF_LCD_TEXT);
                if (_form != IntPtr.Zero)
                    FPDF_FFLDraw(_form, bitmap, page, 0, 0, pixelWidth, pixelHeight, 0, FPDF_ANNOT | FPDF_LCD_TEXT);

                IntPtr data = FPDFBitmap_GetBuffer(bitmap);
                int stride = FPDFBitmap_GetStride(bitmap);
                var source = BitmapSource.Create(pixelWidth, pixelHeight, 96, 96, PixelFormats.Bgr32,
                    null, data, stride * pixelHeight, stride);
                source.Freeze();
                return source;
            }
            finally
            {
                FPDFBitmap_Destroy(bitmap);
                if (_form != IntPtr.Zero) FORM_OnBeforeClosePage(page, _form);
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Busca un texto en todo el documento.</summary>
    public List<SearchHit> Search(string text, bool matchCase, CancellationToken cancellation)
    {
        var hits = new List<SearchHit>();
        if (string.IsNullOrEmpty(text)) return hits;

        int count = PageCount;
        for (int i = 0; i < count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            lock (Sync)
            {
                if (_doc == IntPtr.Zero) break;
                IntPtr page = FPDF_LoadPage(_doc, i);
                if (page == IntPtr.Zero) continue;
                IntPtr textPage = FPDFText_LoadPage(page);
                if (textPage == IntPtr.Zero)
                {
                    FPDF_ClosePage(page);
                    continue;
                }

                IntPtr find = FPDFText_FindStart(textPage, text, matchCase ? FPDF_MATCHCASE : 0u, 0);
                if (find != IntPtr.Zero)
                {
                    while (FPDFText_FindNext(find) != 0)
                    {
                        int start = FPDFText_GetSchResultIndex(find);
                        int length = FPDFText_GetSchCount(find);
                        int rectCount = FPDFText_CountRects(textPage, start, length);
                        var rects = new List<Rect>(rectCount);
                        for (int r = 0; r < rectCount; r++)
                        {
                            if (FPDFText_GetRect(textPage, r, out double left, out double top,
                                    out double right, out double bottom) == 0)
                                continue;

                            FPDF_PageToDevice(page, 0, 0, NormSize, NormSize, 0, left, top, out int x1, out int y1);
                            FPDF_PageToDevice(page, 0, 0, NormSize, NormSize, 0, right, bottom, out int x2, out int y2);
                            double x = Math.Min(x1, x2) / (double)NormSize;
                            double y = Math.Min(y1, y2) / (double)NormSize;
                            double w = Math.Abs(x2 - x1) / (double)NormSize;
                            double h = Math.Abs(y2 - y1) / (double)NormSize;
                            if (w > 0 && h > 0) rects.Add(new Rect(x, y, w, h));
                        }
                        if (rects.Count > 0) hits.Add(new SearchHit(i, rects));
                    }
                    FPDFText_FindClose(find);
                }

                FPDFText_ClosePage(textPage);
                FPDF_ClosePage(page);
            }
        }
        return hits;
    }

    /// <summary>Gira páginas en múltiplos de 90° (positivo = horario).</summary>
    public void RotatePages(IEnumerable<int> indices, int quarterTurns)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            foreach (int index in indices.Distinct())
            {
                IntPtr page = FPDF_LoadPage(_doc, index);
                if (page == IntPtr.Zero) continue;
                int rotation = FPDFPage_GetRotation(page);
                FPDFPage_SetRotation(page, ((rotation + quarterTurns) % 4 + 4) % 4);
                FPDF_ClosePage(page);
            }
            Touch();
        }
    }

    public void DeletePages(IEnumerable<int> indices)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            foreach (int index in indices.Distinct().OrderByDescending(i => i))
                FPDFPage_Delete(_doc, index);
            Touch();
        }
    }

    /// <summary>Mueve las páginas indicadas para que empiecen en <paramref name="destIndex"/>.</summary>
    public bool MovePages(int[] indices, int destIndex)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            bool ok = FPDF_MovePages(_doc, indices, (uint)indices.Length, destIndex) != 0;
            if (ok) Touch();
            return ok;
        }
    }

    /// <summary>
    /// Inserta todas las páginas de otro PDF en la posición indicada. Devuelve cuántas.
    /// IMPORTANTE: después hay que llamar a <see cref="CompleteImports"/> antes de dibujar nada (ver allí).
    /// </summary>
    public int InsertDocument(string path, int insertIndex, string? password)
    {
        using var other = Open(path, password);
        // Copiar las páginas a otro documento las dejaría sin protección: si su autor no permite copiar ni modificar, no
        if (other.Permissions is { Restricted: true } rights && (!rights.Copy || !rights.Modify))
            throw new InvalidOperationException($"El autor de «{Path.GetFileName(path)}» no permite copiar ni modificar su contenido, " +
                                                "así que sus páginas no se pueden pasar a otro documento.");
        lock (Sync)
        {
            ThrowIfDisposed();
            int count = FPDF_GetPageCount(other._doc);
            if (FPDF_ImportPages(_doc, other._doc, null, insertIndex) == 0)
                throw new InvalidOperationException($"No se pudieron importar las páginas de «{Path.GetFileName(path)}».");
            for (int i = 0; i < _pendingImports.Count; i++)
                if (_pendingImports[i].PageOffset >= insertIndex)
                    _pendingImports[i] = _pendingImports[i] with { PageOffset = _pendingImports[i].PageOffset + count };
            _pendingImports.Add(new Low.ImportedPdf(other.OriginalBytes ?? Array.Empty<byte>(), insertIndex, count,
                Path.GetFileNameWithoutExtension(path)));
            Touch();
            return count;
        }
    }

    private readonly List<Low.ImportedPdf> _pendingImports = new();

    /// <summary>
    /// Termina de insertar PDF: PDFium copia las páginas pero deja sueltos sus campos de formulario (y se cae al
    /// dibujarlos), sin destino los enlaces internos y sin marcadores. Se reconstruyen (ver PdfImportFixer) y se
    /// devuelve el documento nuevo que sustituye a este, o null si no hacía falta. Si no se puede reconstruir, los
    /// campos se funden en la página (se ven igual, pero ya no se rellenan) para que nunca se caiga.
    /// </summary>
    public PdfDocument? CompleteImports(bool bookmarks)
    {
        List<Low.ImportedPdf> sources;
        lock (Sync)
        {
            ThrowIfDisposed();
            if (_pendingImports.Count == 0) return null;
            sources = _pendingImports.ToList();
            _pendingImports.Clear();
        }
        byte[]? result;
        try
        {
            result = Low.PdfImportFixer.Fix(SaveToBytes(), sources, bookmarks);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "No se pudieron reconstruir los campos, enlaces y marcadores de los PDF insertados");
            result = FlattenImportedPages(sources) ? SaveToBytes() : null;
        }
        if (result is null) return null;
        var doc = OpenBytes(result, Password, FilePath);
        doc.OriginalBytes = OriginalBytes;
        doc.IsModified = true;
        return doc;
    }

    private bool FlattenImportedPages(IEnumerable<Low.ImportedPdf> sources)
    {
        bool any = false;
        lock (Sync)
        {
            ThrowIfDisposed();
            int total = FPDF_GetPageCount(_doc);
            foreach (var source in sources)
                for (int i = source.PageOffset; i < source.PageOffset + source.PageCount && i < total; i++)
                {
                    IntPtr page = FPDF_LoadPage(_doc, i);
                    if (page == IntPtr.Zero) continue;
                    try
                    {
                        any |= FPDFPage_Flatten(page, 0) == 1;
                    }
                    finally
                    {
                        FPDF_ClosePage(page);
                    }
                }
        }
        return any;
    }

    /// <summary>Guarda las páginas indicadas en un PDF nuevo.</summary>
    public void ExtractPages(IReadOnlyList<int> indices, string outputPath)
    {
        if (indices.Count == 0) throw new ArgumentException("No hay páginas que extraer.");
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr target = FPDF_CreateNewDocument();
            try
            {
                string range = string.Join(",", indices.Select(i => (i + 1).ToString(CultureInfo.InvariantCulture)));
                if (FPDF_ImportPages(target, _doc, range, 0) == 0)
                    throw new InvalidOperationException("No se pudieron copiar las páginas.");
                SaveHandle(target, outputPath);
            }
            finally
            {
                FPDF_CloseDocument(target);
            }
        }
    }

    /// <summary>Inserta imágenes ya preparadas, una por página.</summary>
    public void InsertImages(IReadOnlyList<PreparedImage> images, int insertIndex)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            int index = insertIndex;
            foreach (var image in images)
            {
                InsertImagePage(image, index);
                index++;
                Touch();
            }
        }
    }

    private void InsertImagePage(PreparedImage image, int index)
    {
        IntPtr page = FPDFPage_New(_doc, index, image.PageWidth, image.PageHeight);
        if (page == IntPtr.Zero) throw new InvalidOperationException("No se pudo crear la página.");

        try
        {
            IntPtr imageObject = FPDFPageObj_NewImageObj(_doc);
            if (imageObject == IntPtr.Zero) throw new InvalidOperationException("No se pudo crear la imagen.");

            bool loaded = false;
            if (image.Jpeg is { } jpeg) loaded = LoadJpeg(imageObject, jpeg);

            if (!loaded)
            {
                var pixels = image.Pixels ?? ImageImport.DecodeToPixels(image.Jpeg!);
                loaded = LoadPixels(imageObject, pixels);
            }

            if (!loaded)
            {
                FPDFPageObj_Destroy(imageObject);
                throw new InvalidOperationException("No se pudo incrustar la imagen en el PDF.");
            }

            FPDFImageObj_SetMatrix(imageObject, image.DrawWidth, 0, 0, image.DrawHeight, image.OffsetX, image.OffsetY);
            FPDFPage_InsertObject(page, imageObject);
            FPDFPage_GenerateContent(page);
        }
        finally
        {
            FPDF_ClosePage(page);
        }
    }

    private static bool LoadJpeg(IntPtr imageObject, byte[] jpeg)
    {
        GetBlockCallback callback = (_, position, buffer, size) =>
        {
            if ((long)position + size > jpeg.Length) return 0;
            Marshal.Copy(jpeg, (int)position, buffer, (int)size);
            return 1;
        };
        var access = new FPDF_FILEACCESS
        {
            FileLength = (uint)jpeg.Length,
            GetBlock = Marshal.GetFunctionPointerForDelegate(callback),
            Param = IntPtr.Zero
        };
        bool ok = FPDFImageObj_LoadJpegFileInline(IntPtr.Zero, 0, imageObject, ref access) != 0;
        GC.KeepAlive(callback);
        return ok;
    }

    private static bool LoadPixels(IntPtr imageObject, PixelData pixels)
    {
        var handle = GCHandle.Alloc(pixels.Data, GCHandleType.Pinned);
        IntPtr bitmap = IntPtr.Zero;
        try
        {
            bitmap = FPDFBitmap_CreateEx(pixels.Width, pixels.Height, pixels.HasAlpha ? FPDFBitmap_BGRA : FPDFBitmap_BGRx,
                handle.AddrOfPinnedObject(), pixels.Stride);
            if (bitmap == IntPtr.Zero) return false;
            return FPDFImageObj_SetBitmap(IntPtr.Zero, 0, imageObject, bitmap) != 0;
        }
        finally
        {
            if (bitmap != IntPtr.Zero) FPDFBitmap_Destroy(bitmap);
            handle.Free();
        }
    }

    /// <summary>Guarda el documento completo en la ruta indicada (puede ser el propio original).</summary>
    public void Save(string path)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            SaveHandle(_doc, path);
            RepairFonts(Path.GetFullPath(path), OriginalBytes);
            FilePath = Path.GetFullPath(path);
            IsModified = false;
            OriginalBytes = File.ReadAllBytes(FilePath);
        }
    }

    /// <summary>Ver PdfResourceCheck.Repair: fuentes que PDFium quita de los recursos aunque el contenido las nombre.</summary>
    private static void RepairFonts(string path, byte[]? original)
    {
        try
        {
            byte[] saved = File.ReadAllBytes(path);
            byte[]? repaired = Low.PdfResourceCheck.Repair(saved, original);
            if (repaired is null) return;
            string temp = path + ".fuentes.tmp";
            File.WriteAllBytes(temp, repaired);
            File.Move(temp, path, overwrite: true);
            Logger.Info($"Guardar: fuentes devueltas a los recursos de las páginas ({Path.GetFileName(path)})");
        }
        catch (Exception ex)
        {
            Logger.Info("Guardar: no se pudieron revisar las fuentes de las páginas: " + ex.Message);
        }
    }

    /// <summary>El documento completo, tal como quedaría guardado, en memoria.</summary>
    public byte[] SaveToBytes()
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            using var memory = new MemoryStream();
            WriteTo(_doc, memory);
            return memory.ToArray();
        }
    }

    // Escribe primero a un temporal y luego lo mueve: si algo falla, el original queda intacto.
    private static void SaveHandle(IntPtr document, string path)
    {
        string fullPath = Path.GetFullPath(path);
        string tempPath = fullPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                WriteTo(document, stream);
            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static void WriteTo(IntPtr document, Stream stream)
    {
        Exception? writeError = null;
        WriteBlockCallback callback = (_, data, size) =>
        {
            try
            {
                if (size == 0) return 1;
                var chunk = new byte[size];
                Marshal.Copy(data, chunk, 0, (int)size);
                stream.Write(chunk, 0, chunk.Length);
                return 1;
            }
            catch (Exception ex)
            {
                writeError = ex;
                return 0;
            }
        };
        var writer = new FPDF_FILEWRITE
        {
            Version = 1,
            WriteBlock = Marshal.GetFunctionPointerForDelegate(callback)
        };
        bool ok = FPDF_SaveAsCopy(document, ref writer, FPDF_NO_INCREMENTAL) != 0 && writeError is null;
        GC.KeepAlive(callback);
        if (!ok) throw new IOException("No se pudo generar el PDF.", writeError);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* no importa */ }
    }

    private void ThrowIfDisposed()
    {
        if (_doc == IntPtr.Zero) throw new ObjectDisposedException(nameof(PdfDocument));
    }

    public void Dispose()
    {
        lock (Sync)
        {
            foreach (var font in _systemFonts.Values.Concat(_retiredSystemFonts))
                if (font != IntPtr.Zero) FPDFFont_Close(font);
            _systemFonts.Clear();
            _retiredSystemFonts.Clear();
            _systemFontCoverage.Clear();
            if (_form != IntPtr.Zero)
            {
                FPDFDOC_ExitFormFillEnvironment(_form);
                _form = IntPtr.Zero;
            }
            if (_formInfo != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_formInfo);
                _formInfo = IntPtr.Zero;
            }
            if (_doc != IntPtr.Zero)
            {
                FPDF_CloseDocument(_doc);
                _doc = IntPtr.Zero;
            }
            if (_buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
            }
        }
    }
}
