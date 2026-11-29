/*
 * Pliego - vista previa y miniaturas de PDF para el Explorador de Windows (código nativo, sin .NET).
 *
 * Por qué nativo: el Explorador espera a cada llamada que hace a la vista previa. Con .NET, cada vez que Windows
 * arranca prevhost.exe hay que cargar el runtime y compilar el código (uno o varios segundos), y mientras tanto el
 * Explorador se queda "pensando" y no responde. Aquí todas las llamadas del Explorador vuelven en microsegundos:
 *   - Initialize solo copia los bytes del PDF.
 *   - DoPreview crea la ventana y arranca un hilo que abre el PDF y dibuja las páginas con PDFium.
 *   - La ventana solo pinta lo que ya está dibujado (o "Cargando…") y pide al hilo las páginas que se ven.
 * Así el Explorador nunca espera a PDFium, ni aunque el PDF sea enorme o esté dañado.
 *
 * Se compila con clang para Windows x64 sin la biblioteca de C (ver build.sh). PDFium (pdfium.dll) se carga de la
 * misma carpeta que esta DLL o de la carpeta superior (la de Pliego).
 */
#include "win.h"

int _fltused = 0;

void *memset(void *dest, int c, SIZE_T n)
{
    volatile BYTE *p = (volatile BYTE *)dest;
    while (n--) *p++ = (BYTE)c;
    return dest;
}

void *memcpy(void *dest, const void *src, SIZE_T n)
{
    volatile BYTE *p = (volatile BYTE *)dest;
    const BYTE *q = (const BYTE *)src;
    while (n--) *p++ = *q++;
    return dest;
}

__declspec(dllimport) BOOL WINAPI FreeLibrary(HMODULE);

/* ------------------------------------------------------------------ utilidades */

static HMODULE g_module;
static LONG g_objects;

static void *Alloc(SIZE_T size) { return HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, size ? size : 1); }
static void Free(void *p) { if (p) HeapFree(GetProcessHeap(), 0, p); }
static LONG Inc(LONG *v) { return __atomic_add_fetch(v, 1, __ATOMIC_SEQ_CST); }
static LONG Dec(LONG *v) { return __atomic_sub_fetch(v, 1, __ATOMIC_SEQ_CST); }
static int Min(int a, int b) { return a < b ? a : b; }
static int Max(int a, int b) { return a > b ? a : b; }
static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

static BOOL SameGuid(const GUID *a, const GUID *b)
{
    const BYTE *x = (const BYTE *)a, *y = (const BYTE *)b;
    for (int i = 0; i < 16; i++)
        if (x[i] != y[i]) return FALSE;
    return TRUE;
}

static WCHAR *DupW(LPCWSTR s)
{
    int n = lstrlenW(s);
    WCHAR *d = (WCHAR *)Alloc((SIZE_T)(n + 1) * sizeof(WCHAR));
    if (d) memcpy(d, s, (SIZE_T)(n + 1) * sizeof(WCHAR));
    return d;
}

static void CopyW(WCHAR *dest, LPCWSTR src)
{
    while ((*dest++ = *src++) != 0) {}
}

static const IID IID_IUnknown_ = {0x00000000, 0x0000, 0x0000, {0xC0, 0, 0, 0, 0, 0, 0, 0x46}};
static const IID IID_IClassFactory_ = {0x00000001, 0x0000, 0x0000, {0xC0, 0, 0, 0, 0, 0, 0, 0x46}};
static const IID IID_IPreviewHandler_ = {0x8895b1c6, 0xb41f, 0x4c1c, {0xa5, 0x62, 0x0d, 0x56, 0x42, 0x50, 0x83, 0x6f}};
static const IID IID_IInitializeWithStream_ = {0xb824b49d, 0x22ac, 0x4161, {0xac, 0x8a, 0x99, 0x16, 0xe8, 0xfa, 0x3f, 0x7f}};
static const IID IID_IInitializeWithFile_ = {0xb7d14566, 0x0509, 0x4cce, {0xa7, 0x1f, 0x0a, 0x55, 0x42, 0x33, 0xbd, 0x9b}};
static const IID IID_IObjectWithSite_ = {0xfc4801a3, 0x2ba9, 0x11cf, {0xa2, 0x29, 0x00, 0xaa, 0x00, 0x3d, 0x73, 0x52}};
static const IID IID_IOleWindow_ = {0x00000114, 0x0000, 0x0000, {0xC0, 0, 0, 0, 0, 0, 0, 0x46}};
static const IID IID_IPreviewHandlerVisuals_ = {0x196bf9a5, 0xb346, 0x4ef0, {0xaa, 0x1e, 0x5d, 0xcd, 0xb7, 0x67, 0x68, 0xb1}};
static const IID IID_IThumbnailProvider_ = {0xe357fccd, 0xa995, 0x4576, {0xb0, 0x1f, 0x23, 0x46, 0x30, 0x15, 0x4e, 0x96}};
static const CLSID CLSID_Preview = {0xec86a08a, 0x62ac, 0x4cfb, {0x9c, 0x5b, 0x4d, 0x95, 0x68, 0xb3, 0x84, 0x6c}};
static const CLSID CLSID_Thumbnail = {0x2871c3f5, 0x4e93, 0x4f9e, {0xb1, 0xa7, 0xb8, 0x29, 0xdb, 0xbb, 0x1f, 0x53}};

/* IUnknown e IStream (solo lo que se usa) */
typedef struct IUnknownVtbl
{
    HRESULT(STDMETHODCALLTYPE *QueryInterface)(void *, REFIID, void **);
    ULONG(STDMETHODCALLTYPE *AddRef)(void *);
    ULONG(STDMETHODCALLTYPE *Release)(void *);
} IUnknownVtbl;
typedef struct { const IUnknownVtbl *lpVtbl; } IUnknown;

typedef struct IStreamVtbl
{
    HRESULT(STDMETHODCALLTYPE *QueryInterface)(void *, REFIID, void **);
    ULONG(STDMETHODCALLTYPE *AddRef)(void *);
    ULONG(STDMETHODCALLTYPE *Release)(void *);
    HRESULT(STDMETHODCALLTYPE *Read)(void *, void *, ULONG, ULONG *);
} IStreamVtbl;
typedef struct { const IStreamVtbl *lpVtbl; } IStream;

/* ------------------------------------------------------------------ PDFium */

typedef void *FPDF_DOCUMENT;
typedef void *FPDF_PAGE;
typedef void *FPDF_BITMAP;
typedef void *FPDF_FORMHANDLE;
typedef struct
{
    unsigned long m_FileLen;
    int (*m_GetBlock)(void *param, unsigned long position, unsigned char *buffer, unsigned long size);
    void *m_Param;
} FPDF_FILEACCESS;

static struct
{
    void (*InitLibrary)(void);
    FPDF_DOCUMENT (*LoadMemDocument64)(const void *, SIZE_T, const char *);
    FPDF_DOCUMENT (*LoadCustomDocument)(FPDF_FILEACCESS *, const char *);
    void (*CloseDocument)(FPDF_DOCUMENT);
    unsigned long (*GetLastError)(void);
    int (*GetPageCount)(FPDF_DOCUMENT);
    int (*GetPageSizeByIndex)(FPDF_DOCUMENT, int, double *, double *);
    FPDF_PAGE (*LoadPage)(FPDF_DOCUMENT, int);
    void (*ClosePage)(FPDF_PAGE);
    FPDF_BITMAP (*BitmapCreateEx)(int, int, int, void *, int);
    int (*BitmapFillRect)(FPDF_BITMAP, int, int, int, int, unsigned long);
    void (*BitmapDestroy)(FPDF_BITMAP);
    void (*RenderPageBitmap)(FPDF_BITMAP, FPDF_PAGE, int, int, int, int, int, int);
    /* Formularios y firmas: sus apariencias solo se dibujan a través del "entorno de formularios" */
    FPDF_FORMHANDLE (*InitFormFillEnvironment)(FPDF_DOCUMENT, void *);
    void (*ExitFormFillEnvironment)(FPDF_FORMHANDLE);
    void (*OnAfterLoadPage)(FPDF_PAGE, FPDF_FORMHANDLE);
    void (*OnBeforeClosePage)(FPDF_PAGE, FPDF_FORMHANDLE);
    void (*FFLDraw)(FPDF_FORMHANDLE, FPDF_BITMAP, FPDF_PAGE, int, int, int, int, int, int);
} P;

