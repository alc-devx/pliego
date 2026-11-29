/*
 * Prueba de la vista previa nativa sin el Explorador: carga PliegoPreview.dll como lo hace Windows (COM),
 * mide cuánto tarda cada llamada que el Explorador espera y guarda lo que se ve (BMP) para comprobarlo.
 *
 *   prueba_vista.exe <PliegoPreview.dll> <carpeta de salida> <pdf> [pdf...]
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

__declspec(dllimport) HMODULE WINAPI LoadLibraryW(LPCWSTR);
__declspec(dllimport) BOOL WINAPI WriteFile(HANDLE, const void *, DWORD, DWORD *, void *);
__declspec(dllimport) HANDLE WINAPI GetStdHandle(DWORD);
__declspec(dllimport) void WINAPI ExitProcess(UINT);
__declspec(dllimport) BOOL WINAPI QueryPerformanceCounter(LONGLONG *);
__declspec(dllimport) BOOL WINAPI QueryPerformanceFrequency(LONGLONG *);
__declspec(dllimport) LPWSTR WINAPI GetCommandLineW(void);
__declspec(dllimport) void WINAPI Sleep(DWORD);
__declspec(dllimport) LPWSTR *WINAPI CommandLineToArgvW(LPCWSTR, int *);
__declspec(dllimport) int __cdecl wsprintfA(char *, const char *, ...);
__declspec(dllimport) BOOL WINAPI PeekMessageW(MSG *, HWND, UINT, UINT, UINT);
__declspec(dllimport) BOOL WINAPI TranslateMessage(const MSG *);
__declspec(dllimport) LRESULT WINAPI DispatchMessageW(const MSG *);
__declspec(dllimport) LRESULT WINAPI SendMessageW(HWND, UINT, WPARAM, LPARAM);

#define PM_REMOVE 1
#define STD_OUTPUT_HANDLE ((DWORD)-11)
#define CREATE_ALWAYS 2
#define GENERIC_WRITE 0x40000000
#define WS_OVERLAPPEDWINDOW 0x00CF0000L
#define PRF_CLIENT 4

typedef struct { HRESULT(STDMETHODCALLTYPE *QI)(void *, REFIID, void **); ULONG(STDMETHODCALLTYPE *AddRef)(void *); ULONG(STDMETHODCALLTYPE *Release)(void *); } Unk;
typedef struct { Unk u; HRESULT(STDMETHODCALLTYPE *CreateInstance)(void *, void *, REFIID, void **); HRESULT(STDMETHODCALLTYPE *LockServer)(void *, BOOL); } CFVtbl;
typedef struct { Unk u; HRESULT(STDMETHODCALLTYPE *SetWindow)(void *, HWND, const RECT *); HRESULT(STDMETHODCALLTYPE *SetRect)(void *, const RECT *);
                 HRESULT(STDMETHODCALLTYPE *DoPreview)(void *); HRESULT(STDMETHODCALLTYPE *Unload)(void *); } PHVtbl;
typedef struct { Unk u; HRESULT(STDMETHODCALLTYPE *Initialize)(void *, void *, DWORD); } InitVtbl;
typedef struct { Unk u; HRESULT(STDMETHODCALLTYPE *GetWindow)(void *, HWND *); } OWVtbl;
typedef struct { Unk u; HRESULT(STDMETHODCALLTYPE *GetThumbnail)(void *, UINT, HBITMAP *, DWORD *); } TPVtbl;
typedef struct { const void *vtbl; } Obj;
#define V(obj, type) ((const type *)((Obj *)(obj))->vtbl)

static const CLSID CLSID_Preview = {0xec86a08a, 0x62ac, 0x4cfb, {0x9c, 0x5b, 0x4d, 0x95, 0x68, 0xb3, 0x84, 0x6c}};
static const CLSID CLSID_Thumbnail = {0x2871c3f5, 0x4e93, 0x4f9e, {0xb1, 0xa7, 0xb8, 0x29, 0xdb, 0xbb, 0x1f, 0x53}};
static const IID IID_IClassFactory_ = {0x00000001, 0, 0, {0xC0, 0, 0, 0, 0, 0, 0, 0x46}};
static const IID IID_IUnknown_ = {0x00000000, 0, 0, {0xC0, 0, 0, 0, 0, 0, 0, 0x46}};
static const IID IID_IStream_ = {0x0000000c, 0, 0, {0xC0, 0, 0, 0, 0, 0, 0, 0x46}};
static const IID IID_IPreviewHandler_ = {0x8895b1c6, 0xb41f, 0x4c1c, {0xa5, 0x62, 0x0d, 0x56, 0x42, 0x50, 0x83, 0x6f}};
static const IID IID_IInitializeWithStream_ = {0xb824b49d, 0x22ac, 0x4161, {0xac, 0x8a, 0x99, 0x16, 0xe8, 0xfa, 0x3f, 0x7f}};
static const IID IID_IInitializeWithFile_ = {0xb7d14566, 0x0509, 0x4cce, {0xa7, 0x1f, 0x0a, 0x55, 0x42, 0x33, 0xbd, 0x9b}};
static const IID IID_IOleWindow_ = {0x00000114, 0, 0, {0xC0, 0, 0, 0, 0, 0, 0, 0x46}};
static const IID IID_IThumbnailProvider_ = {0xe357fccd, 0xa995, 0x4576, {0xb0, 0x1f, 0x23, 0x46, 0x30, 0x15, 0x4e, 0x96}};

static HANDLE g_out;
static LONGLONG g_freq;
static int g_failures;

static void Print(const char *text)
{
    DWORD written;
    int n = 0;
    while (text[n]) n++;
    WriteFile(g_out, text, (DWORD)n, &written, NULL);
}

static LONGLONG Now(void)
{
    LONGLONG t;
    QueryPerformanceCounter(&t);
    return t;
}
static int Micros(LONGLONG since) { return (int)((Now() - since) * 1000000 / g_freq); }

static void Check(const char *name, BOOL ok, int micros)
{
    char line[300];
    wsprintfA(line, "%s %s (%d.%03d ms)\r\n", ok ? "PASS" : "FAIL", name, micros / 1000, micros % 1000);
    Print(line);
    if (!ok) g_failures++;
}

static BOOL SameGuid(const GUID *a, const GUID *b)
{
    const BYTE *x = (const BYTE *)a, *y = (const BYTE *)b;
    for (int i = 0; i < 16; i++)
        if (x[i] != y[i]) return FALSE;
    return TRUE;
}

/* ---------- IStream de memoria (como el que da el Explorador) */
typedef struct { const void *vtbl; LONG refs; const BYTE *data; SIZE_T size, pos; } MemStream;
static HRESULT STDMETHODCALLTYPE MS_QI(void *t, REFIID r, void **o)
{
    if (SameGuid(r, &IID_IUnknown_) || SameGuid(r, &IID_IStream_)) { *o = t; ((MemStream *)t)->refs++; return S_OK; }
    *o = NULL;
    return E_NOINTERFACE;
}
static ULONG STDMETHODCALLTYPE MS_AddRef(void *t) { return (ULONG)++((MemStream *)t)->refs; }
static ULONG STDMETHODCALLTYPE MS_Release(void *t) { return (ULONG)--((MemStream *)t)->refs; }
static HRESULT STDMETHODCALLTYPE MS_Read(void *t, void *buffer, ULONG cb, ULONG *read)
{
    MemStream *s = (MemStream *)t;
    SIZE_T left = s->size - s->pos, n = cb < left ? cb : left;
    memcpy(buffer, s->data + s->pos, n);
    s->pos += n;
    if (read) *read = (ULONG)n;
    return n < cb ? S_FALSE : S_OK;
}
static HRESULT STDMETHODCALLTYPE MS_NotImpl(void *t) { return E_NOTIMPL; }
static const void *MemStreamVtbl[14] = {(void *)MS_QI, (void *)MS_AddRef, (void *)MS_Release, (void *)MS_Read,
                                         (void *)MS_NotImpl, (void *)MS_NotImpl, (void *)MS_NotImpl, (void *)MS_NotImpl, (void *)MS_NotImpl,
                                         (void *)MS_NotImpl, (void *)MS_NotImpl, (void *)MS_NotImpl, (void *)MS_NotImpl, (void *)MS_NotImpl};

