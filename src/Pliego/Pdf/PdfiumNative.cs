using System.Runtime.InteropServices;

namespace Pliego.Pdf;

/// <summary>
/// Declaraciones P/Invoke de las funciones de PDFium que usa la aplicación.
/// Referencia: cabeceras públicas de PDFium (fpdfview.h, fpdf_edit.h, fpdf_text.h,
/// fpdf_save.h, fpdf_ppo.h). Solo se compila para x64, donde hay una única
/// convención de llamada.
/// IMPORTANTE: PDFium no es seguro entre hilos. Toda llamada debe hacerse
/// dentro del lock de PdfDocument.
/// </summary>
internal static class PdfiumNative
{
    private const string Dll = "pdfium.dll";

    // Códigos de FPDF_GetLastError
    public const uint FPDF_ERR_SUCCESS = 0;
    public const uint FPDF_ERR_UNKNOWN = 1;
    public const uint FPDF_ERR_FILE = 2;
    public const uint FPDF_ERR_FORMAT = 3;
    public const uint FPDF_ERR_PASSWORD = 4;
    public const uint FPDF_ERR_SECURITY = 5;
    public const uint FPDF_ERR_PAGE = 6;

    // Flags de renderizado
    public const int FPDF_ANNOT = 0x01;
    public const int FPDF_LCD_TEXT = 0x02;
    /// <summary>Dibujar para imprimir: solo las anotaciones marcadas para imprimirse.</summary>
    public const int FPDF_PRINTING = 0x800;
    /// <summary>Dibuja la página en un dispositivo de Windows (una impresora): en vectores, no como imagen.</summary>
    [DllImport(Dll)] public static extern void FPDF_RenderPage(IntPtr dc, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);
    /// <summary>Funde las anotaciones y los campos de formulario en el contenido de la página (1 = los que se imprimen).</summary>
    [DllImport(Dll)] public static extern int FPDFPage_Flatten(IntPtr page, int flag);

    // Flags de búsqueda
    public const uint FPDF_MATCHCASE = 0x01;

    // Flags de guardado
    public const uint FPDF_NO_INCREMENTAL = 2;

    // Formatos de bitmap
    public const int FPDFBitmap_BGRx = 3;

    // ---- Biblioteca y documentos ----
    [DllImport(Dll)] public static extern void FPDF_InitLibrary();
    [DllImport(Dll)] public static extern uint FPDF_GetLastError();

    [DllImport(Dll)]
    public static extern IntPtr FPDF_LoadMemDocument64(IntPtr dataBuf, nuint size,
        [MarshalAs(UnmanagedType.LPStr)] string? password);

    [DllImport(Dll)] public static extern IntPtr FPDF_CreateNewDocument();
    [DllImport(Dll)] public static extern void FPDF_CloseDocument(IntPtr document);
    [DllImport(Dll)] public static extern int FPDF_GetPageCount(IntPtr document);

    [DllImport(Dll)]
    public static extern int FPDF_GetPageSizeByIndex(IntPtr document, int pageIndex,
        out double width, out double height);

    // ---- Páginas y renderizado ----
    [DllImport(Dll)] public static extern IntPtr FPDF_LoadPage(IntPtr document, int pageIndex);
    [DllImport(Dll)] public static extern void FPDF_ClosePage(IntPtr page);
    [DllImport(Dll)] public static extern float FPDF_GetPageWidthF(IntPtr page);
    [DllImport(Dll)] public static extern float FPDF_GetPageHeightF(IntPtr page);

    [DllImport(Dll)] public static extern IntPtr FPDFBitmap_Create(int width, int height, int alpha);