/* FPDF_FORMFILLINFO versión 1 sin funciones: PDFium comprueba cada una antes de llamarla.
   Solo se usa para que dibuje campos de formulario y el sello visible de las firmas. */
typedef struct { int version; void *callbacks[64]; } FormInfo;

#define FPDFBitmap_BGRx 3
#define FPDF_ANNOT 0x01
#define FPDF_LCD_TEXT 0x02

/* PDFium no admite dos hilos a la vez: todo lo que lo usa va dentro de este cerrojo */
static SRWLOCK g_pdfLock;
static int g_pdfState; /* 0 sin intentar, 1 listo, -1 no se pudo cargar */

static HMODULE LoadNear(WCHAR *path, int cut)
{
    CopyW(path + cut, L"pdfium.dll");
    return LoadLibraryExW(path, NULL, LOAD_WITH_ALTERED_SEARCH_PATH);
}

/* Con g_pdfLock tomado */
static BOOL PdfiumReady(void)
{
    if (g_pdfState) return g_pdfState > 0;
    g_pdfState = -1;
    WCHAR path[600];
    DWORD n = GetModuleFileNameW(g_module, path, 560);
    if (n == 0 || n >= 560) return FALSE;
    int cut = (int)n;
    while (cut > 0 && path[cut - 1] != L'\\') cut--;
    HMODULE lib = LoadNear(path, cut); /* junto a esta DLL */
    if (!lib && cut > 1)
    {
        int up = cut - 1;
        while (up > 0 && path[up - 1] != L'\\') up--;
        if (up > 0) lib = LoadNear(path, up); /* en la carpeta de Pliego */
    }
    if (!lib) return FALSE;
#define GET(field, name) if (!(*(FARPROC *)&P.field = GetProcAddress(lib, name))) return FALSE
    GET(InitLibrary, "FPDF_InitLibrary");
    GET(LoadMemDocument64, "FPDF_LoadMemDocument64");
    GET(LoadCustomDocument, "FPDF_LoadCustomDocument");
    GET(CloseDocument, "FPDF_CloseDocument");
    GET(GetLastError, "FPDF_GetLastError");
    GET(GetPageCount, "FPDF_GetPageCount");
    GET(GetPageSizeByIndex, "FPDF_GetPageSizeByIndex");
    GET(LoadPage, "FPDF_LoadPage");
    GET(ClosePage, "FPDF_ClosePage");
    GET(BitmapCreateEx, "FPDFBitmap_CreateEx");
    GET(BitmapFillRect, "FPDFBitmap_FillRect");
    GET(BitmapDestroy, "FPDFBitmap_Destroy");
    GET(RenderPageBitmap, "FPDF_RenderPageBitmap");
    GET(InitFormFillEnvironment, "FPDFDOC_InitFormFillEnvironment");
    GET(ExitFormFillEnvironment, "FPDFDOC_ExitFormFillEnvironment");
    GET(OnAfterLoadPage, "FORM_OnAfterLoadPage");
    GET(OnBeforeClosePage, "FORM_OnBeforeClosePage");
    GET(FFLDraw, "FPDF_FFLDraw");
#undef GET
    P.InitLibrary();
    g_pdfState = 1;
    return TRUE;
}

static int ReadBlock(void *param, unsigned long position, unsigned char *buffer, unsigned long size)
{
    HANDLE file = param;
    if (!SetFilePointerEx(file, (LONGLONG)position, NULL, FILE_BEGIN)) return 0;
    while (size > 0)
    {
        DWORD read = 0;
        if (!ReadFile(file, buffer, size, &read, NULL) || read == 0) return 0;
        buffer += read;
        size -= read;
    }
    return 1;
}

/* Errores (los de PDFium son 1..6) */
#define ERR_FILE 2
#define ERR_FORMAT 3
#define ERR_PASSWORD 4
#define ERR_SECURITY 5
#define ERR_NOPAGES 100
#define ERR_NOENGINE 101
#define ERR_TOOBIG 102
#define ERR_EMPTY 103
#define ERR_MEMORY 104

static LPCWSTR ErrorText(int error)
{
    switch (error)
    {
    case ERR_FILE: return L"No se puede leer el archivo.";
    case ERR_FORMAT: return L"El archivo no es un PDF válido o está dañado.";
    case ERR_PASSWORD: return L"Este PDF está protegido con contraseña.\nÁbrelo con Pliego para verlo.";
    case ERR_SECURITY: return L"Este PDF usa un cifrado que la vista previa no admite.";
    case ERR_NOPAGES: return L"El PDF no tiene páginas.";
    case ERR_NOENGINE: return L"Falta el motor PDF de Pliego (pdfium.dll).\nReinstala Pliego.";
    case ERR_TOOBIG: return L"El archivo es demasiado grande para la vista previa.\nÁbrelo con Pliego.";
    case ERR_EMPTY: return L"El archivo está vacío.";
    case ERR_MEMORY: return L"No hay memoria suficiente para la vista previa.";
    default: return L"Pliego no puede mostrar la vista previa de este archivo.";
    }
}

#define MAX_STREAM (256u * 1024 * 1024)

/* Lee todo el IStream del Explorador (es rápido: el Explorador lee el archivo del disco) */
static int ReadStream(IStream *stream, BYTE **data, SIZE_T *size)
{
    SIZE_T capacity = 1024 * 1024, length = 0;
    BYTE *buffer = (BYTE *)HeapAlloc(GetProcessHeap(), 0, capacity);
    if (!buffer) return ERR_MEMORY;
    for (;;)
    {
        if (length == capacity)
        {
            if (capacity >= MAX_STREAM)
            {
                Free(buffer);
                return ERR_TOOBIG;
            }
            SIZE_T bigger = capacity * 2;
            BYTE *grown = (BYTE *)HeapReAlloc(GetProcessHeap(), 0, buffer, bigger);
            if (!grown)
            {
                Free(buffer);
                return ERR_MEMORY;
            }
            buffer = grown;
            capacity = bigger;
        }
        ULONG want = (ULONG)Min((int)(capacity - length), 4 * 1024 * 1024), got = 0;
        HRESULT hr = stream->lpVtbl->Read(stream, buffer + length, want, &got);
        if (hr < 0)
        {
            Free(buffer);
            return ERR_FILE;
        }
        length += got;
        if (got == 0 || hr == S_FALSE) break;
    }
    if (length == 0)
    {
        Free(buffer);
        return ERR_EMPTY;
    }
    *data = buffer;
    *size = length;
    return 0;
}

/* ------------------------------------------------------------------ estado compartido con el hilo de dibujo */

#define MAX_TILES 24
#define MAX_WANT 8
#define TILE_BUDGET ((SIZE_T)160 * 1024 * 1024)
#define WM_APP_STATUS (WM_APP + 1)
#define WM_APP_PAGE (WM_APP + 2)

typedef struct { int page, w, h; BYTE *px; } Tile;
typedef struct { int page, w, h; } Want;

typedef struct Shared
{
    LONG refs;
    SRWLOCK lock;
    HANDLE event;
    HWND notify;
    int quit;
    BYTE *data;
    SIZE_T size;
    WCHAR *path;
    /* lo publica el hilo una sola vez; después no cambia */
    int status; /* 0 cargando, 1 listo, 2 error */
    int error;
    int pageCount;
    float *sizes;
    /* páginas dibujadas y páginas pedidas (con lock) */
    Tile tiles[MAX_TILES];
    SIZE_T tileBytes;
    Want want[MAX_WANT];
    int wantCount;
} Shared;

static void SharedRelease(Shared *s)
{
    if (Dec(&s->refs) != 0) return;
    for (int i = 0; i < MAX_TILES; i++) Free(s->tiles[i].px);
    Free(s->data);
    Free(s->path);
    Free(s->sizes);
    if (s->event) CloseHandle(s->event);
    Free(s);
}

static Tile *FindTile(Shared *s, int page, int w, int h)
{
    for (int i = 0; i < MAX_TILES; i++)
        if (s->tiles[i].px && s->tiles[i].page == page && (w < 0 || (s->tiles[i].w == w && s->tiles[i].h == h)))
            return &s->tiles[i];
    return NULL;
}

static BOOL IsWanted(Shared *s, int page)
{
    for (int i = 0; i < s->wantCount; i++)
        if (s->want[i].page == page) return TRUE;
    return FALSE;
}

static void DropTile(Shared *s, Tile *t)
{
    s->tileBytes -= (SIZE_T)t->w * t->h * 4;
    Free(t->px);
    t->px = NULL;
}