/* ---------- archivos */
static BYTE *ReadAll(LPCWSTR path, SIZE_T *size)
{
    HANDLE f = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (f == INVALID_HANDLE_VALUE) return NULL;
    LONGLONG length = 0;
    GetFileSizeEx(f, &length);
    BYTE *data = (BYTE *)HeapAlloc(GetProcessHeap(), 0, (SIZE_T)length + 1);
    DWORD read = 0;
    if (data) ReadFile(f, data, (DWORD)length, &read, NULL);
    CloseHandle(f);
    *size = read;
    return data;
}

static void SaveBitmap(LPCWSTR path, const BYTE *bits, int w, int h)
{
    BYTE header[54];
    memset(header, 0, sizeof(header));
    DWORD pixels = (DWORD)w * h * 4, total = 54 + pixels;
    header[0] = 'B';
    header[1] = 'M';
    *(DWORD *)(header + 2) = total;
    *(DWORD *)(header + 10) = 54;
    *(DWORD *)(header + 14) = 40;
    *(LONG *)(header + 18) = w;
    *(LONG *)(header + 22) = -h;
    *(WORD *)(header + 26) = 1;
    *(WORD *)(header + 28) = 32;
    HANDLE f = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (f == INVALID_HANDLE_VALUE) return;
    DWORD written;
    WriteFile(f, header, 54, &written, NULL);
    WriteFile(f, bits, pixels, &written, NULL);
    CloseHandle(f);
}