    [DllImport(Dll)]
    public static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format,
        IntPtr firstScan, int stride);

    [DllImport(Dll)]
    public static extern void FPDFBitmap_FillRect(IntPtr bitmap, int left, int top,
        int width, int height, uint color);

    [DllImport(Dll)] public static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);
    [DllImport(Dll)] public static extern int FPDFBitmap_GetStride(IntPtr bitmap);
    [DllImport(Dll)] public static extern int FPDFBitmap_GetFormat(IntPtr bitmap);
    [DllImport(Dll)] public static extern int FPDFBitmap_GetWidth(IntPtr bitmap);
    [DllImport(Dll)] public static extern int FPDFBitmap_GetHeight(IntPtr bitmap);
    [DllImport(Dll)] public static extern void FPDFBitmap_Destroy(IntPtr bitmap);

    [DllImport(Dll)]
    public static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int startX,
        int startY, int sizeX, int sizeY, int rotate, int flags);

    [DllImport(Dll)]
    public static extern int FPDF_PageToDevice(IntPtr page, int startX, int startY, int sizeX,
        int sizeY, int rotate, double pageX, double pageY, out int deviceX, out int deviceY);

    // ---- Texto y búsqueda ----
    [DllImport(Dll)] public static extern IntPtr FPDFText_LoadPage(IntPtr page);
    [DllImport(Dll)] public static extern void FPDFText_ClosePage(IntPtr textPage);

    [DllImport(Dll)]
    public static extern IntPtr FPDFText_FindStart(IntPtr textPage,
        [MarshalAs(UnmanagedType.LPWStr)] string findWhat, uint flags, int startIndex);

    [DllImport(Dll)] public static extern int FPDFText_FindNext(IntPtr handle);
    [DllImport(Dll)] public static extern int FPDFText_GetSchResultIndex(IntPtr handle);
    [DllImport(Dll)] public static extern int FPDFText_GetSchCount(IntPtr handle);
    [DllImport(Dll)] public static extern void FPDFText_FindClose(IntPtr handle);
    [DllImport(Dll)] public static extern int FPDFText_CountRects(IntPtr textPage, int startIndex, int count);

    [DllImport(Dll)]
    public static extern int FPDFText_GetRect(IntPtr textPage, int rectIndex, out double left,
        out double top, out double right, out double bottom);

    // ---- Edición de páginas ----
    [DllImport(Dll)] public static extern int FPDFPage_GetRotation(IntPtr page);
    [DllImport(Dll)] public static extern void FPDFPage_SetRotation(IntPtr page, int rotate);
    [DllImport(Dll)] public static extern void FPDFPage_Delete(IntPtr document, int pageIndex);

    [DllImport(Dll)]
    public static extern int FPDF_MovePages(IntPtr document, int[] pageIndices, uint length,
        int destPageIndex);

    [DllImport(Dll)]
    public static extern int FPDF_ImportPages(IntPtr destDoc, IntPtr srcDoc,
        [MarshalAs(UnmanagedType.LPStr)] string? pageRange, int index);

    [DllImport(Dll)]
    public static extern IntPtr FPDFPage_New(IntPtr document, int pageIndex, double width, double height);

    [DllImport(Dll)] public static extern IntPtr FPDFPageObj_NewImageObj(IntPtr document);
    public const int FPDF_PAGEOBJ_IMAGE = 3;

    [DllImport(Dll)]
    public static extern IntPtr FPDFImageObj_GetRenderedBitmap(IntPtr document, IntPtr page, IntPtr imageObject);

    [DllImport(Dll)] public static extern IntPtr FPDFImageObj_GetBitmap(IntPtr imageObject);
    [DllImport(Dll)] public static extern void FPDFPageObj_Destroy(IntPtr pageObject);

    [DllImport(Dll)]
    public static extern int FPDFImageObj_SetBitmap(IntPtr pages, int count, IntPtr imageObject,
        IntPtr bitmap);

    [DllImport(Dll)]
    public static extern int FPDFImageObj_LoadJpegFileInline(IntPtr pages, int count,
        IntPtr imageObject, ref FPDF_FILEACCESS fileAccess);

    [DllImport(Dll)]
    public static extern int FPDFImageObj_SetMatrix(IntPtr imageObject, double a, double b,
        double c, double d, double e, double f);

    [DllImport(Dll)] public static extern void FPDFPage_InsertObject(IntPtr page, IntPtr pageObject);
    [DllImport(Dll)] public static extern int FPDFPage_GenerateContent(IntPtr page);

    // ---- Objetos de página (edición) ----
    public const int FPDF_PAGEOBJ_TEXT = 1;
    public const int FPDFBitmap_BGRA = 4;

    [DllImport(Dll)] public static extern int FPDFPage_CountObjects(IntPtr page);
    [DllImport(Dll)] public static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
    [DllImport(Dll)] public static extern int FPDFPageObj_GetType(IntPtr pageObject);
    [DllImport(Dll)] public static extern int FPDFPage_RemoveObject(IntPtr page, IntPtr pageObject);

    [DllImport(Dll)]
    public static extern int FPDFPageObj_GetBounds(IntPtr pageObject, out float left, out float bottom,
        out float right, out float top);

    [DllImport(Dll)] public static extern int FPDFPageObj_GetMatrix(IntPtr pageObject, out FS_MATRIX matrix);

    [DllImport(Dll)]
    public static extern void FPDFPageObj_Transform(IntPtr pageObject, double a, double b, double c,
        double d, double e, double f);

    [DllImport(Dll)]
    public static extern int FPDFPageObj_GetFillColor(IntPtr pageObject, out uint r, out uint g, out uint b, out uint a);

    [DllImport(Dll)]
    public static extern int FPDFPageObj_SetFillColor(IntPtr pageObject, uint r, uint g, uint b, uint a);

    [DllImport(Dll)]
    public static extern uint FPDFTextObj_GetText(IntPtr textObject, IntPtr textPage, IntPtr buffer, uint length);

    [DllImport(Dll)] public static extern int FPDFTextObj_GetFontSize(IntPtr textObject, out float size);
    [DllImport(Dll)] public static extern IntPtr FPDFTextObj_GetFont(IntPtr textObject);
    [DllImport(Dll)] public static extern int FPDFFont_GetFlags(IntPtr font);
    [DllImport(Dll)] public static extern int FPDFFont_GetWeight(IntPtr font);

    // El nombre de esta función cambió entre versiones de PDFium: se prueban las dos.
    [DllImport(Dll)] public static extern uint FPDFFont_GetBaseFontName(IntPtr font, IntPtr buffer, uint length);
    [DllImport(Dll)] public static extern uint FPDFFont_GetFontName(IntPtr font, IntPtr buffer, uint length);

    [DllImport(Dll)]
    public static extern IntPtr FPDFText_LoadStandardFont(IntPtr document, [MarshalAs(UnmanagedType.LPStr)] string font);

    [DllImport(Dll)] public static extern void FPDFFont_Close(IntPtr font);
    /// <summary>Permisos del documento (bits de /P); 0xFFFFFFFF si no está cifrado o se abrió como propietario.</summary>
    [DllImport(Dll)] public static extern uint FPDF_GetDocPermissions(IntPtr document);
    /// <summary>Revisión del cifrado; -1 si el documento no está cifrado.</summary>
    [DllImport(Dll)] public static extern int FPDF_GetSecurityHandlerRevision(IntPtr document);
    /// <summary>Avance (ancho real al escribir) de un carácter Unicode con esa fuente y tamaño.</summary>
    [DllImport(Dll)] public static extern int FPDFFont_GetGlyphWidth(IntPtr font, uint glyph, float fontSize, out float width);

    public const int FPDF_FONT_TRUETYPE = 2;

    [DllImport(Dll)]
    public static extern IntPtr FPDFText_LoadFont(IntPtr document, byte[] data, uint size, int fontType, int cid);
    [DllImport(Dll)] public static extern IntPtr FPDFPageObj_CreateTextObj(IntPtr document, IntPtr font, float fontSize);

    [DllImport(Dll)]
    public static extern int FPDFText_SetText(IntPtr textObject, [MarshalAs(UnmanagedType.LPWStr)] string text);

    [DllImport(Dll)]
    public static extern int FPDF_DeviceToPage(IntPtr page, int startX, int startY, int sizeX, int sizeY,
        int rotate, int deviceX, int deviceY, out double pageX, out double pageY);

    // ---- Formularios (necesario para dibujar campos rellenos y sellos de firma) ----
    [DllImport(Dll)] public static extern IntPtr FPDFDOC_InitFormFillEnvironment(IntPtr document, IntPtr formInfo);
    [DllImport(Dll)] public static extern void FPDFDOC_ExitFormFillEnvironment(IntPtr formHandle);
    [DllImport(Dll)] public static extern void FORM_OnAfterLoadPage(IntPtr page, IntPtr formHandle);
    [DllImport(Dll)] public static extern void FORM_OnBeforeClosePage(IntPtr page, IntPtr formHandle);

    // ---- Formularios rellenables (AcroForm) ----
    [StructLayout(LayoutKind.Sequential)]
    public struct FS_RECTF
    {
        public float Left, Top, Right, Bottom;
    }

    [DllImport(Dll)] public static extern int FPDF_GetFormType(IntPtr document);
    [DllImport(Dll)] public static extern int FPDFPage_GetAnnotCount(IntPtr page);
    [DllImport(Dll)] public static extern IntPtr FPDFPage_GetAnnot(IntPtr page, int index);
    [DllImport(Dll)] public static extern void FPDFPage_CloseAnnot(IntPtr annot);
    [DllImport(Dll)] public static extern int FPDFAnnot_GetSubtype(IntPtr annot);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFAnnot_GetRect(IntPtr annot, out FS_RECTF rect);
    /// <summary>Apariencia (lo que se dibuja) de una anotación; modo 0 = normal. Contenido en coordenadas de la página.</summary>
    [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern int FPDFAnnot_SetAP(IntPtr annot, int appearanceMode, [MarshalAs(UnmanagedType.LPWStr)] string? value);
    [DllImport(Dll)] public static extern int FPDFAnnot_GetFormFieldType(IntPtr form, IntPtr annot);
    [DllImport(Dll)] public static extern int FPDFAnnot_GetFormFieldFlags(IntPtr form, IntPtr annot);
    [DllImport(Dll)] public static extern uint FPDFAnnot_GetFormFieldName(IntPtr form, IntPtr annot, byte[]? buffer, uint length);
    [DllImport(Dll)] public static extern uint FPDFAnnot_GetFormFieldValue(IntPtr form, IntPtr annot, byte[]? buffer, uint length);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFAnnot_IsChecked(IntPtr form, IntPtr annot);
    [DllImport(Dll)] public static extern int FPDFAnnot_GetOptionCount(IntPtr form, IntPtr annot);
    [DllImport(Dll)] public static extern uint FPDFAnnot_GetOptionLabel(IntPtr form, IntPtr annot, int index, byte[]? buffer, uint length);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFAnnot_IsOptionSelected(IntPtr form, IntPtr annot, int index);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FORM_SetFocusedAnnot(IntPtr form, IntPtr annot);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FORM_SelectAllText(IntPtr form, IntPtr page);
    [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern void FORM_ReplaceSelection(IntPtr form, IntPtr page, string text);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FORM_ForceToKillFocus(IntPtr form);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FORM_SetIndexSelected(IntPtr form, IntPtr page, int index, [MarshalAs(UnmanagedType.Bool)] bool selected);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FORM_OnMouseMove(IntPtr form, IntPtr page, int modifier, double x, double y);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FORM_OnLButtonDown(IntPtr form, IntPtr page, int modifier, double x, double y);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FORM_OnLButtonUp(IntPtr form, IntPtr page, int modifier, double x, double y);

    // ---- Comentarios (anotaciones) y dibujo ----
    [StructLayout(LayoutKind.Sequential)]
    public struct FS_QUADPOINTSF
    {
        public float X1, Y1, X2, Y2, X3, Y3, X4, Y4;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_POINTF
    {
        public float X, Y;
    }

    [DllImport(Dll)] public static extern IntPtr FPDFPage_CreateAnnot(IntPtr page, int subtype);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPage_RemoveAnnot(IntPtr page, int index);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFAnnot_SetRect(IntPtr annot, ref FS_RECTF rect);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFAnnot_SetColor(IntPtr annot, int type, uint r, uint g, uint b, uint a);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFAnnot_AppendAttachmentPoints(IntPtr annot, ref FS_QUADPOINTSF quad);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFAnnot_SetStringValue(IntPtr annot, [MarshalAs(UnmanagedType.LPStr)] string key, [MarshalAs(UnmanagedType.LPWStr)] string value);
    [DllImport(Dll)] public static extern uint FPDFAnnot_GetStringValue(IntPtr annot, [MarshalAs(UnmanagedType.LPStr)] string key, byte[]? buffer, uint length);
    [DllImport(Dll)] public static extern int FPDFAnnot_AddInkStroke(IntPtr annot, FS_POINTF[] points, nuint count);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFAnnot_SetBorder(IntPtr annot, float horizontalRadius, float verticalRadius, float borderWidth);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFAnnot_SetFlags(IntPtr annot, int flags);
    [DllImport(Dll)] public static extern int FPDFText_CountChars(IntPtr textPage);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFText_GetCharBox(IntPtr textPage, int index, out double left, out double right, out double bottom, out double top);
    [DllImport(Dll)] public static extern uint FPDFText_GetUnicode(IntPtr textPage, int index);

    [DllImport(Dll)] public static extern IntPtr FPDFPageObj_CreateNewPath(float x, float y);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPath_MoveTo(IntPtr path, float x, float y);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPath_LineTo(IntPtr path, float x, float y);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPath_Close(IntPtr path);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPath_SetDrawMode(IntPtr path, int fillMode, [MarshalAs(UnmanagedType.Bool)] bool stroke);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPageObj_SetStrokeColor(IntPtr pageObject, uint r, uint g, uint b, uint a);
    [DllImport(Dll)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPageObj_SetStrokeWidth(IntPtr pageObject, float width);

    [DllImport(Dll)]
    public static extern void FPDF_FFLDraw(IntPtr formHandle, IntPtr bitmap, IntPtr page, int startX, int startY,
        int sizeX, int sizeY, int rotate, int flags);

    // ---- Firmas (solo lectura) ----
    [DllImport(Dll)] public static extern int FPDF_GetSignatureCount(IntPtr document);

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_MATRIX
    {
        public float A, B, C, D, E, F;
    }

    // ---- Guardado ----
    [DllImport(Dll)]
    public static extern int FPDF_SaveAsCopy(IntPtr document, ref FPDF_FILEWRITE fileWrite, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int WriteBlockCallback(IntPtr pThis, IntPtr data, uint size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int GetBlockCallback(IntPtr param, uint position, IntPtr buffer, uint size);

    [StructLayout(LayoutKind.Sequential)]
    public struct FPDF_FILEWRITE
    {
        public int Version;
        public IntPtr WriteBlock;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FPDF_FILEACCESS
    {
        public uint FileLength;
        public IntPtr GetBlock;
        public IntPtr Param;
    }
}