/* Guarda una página dibujada; si hace falta, tira las más lejanas de las que se ven */
static void StoreTile(Shared *s, int page, int w, int h, BYTE *px)
{
    Tile *old;
    while ((old = FindTile(s, page, -1, -1)) != NULL) DropTile(s, old); /* la misma página a otro tamaño */
    SIZE_T bytes = (SIZE_T)w * h * 4;
    int anchor = s->wantCount > 0 ? s->want[0].page : page;
    for (;;)
    {
        Tile *slot = NULL, *farTile = NULL;
        int farDistance = -1;
        for (int i = 0; i < MAX_TILES; i++)
        {
            Tile *t = &s->tiles[i];
            if (!t->px)
            {
                if (!slot) slot = t;
                continue;
            }
            if (IsWanted(s, t->page)) continue;
            int d = t->page > anchor ? t->page - anchor : anchor - t->page;
            if (d > farDistance)
            {
                farDistance = d;
                farTile = t;
            }
        }
        if (slot && s->tileBytes + bytes <= TILE_BUDGET)
        {
            slot->page = page;
            slot->w = w;
            slot->h = h;
            slot->px = px;
            s->tileBytes += bytes;
            return;
        }
        if (farTile)
        {
            DropTile(s, farTile);
            continue;
        }
        if (slot) /* todo lo guardado se está viendo: se pasa del presupuesto antes que dejar huecos */
        {
            slot->page = page;
            slot->w = w;
            slot->h = h;
            slot->px = px;
            s->tileBytes += bytes;
            return;
        }
        Free(px);
        return;
    }
}

/* Con g_pdfLock tomado: dibuja la página y encima los formularios y las firmas visibles */
static BOOL DrawPage(FPDF_DOCUMENT doc, FPDF_FORMHANDLE form, int index, void *pixels, int w, int h, int flags)
{
    FPDF_PAGE page = P.LoadPage(doc, index);
    if (!page) return FALSE;
    BOOL ok = FALSE;
    FPDF_BITMAP bitmap = P.BitmapCreateEx(w, h, FPDFBitmap_BGRx, pixels, w * 4);
    if (bitmap)
    {
        P.BitmapFillRect(bitmap, 0, 0, w, h, 0xFFFFFFFF);
        P.RenderPageBitmap(bitmap, page, 0, 0, w, h, 0, flags);
        if (form)
        {
            P.OnAfterLoadPage(page, form);
            P.FFLDraw(form, bitmap, page, 0, 0, w, h, 0, flags);
            P.OnBeforeClosePage(page, form);
        }
        P.BitmapDestroy(bitmap);
        ok = TRUE;
    }
    P.ClosePage(page);
    return ok;
}

static BYTE *RenderPage(FPDF_DOCUMENT doc, FPDF_FORMHANDLE form, int index, int w, int h)
{
    SIZE_T bytes = (SIZE_T)w * h * 4;
    BYTE *px = (BYTE *)HeapAlloc(GetProcessHeap(), 0, bytes);
    if (!px) return NULL;
    AcquireSRWLockExclusive(&g_pdfLock);
    BOOL ok = DrawPage(doc, form, index, px, w, h, FPDF_ANNOT | FPDF_LCD_TEXT);
    ReleaseSRWLockExclusive(&g_pdfLock);
    if (!ok)
    {
        Free(px);
        return NULL;
    }
    return px;
}

static DWORD WINAPI Worker(void *arg)
{
    Shared *s = (Shared *)arg;
    FPDF_DOCUMENT doc = NULL;
    FPDF_FORMHANDLE form = NULL;
    FormInfo formInfo;
    HANDLE file = INVALID_HANDLE_VALUE;
    FPDF_FILEACCESS access;
    memset(&formInfo, 0, sizeof(formInfo));
    formInfo.version = 1;
    int status = 2, error = 0, count = 0;
    float *sizes = NULL;

    AcquireSRWLockExclusive(&g_pdfLock);
    if (!PdfiumReady())
        error = ERR_NOENGINE;
    else
    {
        if (s->data)
            doc = P.LoadMemDocument64(s->data, s->size, NULL);
        else if (s->path)
        {
            file = CreateFileW(s->path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL,
                               OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
            LONGLONG length = 0;
            if (file == INVALID_HANDLE_VALUE || !GetFileSizeEx(file, &length))
                error = ERR_FILE;
            else if (length <= 0)
                error = ERR_EMPTY;
            else if (length > 0xFFFFFFF0LL)
                error = ERR_TOOBIG;
            else
            {
                access.m_FileLen = (unsigned long)length;
                access.m_GetBlock = ReadBlock;
                access.m_Param = file;
                doc = P.LoadCustomDocument(&access, NULL);
            }
        }
        if (doc)
        {
            form = P.InitFormFillEnvironment(doc, &formInfo);
            count = P.GetPageCount(doc);
            if (count <= 0)
                error = ERR_NOPAGES;
            else if (!(sizes = (float *)Alloc((SIZE_T)count * 2 * sizeof(float))))
                error = ERR_MEMORY;
            else
            {
                for (int i = 0; i < count; i++)
                {
                    double w = 0, h = 0;
                    if (!P.GetPageSizeByIndex(doc, i, &w, &h) || w <= 1 || h <= 1)
                    {
                        w = 595;
                        h = 842;
                    }
                    sizes[2 * i] = (float)w;
                    sizes[2 * i + 1] = (float)h;
                }
                status = 1;
            }
        }
        else if (!error)
        {
            error = (int)P.GetLastError();
            if (error == 0) error = ERR_FORMAT;
        }
    }
    ReleaseSRWLockExclusive(&g_pdfLock);

    AcquireSRWLockExclusive(&s->lock);
    s->status = status;
    s->error = error;
    s->pageCount = status == 1 ? count : 0;
    s->sizes = sizes;
    HWND notify = s->notify;
    ReleaseSRWLockExclusive(&s->lock);
    if (notify) PostMessageW(notify, WM_APP_STATUS, 0, 0);

    while (status == 1)
    {
        Want job = {-1, 0, 0};
        AcquireSRWLockExclusive(&s->lock);
        if (s->quit)
        {
            ReleaseSRWLockExclusive(&s->lock);
            break;
        }
        for (int i = 0; i < s->wantCount; i++)
            if (!FindTile(s, s->want[i].page, s->want[i].w, s->want[i].h))
            {
                job = s->want[i];
                break;
            }
        ReleaseSRWLockExclusive(&s->lock);
        if (job.page < 0)
        {
            WaitForSingleObject(s->event, INFINITE);
            continue;
        }
        BYTE *px = RenderPage(doc, form, job.page, job.w, job.h);
        AcquireSRWLockExclusive(&s->lock);
        if (px)
            StoreTile(s, job.page, job.w, job.h, px);
        else /* no se pudo: se deja de pedir hasta que vuelva a pintarse */
            for (int i = 0; i < s->wantCount; i++)
                if (s->want[i].page == job.page) s->want[i] = s->want[--s->wantCount];
        notify = s->notify;
        ReleaseSRWLockExclusive(&s->lock);
        if (px && notify) PostMessageW(notify, WM_APP_PAGE, 0, 0);
    }

    if (doc)
    {
        AcquireSRWLockExclusive(&g_pdfLock);
        if (form) P.ExitFormFillEnvironment(form);
        P.CloseDocument(doc);
        ReleaseSRWLockExclusive(&g_pdfLock);
    }
    if (file != INVALID_HANDLE_VALUE) CloseHandle(file);
    SharedRelease(s);
    FreeLibraryAndExitThread(g_module, 0);
    return 0;
}

/* Crea el estado compartido y arranca el hilo (se queda con los datos) */
static Shared *StartWorker(BYTE **data, SIZE_T size, WCHAR **path, int *error)
{
    Shared *s = (Shared *)Alloc(sizeof(Shared));
    if (!s)
    {
        *error = ERR_MEMORY;
        return NULL;
    }
    s->refs = 2; /* la ventana y el hilo */
    s->event = CreateEventW(NULL, FALSE, FALSE, NULL);
    s->data = *data;
    s->size = size;
    s->path = *path;
    *data = NULL;
    *path = NULL;
    HMODULE pin = NULL; /* el hilo mantiene la DLL cargada hasta que termina */
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, (LPCWSTR)(void *)Worker, &pin);
    HANDLE thread = s->event ? CreateThread(NULL, 256 * 1024, Worker, s, 0, NULL) : NULL;
    if (!thread)
    {
        if (pin) FreeLibrary(pin);
        s->refs = 1;
        s->status = 2;
        s->error = ERR_MEMORY;
        *error = ERR_MEMORY;
        return s;
    }
    CloseHandle(thread);
    return s;
}