static void Join(WCHAR *dest, LPCWSTR folder, LPCWSTR name)
{
    int n = 0;
    while (folder[n]) { dest[n] = folder[n]; n++; }
    dest[n++] = L'\\';
    for (int i = 0; name[i]; i++) dest[n++] = name[i];
    dest[n] = 0;
}

static void Pump(int ms)
{
    LONGLONG start = Now();
    MSG msg;
    while (Micros(start) < ms * 1000)
    {
        while (PeekMessageW(&msg, NULL, 0, 0, PM_REMOVE))
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
        Sleep(5);
    }
}

static HRESULT (STDMETHODCALLTYPE *g_getClassObject)(REFCLSID, REFIID, void **);

static void *Create(const CLSID *clsid, const IID *iid)
{
    void *factory = NULL, *obj = NULL;
    if (g_getClassObject(clsid, &IID_IClassFactory_, &factory) < 0 || !factory) return NULL;
    V(factory, CFVtbl)->CreateInstance(factory, NULL, iid, &obj);
    V(factory, CFVtbl)->u.Release(factory);
    return obj;
}

static void *QI(void *obj, const IID *iid)
{
    void *out = NULL;
    V(obj, Unk)->QI(obj, iid, &out);
    return out;
}
static void Rel(void *obj) { if (obj) V(obj, Unk)->Release(obj); }

static HWND g_parent;