static void StopWorker(Shared *s)
{
    AcquireSRWLockExclusive(&s->lock);
    s->quit = 1;
    s->notify = NULL;
    ReleaseSRWLockExclusive(&s->lock);
    if (s->event) SetEvent(s->event);
    SharedRelease(s);
}

/* ------------------------------------------------------------------ objeto de vista previa */

typedef struct IPreviewHandlerVtbl
{
    IUnknownVtbl u;
    HRESULT(STDMETHODCALLTYPE *SetWindow)(void *, HWND, const RECT *);
    HRESULT(STDMETHODCALLTYPE *SetRect)(void *, const RECT *);
    HRESULT(STDMETHODCALLTYPE *DoPreview)(void *);
    HRESULT(STDMETHODCALLTYPE *Unload)(void *);
    HRESULT(STDMETHODCALLTYPE *SetFocus)(void *);
    HRESULT(STDMETHODCALLTYPE *QueryFocus)(void *, HWND *);
    HRESULT(STDMETHODCALLTYPE *TranslateAccelerator)(void *, MSG *);
} IPreviewHandlerVtbl;
typedef struct { IUnknownVtbl u; HRESULT(STDMETHODCALLTYPE *Initialize)(void *, IStream *, DWORD); } IInitializeWithStreamVtbl;
typedef struct { IUnknownVtbl u; HRESULT(STDMETHODCALLTYPE *Initialize)(void *, LPCWSTR, DWORD); } IInitializeWithFileVtbl;
typedef struct
{
    IUnknownVtbl u;
    HRESULT(STDMETHODCALLTYPE *SetSite)(void *, IUnknown *);
    HRESULT(STDMETHODCALLTYPE *GetSite)(void *, REFIID, void **);
} IObjectWithSiteVtbl;
typedef struct
{
    IUnknownVtbl u;
    HRESULT(STDMETHODCALLTYPE *GetWindow)(void *, HWND *);
    HRESULT(STDMETHODCALLTYPE *ContextSensitiveHelp)(void *, BOOL);
} IOleWindowVtbl;
typedef struct
{
    IUnknownVtbl u;
    HRESULT(STDMETHODCALLTYPE *SetBackgroundColor)(void *, COLORREF);
    HRESULT(STDMETHODCALLTYPE *SetFont)(void *, const LOGFONTW *);
    HRESULT(STDMETHODCALLTYPE *SetTextColor)(void *, COLORREF);
} IPreviewHandlerVisualsVtbl;

typedef struct Preview
{
    const IPreviewHandlerVtbl *vPH;
    const IInitializeWithStreamVtbl *vIS;
    const IInitializeWithFileVtbl *vIF;
    const IObjectWithSiteVtbl *vOS;
    const IOleWindowVtbl *vOW;
    const IPreviewHandlerVisualsVtbl *vVI;
    LONG refs;
    HWND parent, hwnd;
    RECT rect;
    BYTE *data;
    SIZE_T size;
    WCHAR *path;
    int initError;
    BOOL initialized;
    IUnknown *site;
    Shared *shared;
    /* copia de lo publicado por el hilo */
    int status, error, pageCount;
    const float *sizes;
    /* vista */
    int zoom, scrollX, scrollY, updatingBars;
    COLORREF back, text;
    HFONT font, bold;
    RECT minus, plus, fit;
} Preview;

static const int Zooms[] = {100, 125, 150, 200, 300};
#define ZOOM_STEPS ((int)(sizeof(Zooms) / sizeof(Zooms[0])))
#define PAD 10
#define CLASS_NAME L"PliegoPdfPreviewNativa"

#define OF(field, ptr) ((Preview *)((char *)(ptr) - offsetof(Preview, field)))

static ULONG PreviewAddRef(Preview *p) { return (ULONG)Inc(&p->refs); }
static void PreviewUnload(Preview *p);

static ULONG PreviewRelease(Preview *p)
{
    LONG left = Dec(&p->refs);
    if (left != 0) return (ULONG)left;
    PreviewUnload(p);
    if (p->site) p->site->lpVtbl->Release(p->site);
    Free(p);
    Dec(&g_objects);
    return 0;
}

static HRESULT PreviewQI(Preview *p, REFIID riid, void **out)
{
    if (!out) return E_POINTER;
    *out = NULL;
    if (SameGuid(riid, &IID_IUnknown_) || SameGuid(riid, &IID_IPreviewHandler_)) *out = &p->vPH;
    else if (SameGuid(riid, &IID_IInitializeWithStream_)) *out = &p->vIS;
    else if (SameGuid(riid, &IID_IInitializeWithFile_)) *out = &p->vIF;
    else if (SameGuid(riid, &IID_IObjectWithSite_)) *out = &p->vOS;
    else if (SameGuid(riid, &IID_IOleWindow_)) *out = &p->vOW;
    else if (SameGuid(riid, &IID_IPreviewHandlerVisuals_)) *out = &p->vVI;
    else return E_NOINTERFACE;
    PreviewAddRef(p);
    return S_OK;
}

#define THUNKS(field)                                                                                                  \
    static HRESULT STDMETHODCALLTYPE field##_QI(void *t, REFIID r, void **o) { return PreviewQI(OF(field, t), r, o); } \
    static ULONG STDMETHODCALLTYPE field##_AddRef(void *t) { return PreviewAddRef(OF(field, t)); }                    \
    static ULONG STDMETHODCALLTYPE field##_Release(void *t) { return PreviewRelease(OF(field, t)); }
THUNKS(vPH)
THUNKS(vIS)
THUNKS(vIF)
THUNKS(vOS)
THUNKS(vOW)
THUNKS(vVI)
#define UNK(field) {field##_QI, field##_AddRef, field##_Release}

/* ---------- dibujo */

static void ClientSize(Preview *p, int *w, int *h)
{
    RECT r = {0, 0, 0, 0};
    if (p->hwnd) GetClientRect(p->hwnd, &r);
    *w = Max(1, r.right - r.left);
    *h = Max(1, r.bottom - r.top);
}

static int PageWidth(Preview *p, int clientWidth)
{
    return Max(60, (clientWidth - 2 * PAD) * Zooms[p->zoom] / 100);
}

static int PageHeight(Preview *p, int index, int pageWidth)
{
    float w = p->sizes[2 * index], h = p->sizes[2 * index + 1];
    return Max(1, (int)(pageWidth * h / w + 0.5f));
}

static int TotalHeight(Preview *p, int pageWidth)
{
    if (p->status != 1) return 0;
    long long total = PAD;
    for (int i = 0; i < p->pageCount; i++) total += PageHeight(p, i, pageWidth) + PAD;
    return total > 0x7FFFFFF0LL ? 0x7FFFFFF0 : (int)total;
}

static void Fill(HDC dc, int l, int t, int r, int b, COLORREF color)
{
    RECT rc = {l, t, r, b};
    HBRUSH brush = CreateSolidBrush(color);
    FillRect(dc, &rc, brush);
    DeleteObject(brush);
}

static COLORREF Darker(COLORREF c, int percent)
{
    int r = (int)(c & 0xFF) * percent / 100, g = (int)((c >> 8) & 0xFF) * percent / 100, b = (int)((c >> 16) & 0xFF) * percent / 100;
    return RGB(r, g, b);
}

static void DrawPixels(HDC dc, const BYTE *px, int w, int h, int x, int y, int dw, int dh)
{
    BITMAPINFO info;
    memset(&info, 0, sizeof(info));
    info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    info.bmiHeader.biWidth = w;
    info.bmiHeader.biHeight = -h; /* de arriba abajo */
    info.bmiHeader.biPlanes = 1;
    info.bmiHeader.biBitCount = 32;
    info.bmiHeader.biCompression = BI_RGB;
    if (dw == w && dh == h)
        SetDIBitsToDevice(dc, x, y, (DWORD)w, (DWORD)h, 0, 0, 0, (UINT)h, px, &info, DIB_RGB_COLORS);
    else
    {
        SetStretchBltMode(dc, HALFTONE);
        StretchDIBits(dc, x, y, dw, dh, 0, 0, w, h, px, &info, DIB_RGB_COLORS, SRCCOPY);
    }
}

static void DrawMessage(Preview *p, HDC dc, int width, int height, LPCWSTR message)
{
    HGDIOBJ old = SelectObject(dc, p->font);
    SetTextColor(dc, p->text);
    RECT measure = {PAD * 2, 0, width - PAD * 2, height};
    DrawTextW(dc, message, -1, &measure, DT_CENTER | DT_WORDBREAK | DT_CALCRECT | DT_NOPREFIX);
    int textHeight = measure.bottom - measure.top;
    RECT box = {PAD * 2, Max(0, (height - textHeight) / 2), width - PAD * 2, height};
    DrawTextW(dc, message, -1, &box, DT_CENTER | DT_WORDBREAK | DT_NOPREFIX);
    SelectObject(dc, old);
}

static void DrawOverlay(Preview *p, HDC dc, int width, int height, int current)
{
    WCHAR info[96];
    wsprintfW(info, L"Página %d de %d  ·  %d %%", current + 1, p->pageCount, Zooms[p->zoom]);
    HGDIOBJ oldFont = SelectObject(dc, p->font);
    RECT measure = {0, 0, 0, 0};
    DrawTextW(dc, info, -1, &measure, DT_SINGLELINE | DT_CALCRECT | DT_NOPREFIX);
    int pad = 8, margin = 12, boxH = (measure.bottom - measure.top) + 8;
    RECT box = {width - margin - (measure.right - measure.left) - 2 * pad, height - margin - boxH, width - margin, height - margin};
    if (box.left < 4 || box.top < 4)
    {
        SelectObject(dc, oldFont);
        p->plus.right = p->plus.left = p->minus.right = p->minus.left = p->fit.right = p->fit.left = 0;
        return;
    }
    HBRUSH brush = CreateSolidBrush(RGB(0x1E, 0x32, 0x50));
    HGDIOBJ oldBrush = SelectObject(dc, brush);
    HGDIOBJ oldPen = SelectObject(dc, GetStockObject(NULL_PEN));
    RoundRect(dc, box.left, box.top, box.right, box.bottom, boxH, boxH);
    int gap = 6;
    RECT plus = {box.left - gap - boxH, box.top, box.left - gap, box.bottom};
    RECT minus = {plus.left - gap - boxH, box.top, plus.left - gap, box.bottom};
    RECT fit = {0, 0, 0, 0};
    if (p->zoom > 0)
    {
        fit.left = minus.left - gap - boxH;
        fit.right = minus.left - gap;
        fit.top = box.top;
        fit.bottom = box.bottom;
    }
    Ellipse(dc, plus.left, plus.top, plus.right, plus.bottom);
    Ellipse(dc, minus.left, minus.top, minus.right, minus.bottom);
    if (fit.right > fit.left) Ellipse(dc, fit.left, fit.top, fit.right, fit.bottom);
    SelectObject(dc, oldPen);
    SelectObject(dc, oldBrush);
    DeleteObject(brush);
    SetTextColor(dc, RGB(255, 255, 255));
    DrawTextW(dc, info, -1, &box, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
    SelectObject(dc, p->bold);
    DrawTextW(dc, L"+", -1, &plus, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
    DrawTextW(dc, L"−", -1, &minus, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
    if (fit.right > fit.left) DrawTextW(dc, L"↔", -1, &fit, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
    SelectObject(dc, oldFont);
    p->plus = plus;
    p->minus = minus;
    p->fit = fit;
}

static void Draw(Preview *p, HDC dc, int width, int height)
{
    Fill(dc, 0, 0, width, height, p->back);
    SetBkMode(dc, TRANSPARENT);
    if (p->status != 1)
    {
        LPCWSTR message = NULL;
        if (p->shared && p->status == 0) message = L"Cargando vista previa…";
        else if (p->status == 2 || p->initError) message = ErrorText(p->status == 2 ? p->error : p->initError);
        if (message) DrawMessage(p, dc, width, height, message);
        return;
    }

    Shared *s = p->shared;
    int pageWidth = PageWidth(p, width);
    int x = PAD - p->scrollX, y = PAD - p->scrollY;
    int current = 0, foundCurrent = 0, wanted = 0;
    Want wants[MAX_WANT];
    COLORREF shadow = Darker(p->back, 82);

    AcquireSRWLockExclusive(&s->lock);
    for (int i = 0; i < p->pageCount; i++)
    {
        int h = PageHeight(p, i, pageWidth);
        if (y >= height) /* la siguiente a las que se ven: se adelanta */
        {
            if (wanted < MAX_WANT && !FindTile(s, i, pageWidth, h))
            {
                Want w = {i, pageWidth, h};
                wants[wanted++] = w;
            }
            break;
        }
        if (!foundCurrent && y + h > height / 3)
        {
            current = i;
            foundCurrent = 1;
        }
        if (y + h > 0)
        {
            Fill(dc, x + 2, y + 2, x + pageWidth + 2, y + h + 2, shadow);
            Tile *t = FindTile(s, i, pageWidth, h);
            if (t)
                DrawPixels(dc, t->px, t->w, t->h, x, y, pageWidth, h);
            else
            {
                Tile *any = FindTile(s, i, -1, -1); /* a otro tamaño (al cambiar el ancho): mientras tanto, estirada */
                if (any) DrawPixels(dc, any->px, any->w, any->h, x, y, pageWidth, h);
                else Fill(dc, x, y, x + pageWidth, y + h, RGB(255, 255, 255));
                if (wanted < MAX_WANT - 1)
                {
                    Want w = {i, pageWidth, h};
                    wants[wanted++] = w;
                }
            }
        }
        y += h + PAD;
    }
    for (int i = 0; i < wanted; i++) s->want[i] = wants[i];
    s->wantCount = wanted;
    ReleaseSRWLockExclusive(&s->lock);
    if (wanted) SetEvent(s->event);

    DrawOverlay(p, dc, width, height, current);
}

static void PaintTo(Preview *p, HDC target)
{
    int width, height;
    ClientSize(p, &width, &height);
    HDC memory = CreateCompatibleDC(target);
    HBITMAP bitmap = memory ? CreateCompatibleBitmap(target, width, height) : NULL;
    if (!bitmap)
    {
        if (memory) DeleteDC(memory);
        Draw(p, target, width, height);
        return;
    }
    HGDIOBJ old = SelectObject(memory, bitmap);
    Draw(p, memory, width, height);
    BitBlt(target, 0, 0, width, height, memory, 0, 0, SRCCOPY);
    SelectObject(memory, old);
    DeleteObject(bitmap);
    DeleteDC(memory);
}

static void Redraw(Preview *p)
{
    if (p->hwnd) InvalidateRect(p->hwnd, NULL, FALSE);
}

/* La barra vertical está siempre (desactivada si no hace falta): así el ancho de la página no cambia solo */
static void UpdateBars(Preview *p)
{
    if (!p->hwnd || p->updatingBars) return;
    p->updatingBars = 1;
    int width, height;
    ClientSize(p, &width, &height);
    int pageWidth = PageWidth(p, width);
    int total = Max(1, TotalHeight(p, pageWidth));
    p->scrollY = Clamp(p->scrollY, 0, Max(0, total - height));
    SCROLLINFO v = {sizeof(SCROLLINFO), SIF_RANGE | SIF_PAGE | SIF_POS | SIF_DISABLENOSCROLL, 0, total - 1, (UINT)height, p->scrollY, 0};
    SetScrollInfo(p->hwnd, SB_VERT, &v, TRUE);

    int contentWidth = pageWidth + 2 * PAD;
    BOOL wide = p->status == 1 && p->zoom > 0 && contentWidth > width;
    p->scrollX = wide ? Clamp(p->scrollX, 0, contentWidth - width) : 0;
    SCROLLINFO h = {sizeof(SCROLLINFO), SIF_RANGE | SIF_PAGE | SIF_POS, 0, wide ? contentWidth - 1 : 0, (UINT)width, p->scrollX, 0};
    SetScrollInfo(p->hwnd, SB_HORZ, &h, TRUE);
    ShowScrollBar(p->hwnd, SB_HORZ, wide);
    p->updatingBars = 0;
}

static void ScrollTo(Preview *p, int y, int x)
{
    p->scrollY = y;
    p->scrollX = x;
    UpdateBars(p);
    Redraw(p);
}

static void SetZoom(Preview *p, int step, int atX, int atY)
{
    step = Clamp(step, 0, ZOOM_STEPS - 1);
    if (step == p->zoom || p->status != 1) return;
    int width, height;
    ClientSize(p, &width, &height);
    int oldWidth = PageWidth(p, width);
    double fy = (p->scrollY + atY) / (double)Max(1, TotalHeight(p, oldWidth));
    double fx = (p->scrollX + atX) / (double)Max(1, oldWidth + 2 * PAD);
    p->zoom = step;
    UpdateBars(p); /* puede aparecer la barra horizontal */
    ClientSize(p, &width, &height);
    int newWidth = PageWidth(p, width);
    ScrollTo(p, (int)(fy * TotalHeight(p, newWidth)) - atY, (int)(fx * (newWidth + 2 * PAD)) - atX);
}

/* Pide al hilo las páginas que se ven (y la siguiente) sin esperar a pintar: así empiezan a dibujarse
   en cuanto el PDF está abierto o cambia el tamaño, aunque la ventana aún no se haya pintado */
static void RequestPages(Preview *p)
{
    if (p->status != 1 || !p->shared || !p->hwnd) return;
    Shared *s = p->shared;
    int width, height;
    ClientSize(p, &width, &height);
    int pageWidth = PageWidth(p, width);
    int y = PAD - p->scrollY, wanted = 0;
    Want wants[MAX_WANT];
    AcquireSRWLockExclusive(&s->lock);
    for (int i = 0; i < p->pageCount && wanted < MAX_WANT; i++)
    {
        int h = PageHeight(p, i, pageWidth);
        BOOL visible = y + h > 0 && y < height;
        if ((visible || y >= height) && !FindTile(s, i, pageWidth, h))
        {
            Want w = {i, pageWidth, h};
            wants[wanted++] = w;
        }
        if (y >= height) break;
        y += h + PAD;
    }
    for (int i = 0; i < wanted; i++) s->want[i] = wants[i];
    s->wantCount = wanted;
    ReleaseSRWLockExclusive(&s->lock);
    if (wanted) SetEvent(s->event);
}

static void ApplyStatus(Preview *p)
{
    if (!p->shared) return;
    AcquireSRWLockExclusive(&p->shared->lock);
    p->status = p->shared->status;
    p->error = p->shared->error;
    p->pageCount = p->shared->pageCount;
    p->sizes = p->shared->sizes;
    ReleaseSRWLockExclusive(&p->shared->lock);
    UpdateBars(p);
    RequestPages(p);
    Redraw(p);
}

static void OnScroll(Preview *p, int bar, int code)
{
    int width, height;
    ClientSize(p, &width, &height);
    SCROLLINFO info = {sizeof(SCROLLINFO), SIF_TRACKPOS, 0, 0, 0, 0, 0};
    GetScrollInfo(p->hwnd, bar, &info);
    int view = bar == SB_VERT ? height : width;
    int current = bar == SB_VERT ? p->scrollY : p->scrollX;
    int line = 40, next = current;
    switch (code)
    {
    case SB_LINEUP: next = current - line; break;
    case SB_LINEDOWN: next = current + line; break;
    case SB_PAGEUP: next = current - (view - line); break;
    case SB_PAGEDOWN: next = current + (view - line); break;
    case SB_THUMBTRACK:
    case SB_THUMBPOSITION: next = info.nTrackPos; break;
    case SB_TOP: next = 0; break;
    case SB_BOTTOM: next = 0x3FFFFFFF; break;
    }
    if (bar == SB_VERT) ScrollTo(p, next, p->scrollX);
    else ScrollTo(p, p->scrollY, next);
}

static BOOL OnKey(Preview *p, int key)
{
    int width, height;
    ClientSize(p, &width, &height);
    switch (key)
    {
    case VK_ADD: case VK_OEM_PLUS: SetZoom(p, p->zoom + 1, width / 2, height / 2); return TRUE;
    case VK_SUBTRACT: case VK_OEM_MINUS: SetZoom(p, p->zoom - 1, width / 2, height / 2); return TRUE;
    case 0x30: case 0x60: SetZoom(p, 0, width / 2, height / 2); return TRUE;
    case VK_DOWN: ScrollTo(p, p->scrollY + 40, p->scrollX); return TRUE;
    case VK_UP: ScrollTo(p, p->scrollY - 40, p->scrollX); return TRUE;
    case VK_RIGHT: ScrollTo(p, p->scrollY, p->scrollX + 40); return TRUE;
    case VK_LEFT: ScrollTo(p, p->scrollY, p->scrollX - 40); return TRUE;
    case VK_NEXT: ScrollTo(p, p->scrollY + height - 40, p->scrollX); return TRUE;
    case VK_PRIOR: ScrollTo(p, p->scrollY - height + 40, p->scrollX); return TRUE;
    case VK_HOME: ScrollTo(p, 0, p->scrollX); return TRUE;
    case VK_END: ScrollTo(p, 0x3FFFFFFF, p->scrollX); return TRUE;
    }
    return FALSE;
}

static BOOL Inside(const RECT *r, int x, int y) { return r->right > r->left && x >= r->left && x < r->right && y >= r->top && y < r->bottom; }

static LRESULT WINAPI WndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
    Preview *p = (Preview *)GetWindowLongPtrW(hwnd, GWLP_USERDATA);
    if (msg == WM_NCCREATE)
    {
        p = (Preview *)((CREATESTRUCTW *)lParam)->lpCreateParams;
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, (LONG_PTR)p);
        if (p) p->hwnd = hwnd;
    }
    if (!p) return DefWindowProcW(hwnd, msg, wParam, lParam);
    int width, height;
    switch (msg)
    {
    case WM_ERASEBKGND:
        return 1; /* todo se pinta en WM_PAINT, sin parpadeo */
    case WM_PAINT:
    {
        PAINTSTRUCT ps;
        HDC dc = BeginPaint(hwnd, &ps);
        if (dc) PaintTo(p, dc);
        EndPaint(hwnd, &ps);
        return 0;
    }
    case WM_PRINTCLIENT:
        PaintTo(p, (HDC)wParam);
        return 0;
    case WM_SIZE:
        UpdateBars(p);
        RequestPages(p);
        Redraw(p);
        return 0;
    case WM_APP_STATUS:
        ApplyStatus(p);
        return 0;
    case WM_APP_PAGE:
        Redraw(p);
        return 0;
    case WM_VSCROLL:
        OnScroll(p, SB_VERT, LOWORD(wParam));
        return 0;
    case WM_HSCROLL:
        OnScroll(p, SB_HORZ, LOWORD(wParam));
        return 0;
    case WM_MOUSEWHEEL:
    {
        int delta = GET_WHEEL_DELTA_WPARAM(wParam);
        POINT pt = {GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam)};
        ScreenToClient(hwnd, &pt);
        if (GetKeyState(VK_CONTROL) & 0x8000) SetZoom(p, p->zoom + (delta > 0 ? 1 : -1), pt.x, pt.y);
        else ScrollTo(p, p->scrollY - delta * 100 / 120, p->scrollX);
        return 0;
    }
    case WM_MOUSEHWHEEL:
        ScrollTo(p, p->scrollY, p->scrollX + GET_WHEEL_DELTA_WPARAM(wParam) * 100 / 120);
        return 0;
    case WM_MOUSEACTIVATE:
        return MA_ACTIVATE;
    case WM_LBUTTONDOWN:
        SetFocus(hwnd);
        return 0;
    case WM_LBUTTONUP:
    {
        int x = GET_X_LPARAM(lParam), y = GET_Y_LPARAM(lParam);
        ClientSize(p, &width, &height);
        if (Inside(&p->minus, x, y)) SetZoom(p, p->zoom - 1, width / 2, height / 2);
        else if (Inside(&p->plus, x, y)) SetZoom(p, p->zoom + 1, width / 2, height / 2);
        else if (Inside(&p->fit, x, y)) SetZoom(p, 0, width / 2, height / 2);
        return 0;
    }
    case WM_LBUTTONDBLCLK:
    {
        int x = GET_X_LPARAM(lParam), y = GET_Y_LPARAM(lParam);
        if (!Inside(&p->minus, x, y) && !Inside(&p->plus, x, y) && !Inside(&p->fit, x, y)) SetZoom(p, p->zoom == 0 ? 3 : 0, x, y);
        return 0;
    }
    case WM_GETDLGCODE:
        return DLGC_WANTARROWS | DLGC_WANTCHARS;
    case WM_KEYDOWN:
        if (OnKey(p, (int)wParam)) return 0;
        break;
    case WM_NCDESTROY:
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
        p->hwnd = NULL;
        break;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

static BOOL g_classRegistered;

static void EnsureWindow(Preview *p)
{
    if (p->hwnd || !p->parent || !IsWindow(p->parent)) return;
    if (!g_classRegistered)
    {
        WNDCLASSEXW wc;
        memset(&wc, 0, sizeof(wc));
        wc.cbSize = sizeof(wc);
        wc.style = CS_DBLCLKS;
        wc.lpfnWndProc = WndProc;
        wc.hInstance = g_module;
        wc.hCursor = LoadCursorW(NULL, IDC_ARROW);
        wc.lpszClassName = CLASS_NAME;
        RegisterClassExW(&wc); /* si ya existía da error y no importa */
        g_classRegistered = TRUE;
    }
    if (!p->font) p->font = CreateFontW(-13, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, L"Segoe UI");
    if (!p->bold) p->bold = CreateFontW(-16, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 5, 0, L"Segoe UI");
    CreateWindowExW(WS_EX_NOPARENTNOTIFY, CLASS_NAME, L"Pliego", WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN | WS_VSCROLL,
                    p->rect.left, p->rect.top, Max(1, p->rect.right - p->rect.left), Max(1, p->rect.bottom - p->rect.top),
                    p->parent, NULL, g_module, p);
    if (!p->hwnd) return;
    if (p->shared)
    {
        AcquireSRWLockExclusive(&p->shared->lock);
        p->shared->notify = p->hwnd;
        ReleaseSRWLockExclusive(&p->shared->lock);
    }
    ApplyStatus(p);
    UpdateBars(p);
}

static void PreviewUnload(Preview *p)
{
    if (p->shared)
    {
        StopWorker(p->shared);
        p->shared = NULL;
    }
    if (p->hwnd)
    {
        HWND hwnd = p->hwnd;
        ShowWindow(hwnd, SW_HIDE);
        DestroyWindow(hwnd);
        p->hwnd = NULL;
    }
    if (p->font) DeleteObject(p->font);
    if (p->bold) DeleteObject(p->bold);
    p->font = p->bold = NULL;
    Free(p->data);
    Free(p->path);
    p->data = NULL;
    p->path = NULL;
    p->size = 0;
    p->initialized = FALSE;
    p->initError = 0;
    p->status = p->error = p->pageCount = 0;
    p->sizes = NULL;
    p->zoom = p->scrollX = p->scrollY = 0;
}

/* IPreviewHandler */
static HRESULT STDMETHODCALLTYPE PH_SetWindow(void *t, HWND parent, const RECT *rect)
{
    Preview *p = OF(vPH, t);
    p->parent = parent;
    if (rect) p->rect = *rect;
    if (p->hwnd)
    {
        if (parent && IsWindow(parent)) SetParent(p->hwnd, parent);
        MoveWindow(p->hwnd, p->rect.left, p->rect.top, Max(1, p->rect.right - p->rect.left), Max(1, p->rect.bottom - p->rect.top), TRUE);
    }
    else if (p->shared || p->initError)
        EnsureWindow(p); /* DoPreview llegó antes que la ventana */
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE PH_SetRect(void *t, const RECT *rect)
{
    Preview *p = OF(vPH, t);
    if (!rect) return E_INVALIDARG;
    p->rect = *rect;
    if (p->hwnd) MoveWindow(p->hwnd, rect->left, rect->top, Max(1, rect->right - rect->left), Max(1, rect->bottom - rect->top), TRUE);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE PH_DoPreview(void *t)
{
    Preview *p = OF(vPH, t);
    if (!p->shared && !p->initError)
    {
        if (p->data || p->path)
            p->shared = StartWorker(&p->data, p->size, &p->path, &p->initError);
        else
            p->initError = ERR_EMPTY;
    }
    EnsureWindow(p);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE PH_Unload(void *t)
{
    PreviewUnload(OF(vPH, t));
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE PH_SetFocus(void *t)
{
    Preview *p = OF(vPH, t);
    if (p->hwnd) SetFocus(p->hwnd);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE PH_QueryFocus(void *t, HWND *out)
{
    (void)t;
    if (!out) return E_INVALIDARG;
    *out = GetFocus();
    return *out ? S_OK : E_FAIL;
}

static HRESULT STDMETHODCALLTYPE PH_TranslateAccelerator(void *t, MSG *msg)
{
    (void)t;
    (void)msg;
    return S_FALSE; /* el Explorador se encarga */
}

/* IInitializeWithStream / IInitializeWithFile */
static HRESULT STDMETHODCALLTYPE IS_Initialize(void *t, IStream *stream, DWORD mode)
{
    Preview *p = OF(vIS, t);
    (void)mode;
    if (!stream) return E_INVALIDARG;
    if (p->initialized) return HRESULT_ALREADY_INITIALIZED;
    p->initialized = TRUE;
    p->initError = ReadStream(stream, &p->data, &p->size);
    return S_OK; /* si falla, la vista previa lo explica en vez de quedarse en blanco */
}

static HRESULT STDMETHODCALLTYPE IF_Initialize(void *t, LPCWSTR path, DWORD mode)
{
    Preview *p = OF(vIF, t);
    (void)mode;
    if (!path) return E_INVALIDARG;
    if (p->initialized) return HRESULT_ALREADY_INITIALIZED;
    p->initialized = TRUE;
    p->path = DupW(path);
    if (!p->path) p->initError = ERR_MEMORY;
    return S_OK;
}

/* IObjectWithSite */
static HRESULT STDMETHODCALLTYPE OS_SetSite(void *t, IUnknown *site)
{
    Preview *p = OF(vOS, t);
    if (site) site->lpVtbl->AddRef(site);
    if (p->site) p->site->lpVtbl->Release(p->site);
    p->site = site;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE OS_GetSite(void *t, REFIID riid, void **out)
{
    Preview *p = OF(vOS, t);
    if (!out) return E_POINTER;
    *out = NULL;
    if (!p->site) return E_FAIL;
    return p->site->lpVtbl->QueryInterface(p->site, riid, out);
}

/* IOleWindow */
static HRESULT STDMETHODCALLTYPE OW_GetWindow(void *t, HWND *out)
{
    Preview *p = OF(vOW, t);
    if (!out) return E_INVALIDARG;
    *out = p->hwnd;
    return p->hwnd ? S_OK : E_FAIL;
}

static HRESULT STDMETHODCALLTYPE OW_ContextSensitiveHelp(void *t, BOOL enter)
{
    (void)t;
    (void)enter;
    return E_NOTIMPL;
}

/* IPreviewHandlerVisuals: colores del Explorador (claro u oscuro) */
static HRESULT STDMETHODCALLTYPE VI_SetBackgroundColor(void *t, COLORREF color)
{
    Preview *p = OF(vVI, t);
    p->back = color;
    Redraw(p);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE VI_SetFont(void *t, const LOGFONTW *font)
{
    (void)t;
    (void)font;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE VI_SetTextColor(void *t, COLORREF color)
{
    Preview *p = OF(vVI, t);
    p->text = color;
    Redraw(p);
    return S_OK;
}

static const IPreviewHandlerVtbl PreviewHandlerVtbl = {UNK(vPH), PH_SetWindow, PH_SetRect, PH_DoPreview, PH_Unload, PH_SetFocus, PH_QueryFocus, PH_TranslateAccelerator};
static const IInitializeWithStreamVtbl PreviewStreamVtbl = {UNK(vIS), IS_Initialize};
static const IInitializeWithFileVtbl PreviewFileVtbl = {UNK(vIF), IF_Initialize};
static const IObjectWithSiteVtbl PreviewSiteVtbl = {UNK(vOS), OS_SetSite, OS_GetSite};
static const IOleWindowVtbl PreviewWindowVtbl = {UNK(vOW), OW_GetWindow, OW_ContextSensitiveHelp};
static const IPreviewHandlerVisualsVtbl PreviewVisualsVtbl = {UNK(vVI), VI_SetBackgroundColor, VI_SetFont, VI_SetTextColor};

static HRESULT CreatePreview(REFIID riid, void **out)
{
    Preview *p = (Preview *)Alloc(sizeof(Preview));
    if (!p) return E_OUTOFMEMORY;
    p->vPH = &PreviewHandlerVtbl;
    p->vIS = &PreviewStreamVtbl;
    p->vIF = &PreviewFileVtbl;
    p->vOS = &PreviewSiteVtbl;
    p->vOW = &PreviewWindowVtbl;
    p->vVI = &PreviewVisualsVtbl;
    p->refs = 1;
    p->back = RGB(0xE3, 0xE7, 0xEC);
    p->text = RGB(60, 60, 60);
    Inc(&g_objects);
    HRESULT hr = PreviewQI(p, riid, out);
    PreviewRelease(p);
    return hr;
}

/* ------------------------------------------------------------------ miniaturas (iconos del Explorador) */

typedef struct
{
    IUnknownVtbl u;
    HRESULT(STDMETHODCALLTYPE *GetThumbnail)(void *, UINT, HBITMAP *, DWORD *);
} IThumbnailProviderVtbl;

typedef struct Thumb
{
    const IThumbnailProviderVtbl *vTP;
    const IInitializeWithStreamVtbl *vTS;
    LONG refs;
    BYTE *data;
    SIZE_T size;
    BOOL initialized;
} Thumb;

#define TOF(field, ptr) ((Thumb *)((char *)(ptr) - offsetof(Thumb, field)))

static ULONG ThumbAddRef(Thumb *t) { return (ULONG)Inc(&t->refs); }
static ULONG ThumbRelease(Thumb *t)
{
    LONG left = Dec(&t->refs);
    if (left != 0) return (ULONG)left;
    Free(t->data);
    Free(t);
    Dec(&g_objects);
    return 0;
}

static HRESULT ThumbQI(Thumb *t, REFIID riid, void **out)
{
    if (!out) return E_POINTER;
    *out = NULL;
    if (SameGuid(riid, &IID_IUnknown_) || SameGuid(riid, &IID_IThumbnailProvider_)) *out = &t->vTP;
    else if (SameGuid(riid, &IID_IInitializeWithStream_)) *out = &t->vTS;
    else return E_NOINTERFACE;
    ThumbAddRef(t);
    return S_OK;
}

#define TTHUNKS(field)                                                                                                \
    static HRESULT STDMETHODCALLTYPE field##_QI(void *x, REFIID r, void **o) { return ThumbQI(TOF(field, x), r, o); } \
    static ULONG STDMETHODCALLTYPE field##_AddRef(void *x) { return ThumbAddRef(TOF(field, x)); }                    \
    static ULONG STDMETHODCALLTYPE field##_Release(void *x) { return ThumbRelease(TOF(field, x)); }
TTHUNKS(vTP)
TTHUNKS(vTS)

static HRESULT STDMETHODCALLTYPE TS_Initialize(void *x, IStream *stream, DWORD mode)
{
    Thumb *t = TOF(vTS, x);
    (void)mode;
    if (!stream) return E_INVALIDARG;
    if (t->initialized) return HRESULT_ALREADY_INITIALIZED;
    t->initialized = TRUE;
    return ReadStream(stream, &t->data, &t->size) == 0 ? S_OK : E_FAIL;
}

static HRESULT STDMETHODCALLTYPE TP_GetThumbnail(void *x, UINT cx, HBITMAP *out, DWORD *alpha)
{
    Thumb *t = TOF(vTP, x);
    if (!out) return E_POINTER;
    *out = NULL;
    if (alpha) *alpha = 1; /* WTSAT_RGB */
    if (!t->data || cx == 0) return E_FAIL;
    if (cx > 2560) cx = 2560;
    HRESULT hr = E_FAIL;
    AcquireSRWLockExclusive(&g_pdfLock);
    if (PdfiumReady())
    {
        FPDF_DOCUMENT doc = P.LoadMemDocument64(t->data, t->size, NULL);
        if (doc)
        {
            double pw = 0, ph = 0;
            if (P.GetPageCount(doc) > 0 && P.GetPageSizeByIndex(doc, 0, &pw, &ph) && pw > 1 && ph > 1)
            {
                double scale = cx / (pw > ph ? pw : ph);
                int w = Max(1, (int)(pw * scale + 0.5)), h = Max(1, (int)(ph * scale + 0.5));
                BITMAPINFO info;
                memset(&info, 0, sizeof(info));
                info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
                info.bmiHeader.biWidth = w;
                info.bmiHeader.biHeight = -h;
                info.bmiHeader.biPlanes = 1;
                info.bmiHeader.biBitCount = 32;
                info.bmiHeader.biCompression = BI_RGB;
                void *bits = NULL;
                HBITMAP bitmap = CreateDIBSection(NULL, &info, DIB_RGB_COLORS, &bits, NULL, 0);
                FormInfo formInfo;
                memset(&formInfo, 0, sizeof(formInfo));
                formInfo.version = 1;
                FPDF_FORMHANDLE form = P.InitFormFillEnvironment(doc, &formInfo);
                if (bitmap && bits && DrawPage(doc, form, 0, bits, w, h, FPDF_ANNOT))
                {
                    *out = bitmap;
                    bitmap = NULL;
                    hr = S_OK;
                }
                if (form) P.ExitFormFillEnvironment(form);
                if (bitmap) DeleteObject(bitmap);
            }
            P.CloseDocument(doc);
        }
    }
    ReleaseSRWLockExclusive(&g_pdfLock);
    return hr;
}

static const IThumbnailProviderVtbl ThumbProviderVtbl = {UNK(vTP), TP_GetThumbnail};
static const IInitializeWithStreamVtbl ThumbStreamVtbl = {UNK(vTS), TS_Initialize};

static HRESULT CreateThumb(REFIID riid, void **out)
{
    Thumb *t = (Thumb *)Alloc(sizeof(Thumb));
    if (!t) return E_OUTOFMEMORY;
    t->vTP = &ThumbProviderVtbl;
    t->vTS = &ThumbStreamVtbl;
    t->refs = 1;
    Inc(&g_objects);
    HRESULT hr = ThumbQI(t, riid, out);
    ThumbRelease(t);
    return hr;
}

/* ------------------------------------------------------------------ fábricas COM y exportaciones */

typedef struct
{
    IUnknownVtbl u;
    HRESULT(STDMETHODCALLTYPE *CreateInstance)(void *, IUnknown *, REFIID, void **);
    HRESULT(STDMETHODCALLTYPE *LockServer)(void *, BOOL);
} IClassFactoryVtbl;
typedef struct { const IClassFactoryVtbl *lpVtbl; HRESULT (*create)(REFIID, void **); } Factory;

static HRESULT STDMETHODCALLTYPE CF_QI(void *t, REFIID riid, void **out)
{
    if (!out) return E_POINTER;
    if (SameGuid(riid, &IID_IUnknown_) || SameGuid(riid, &IID_IClassFactory_))
    {
        *out = t;
        return S_OK;
    }
    *out = NULL;
    return E_NOINTERFACE;
}
static ULONG STDMETHODCALLTYPE CF_AddRef(void *t) { (void)t; return 2; }
static ULONG STDMETHODCALLTYPE CF_Release(void *t) { (void)t; return 1; }
static HRESULT STDMETHODCALLTYPE CF_CreateInstance(void *t, IUnknown *outer, REFIID riid, void **out)
{
    if (!out) return E_POINTER;
    *out = NULL;
    if (outer) return CLASS_E_NOAGGREGATION;
    return ((Factory *)t)->create(riid, out);
}
static HRESULT STDMETHODCALLTYPE CF_LockServer(void *t, BOOL lock)
{
    (void)t;
    if (lock) Inc(&g_objects);
    else Dec(&g_objects);
    return S_OK;
}

static const IClassFactoryVtbl FactoryVtbl = {{CF_QI, CF_AddRef, CF_Release}, CF_CreateInstance, CF_LockServer};
static Factory PreviewFactory = {&FactoryVtbl, CreatePreview};
static Factory ThumbFactory = {&FactoryVtbl, CreateThumb};

__declspec(dllexport) HRESULT STDMETHODCALLTYPE DllGetClassObject(REFCLSID clsid, REFIID riid, void **out)
{
    if (!out) return E_POINTER;
    *out = NULL;
    if (SameGuid(clsid, &CLSID_Preview)) return CF_QI(&PreviewFactory, riid, out);
    if (SameGuid(clsid, &CLSID_Thumbnail)) return CF_QI(&ThumbFactory, riid, out);
    return CLASS_E_CLASSNOTAVAILABLE;
}

/* Nunca se descarga: la clase de ventana y los hilos de dibujo dependen de esta DLL */
__declspec(dllexport) HRESULT STDMETHODCALLTYPE DllCanUnloadNow(void)
{
    return S_FALSE;
}

/* Versión, para comprobar qué componente está instalado */
__declspec(dllexport) int STDMETHODCALLTYPE PliegoPreviewVersion(void)
{
    return 10100; /* 1.1.0: dibuja firmas y formularios */
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, void *reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_module = instance;
        DisableThreadLibraryCalls(instance);
    }
    return TRUE;
}