/* Una vista previa completa, como el Explorador: Initialize, SetWindow, DoPreview, (mirar), Unload */
static void TestPreview(const BYTE *data, SIZE_T size, LPCWSTR path, LPCWSTR shot, const char *label, int waitMs)
{
    char name[200];
    LONGLONG t;
    void *handler = Create(&CLSID_Preview, &IID_IPreviewHandler_);
    wsprintfA(name, "%s: crear el objeto", label);
    Check(name, handler != NULL, 0);
    if (!handler) return;
    HRESULT hr;
    if (data)
    {
        MemStream stream = {MemStreamVtbl, 1, data, size, 0};
        void *init = QI(handler, &IID_IInitializeWithStream_);
        t = Now();
        hr = init ? V(init, InitVtbl)->Initialize(init, &stream, 0) : E_FAIL;
        wsprintfA(name, "%s: Initialize (IStream, %d KB)", label, (int)(size / 1024));
        Check(name, hr >= 0, Micros(t));
        Rel(init);
    }
    else
    {
        void *init = QI(handler, &IID_IInitializeWithFile_);
        t = Now();
        hr = init ? V(init, InitVtbl)->Initialize(init, (void *)path, 0) : E_FAIL;
        wsprintfA(name, "%s: Initialize (ruta)", label);
        Check(name, hr >= 0, Micros(t));
        Rel(init);
    }
    RECT r = {0, 0, 640, 820};
    t = Now();
    hr = V(handler, PHVtbl)->SetWindow(handler, g_parent, &r);
    wsprintfA(name, "%s: SetWindow", label);
    Check(name, hr >= 0, Micros(t));
    t = Now();
    hr = V(handler, PHVtbl)->DoPreview(handler);
    int doPreview = Micros(t);
    wsprintfA(name, "%s: DoPreview vuelve enseguida (< 50 ms)", label);
    Check(name, hr >= 0 && doPreview < 50000, doPreview);

    if (waitMs > 0)
    {
        Pump(waitMs);
        void *window = QI(handler, &IID_IOleWindow_);
        HWND child = NULL;
        if (window) V(window, OWVtbl)->GetWindow(window, &child);
        Rel(window);
        wsprintfA(name, "%s: ventana creada", label);
        Check(name, child != NULL, 0);
        if (child && shot)
        {
            BITMAPINFO info;
            memset(&info, 0, sizeof(info));
            info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
            info.bmiHeader.biWidth = 640;
            info.bmiHeader.biHeight = -820;
            info.bmiHeader.biPlanes = 1;
            info.bmiHeader.biBitCount = 32;
            void *bits = NULL;
            HDC dc = CreateCompatibleDC(NULL);
            HBITMAP bmp = CreateDIBSection(NULL, &info, DIB_RGB_COLORS, &bits, NULL, 0);
            HGDIOBJ old = SelectObject(dc, bmp);
            t = Now();
            SendMessageW(child, WM_PRINTCLIENT, (WPARAM)dc, PRF_CLIENT);
            wsprintfA(name, "%s: pintar (lo que hace la ventana al moverse)", label);
            Check(name, Micros(t) < 100000, Micros(t));
            SaveBitmap(shot, (const BYTE *)bits, 640, 820);
            /* La página tiene que verse dibujada: algo de tinta oscura en la zona de la página */
            int ink = 0;
            const BYTE *px = (const BYTE *)bits;
            for (int yy = 10; yy < 760; yy++)
                for (int xx = 12; xx < 600; xx++)
                {
                    const BYTE *q = px + ((SIZE_T)yy * 640 + xx) * 4;
                    if (q[0] < 120 && q[1] < 120 && q[2] < 120) ink++;
                }
            wsprintfA(name, "%s: la pagina se ve dibujada (%d puntos de tinta)", label, ink);
            Check(name, ink > 150, 0);
            SelectObject(dc, old);
            DeleteObject(bmp);
            DeleteDC(dc);
        }
    }
    t = Now();
    hr = V(handler, PHVtbl)->Unload(handler);
    wsprintfA(name, "%s: Unload", label);
    Check(name, hr >= 0 && Micros(t) < 50000, Micros(t));
    Rel(handler);
}

static void TestThumbnail(const BYTE *data, SIZE_T size, LPCWSTR shot, const char *label)
{
    char name[200];
    void *provider = Create(&CLSID_Thumbnail, &IID_IThumbnailProvider_);
    if (!provider)
    {
        wsprintfA(name, "%s: miniatura", label);
        Check(name, FALSE, 0);
        return;
    }
    MemStream stream = {MemStreamVtbl, 1, data, size, 0};
    void *init = QI(provider, &IID_IInitializeWithStream_);
    if (init) V(init, InitVtbl)->Initialize(init, &stream, 0);
    Rel(init);
    HBITMAP bmp = NULL;
    DWORD alpha = 0;
    LONGLONG t = Now();
    HRESULT hr = V(provider, TPVtbl)->GetThumbnail(provider, 256, &bmp, &alpha);
    wsprintfA(name, "%s: miniatura de 256 px", label);
    Check(name, hr >= 0 && bmp, Micros(t));
    if (bmp)
    {
        struct { LONG type, w, h, stride; WORD planes, bpp; void *bits; } dib;
        __declspec(dllimport) int WINAPI GetObjectW(HANDLE, int, void *);
        memset(&dib, 0, sizeof(dib));
        GetObjectW(bmp, sizeof(dib), &dib);
        if (dib.bits) SaveBitmap(shot, (const BYTE *)dib.bits, dib.w, dib.h < 0 ? -dib.h : dib.h);
        DeleteObject(bmp);
    }
    Rel(provider);
}

void Inicio(void)
{
    g_out = GetStdHandle(STD_OUTPUT_HANDLE);
    QueryPerformanceFrequency(&g_freq);
    int argc = 0;
    LPWSTR *argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (argc < 4)
    {
        Print("Uso: prueba_vista.exe <PliegoPreview.dll> <salida> <pdf> [pdf...]\r\n");
        ExitProcess(2);
    }
    LONGLONG t = Now();
    HMODULE dll = LoadLibraryW(argv[1]);
    Check("cargar PliegoPreview.dll", dll != NULL, Micros(t));
    if (!dll) ExitProcess(1);
    *(FARPROC *)&g_getClassObject = GetProcAddress(dll, "DllGetClassObject");
    Check("DllGetClassObject", g_getClassObject != NULL, 0);
    if (!g_getClassObject) ExitProcess(1);

    WNDCLASSEXW wc;
    memset(&wc, 0, sizeof(wc));
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = DefWindowProcW;
    wc.lpszClassName = L"PruebaVistaPadre";
    RegisterClassExW(&wc);
    g_parent = CreateWindowExW(0, L"PruebaVistaPadre", L"Prueba", WS_OVERLAPPEDWINDOW, 0, 0, 700, 900, NULL, NULL, NULL, NULL);
    Check("ventana del Explorador simulada", g_parent != NULL, 0);

    WCHAR shot[700], name[64];
    for (int i = 3; i < argc; i++)
    {
        char label[64];
        wsprintfA(label, "PDF %d", i - 2);
        Print("---- ");
        {
            char path8[600];
            int n = 0;
            for (; argv[i][n] && n < 590; n++) path8[n] = argv[i][n] < 128 ? (char)argv[i][n] : '?';
            path8[n] = 0;
            Print(path8);
        }
        Print("\r\n");
        SIZE_T size = 0;
        BYTE *data = ReadAll(argv[i], &size);
        if (!data)
        {
            Check("leer el PDF", FALSE, 0);
            continue;
        }
        wsprintfW(name, L"vista_%d.bmp", i - 2);
        Join(shot, argv[2], name);
        TestPreview(data, size, NULL, shot, label, 1500);
        wsprintfW(name, L"miniatura_%d.bmp", i - 2);
        Join(shot, argv[2], name);
        TestThumbnail(data, size, shot, label);
        HeapFree(GetProcessHeap(), 0, data);
    }

    /* Casos raros que hace el Explorador */
    SIZE_T size = 0;
    BYTE *data = ReadAll(argv[3], &size);
    Print("---- casos del Explorador\r\n");
    wsprintfW(name, L"vista_ruta.bmp");
    Join(shot, argv[2], name);
    TestPreview(NULL, 0, argv[3], shot, "por ruta (IInitializeWithFile)", 1500);
    {
        /* DoPreview antes de tener ventana (SetWindow con 0), y luego la ventana */
        void *handler = Create(&CLSID_Preview, &IID_IPreviewHandler_);
        MemStream stream = {MemStreamVtbl, 1, data, size, 0};
        void *init = QI(handler, &IID_IInitializeWithStream_);
        V(init, InitVtbl)->Initialize(init, &stream, 0);
        Rel(init);
        RECT r = {0, 0, 400, 500};
        V(handler, PHVtbl)->SetWindow(handler, NULL, &r);
        HRESULT hr = V(handler, PHVtbl)->DoPreview(handler);
        V(handler, PHVtbl)->SetWindow(handler, g_parent, &r);
        Pump(300);
        void *window = QI(handler, &IID_IOleWindow_);
        HWND child = NULL;
        V(window, OWVtbl)->GetWindow(window, &child);
        Rel(window);
        Check("DoPreview sin ventana y despues SetWindow", hr >= 0 && child != NULL, 0);
        V(handler, PHVtbl)->Unload(handler);
        Rel(handler);
    }
    {
        /* Cambiar de archivo muy rápido (flechas en el Explorador): 40 vistas previas abiertas y cerradas sin esperar */
        LONGLONG start = Now();
        int worst = 0;
        for (int k = 0; k < 40; k++)
        {
            void *handler = Create(&CLSID_Preview, &IID_IPreviewHandler_);
            MemStream stream = {MemStreamVtbl, 1, data, size, 0};
            void *init = QI(handler, &IID_IInitializeWithStream_);
            V(init, InitVtbl)->Initialize(init, &stream, 0);
            Rel(init);
            RECT r = {0, 0, 500, 600};
            LONGLONG one = Now();
            V(handler, PHVtbl)->SetWindow(handler, g_parent, &r);
            V(handler, PHVtbl)->DoPreview(handler);
            if (k % 3 == 0) Pump(20);
            V(handler, PHVtbl)->Unload(handler);
            Rel(handler);
            int us = Micros(one);
            if (us > worst) worst = us;
        }
        Pump(500);
        Check("40 cambios de archivo seguidos sin bloquear (peor caso < 50 ms)", worst < 50000, worst);
        char line[120];
        wsprintfA(line, "INFO total 40 cambios: %d ms\r\n", Micros(start) / 1000);
        Print(line);
    }
    {
        /* Archivo que no es PDF */
        static const BYTE junk[] = "esto no es un PDF";
        void *handler = Create(&CLSID_Preview, &IID_IPreviewHandler_);
        MemStream stream = {MemStreamVtbl, 1, junk, sizeof(junk), 0};
        void *init = QI(handler, &IID_IInitializeWithStream_);
        V(init, InitVtbl)->Initialize(init, &stream, 0);
        Rel(init);
        RECT r = {0, 0, 400, 300};
        V(handler, PHVtbl)->SetWindow(handler, g_parent, &r);
        LONGLONG one = Now();
        HRESULT hr = V(handler, PHVtbl)->DoPreview(handler);
        Check("archivo danado: DoPreview no falla", hr >= 0, Micros(one));
        Pump(300);
        void *window = QI(handler, &IID_IOleWindow_);
        HWND child = NULL;
        V(window, OWVtbl)->GetWindow(window, &child);
        Rel(window);
        if (child)
        {
            BITMAPINFO info;
            memset(&info, 0, sizeof(info));
            info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
            info.bmiHeader.biWidth = 400;
            info.bmiHeader.biHeight = -300;
            info.bmiHeader.biPlanes = 1;
            info.bmiHeader.biBitCount = 32;
            void *bits = NULL;
            HDC dc = CreateCompatibleDC(NULL);
            HBITMAP bmp = CreateDIBSection(NULL, &info, DIB_RGB_COLORS, &bits, NULL, 0);
            HGDIOBJ old = SelectObject(dc, bmp);
            SendMessageW(child, WM_PRINTCLIENT, (WPARAM)dc, PRF_CLIENT);
            Join(shot, argv[2], L"vista_danado.bmp");
            SaveBitmap(shot, (const BYTE *)bits, 400, 300);
            SelectObject(dc, old);
            DeleteObject(bmp);
            DeleteDC(dc);
        }
        V(handler, PHVtbl)->Unload(handler);
        Rel(handler);
    }
    DestroyWindow(g_parent);
    Pump(200);
    char line[80];
    wsprintfA(line, g_failures ? "RESULTADO: %d FALLOS\r\n" : "RESULTADO: TODO OK\r\n", g_failures);
    Print(line);
    ExitProcess(g_failures ? 1 : 0);
}
