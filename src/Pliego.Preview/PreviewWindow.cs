using System.Runtime.InteropServices;
using static Pliego.Preview.Native;

namespace Pliego.Preview;

/// <summary>
/// Ventana de la vista previa hecha directamente con Windows (sin WinForms ni GDI+).
///
/// El Explorador espera a esta ventana (está dentro de la suya y comparten la entrada de teclado y ratón),
/// así que aquí nada puede bloquearse: todo ocurre en este hilo, sin crear hilos nuevos (dentro de prevhost.exe
/// un hilo nuevo puede quedarse colgado y arrastrar al Explorador), y la barra vertical está siempre para que el
/// ancho de la página no cambie solo.
/// Ctrl + rueda, + / − o los botones de abajo amplían; doble clic amplía donde se pulsa.
/// </summary>
internal sealed class PreviewWindow
{
    private const string ClassName = "PliegoPdfPreview";
    private static readonly double[] Zooms = { 1, 1.25, 1.5, 2, 2.5, 3, 4 };
    private static readonly WndProc Procedure = StaticProc; // vivo mientras viva el proceso
    private static readonly Dictionary<IntPtr, PreviewWindow> Windows = new();
    [ThreadStatic] private static PreviewWindow? _creating;
    private static bool _registered;

    private readonly Dictionary<int, PageImage> _cache = new();
    private readonly HashSet<int> _pending = new();
    private Pdfium.Document? _document;
    private string? _message;
    private int _generation, _zoomStep, _scrollY, _scrollX;
    private RECT _minus, _plus, _fit;
    private IntPtr _font, _boldFont;


    public IntPtr Handle { get; private set; }

    private double Zoom => Zooms[_zoomStep];
    private int Scale(int value) => (int)Math.Round(value * Dpi / 96.0);
    private uint Dpi => Handle == IntPtr.Zero ? 96 : Math.Max(96, GetDpiForWindow(Handle));
    private int Pad => Scale(10);

    // ------------------------------------------------------------------ crear y colocar

    public void Create(IntPtr parent, RECT rect)
    {
        if (!_registered)
        {
            var wc = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                style = CS_DBLCLKS,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Procedure),
                hInstance = GetModuleHandle(null),
                hCursor = LoadCursor(IntPtr.Zero, new IntPtr(32512)), // flecha
                lpszClassName = ClassName
            };
            RegisterClassEx(ref wc); // si ya estaba registrada, da error y no pasa nada
            _registered = true;
        }
        _creating = this;
        try
        {
            Handle = CreateWindowEx(WS_EX_NOPARENTNOTIFY, ClassName, "Pliego",
                WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN | WS_VSCROLL,
                rect.Left, rect.Top, Math.Max(1, rect.Width), Math.Max(1, rect.Height),
                parent, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
        }
        finally
        {
            _creating = null;
        }
        if (Handle == IntPtr.Zero)
            throw new InvalidOperationException(
                $"No se pudo crear la ventana de la vista previa (error {Marshal.GetLastWin32Error()}, padre {parent}, ventana válida {IsWindow(parent)}).");
        lock (Windows) Windows[Handle] = this;
        CreateFonts();
        UpdateScrollBars();
    }

    public void SetParentWindow(IntPtr parent)
    {
        if (Handle != IntPtr.Zero) SetParent(Handle, parent);
    }

    public void SetBounds(RECT rect)
    {
        if (Handle != IntPtr.Zero) MoveWindow(Handle, rect.Left, rect.Top, Math.Max(1, rect.Width), Math.Max(1, rect.Height), true);
    }

    public void Focus()
    {
        if (Handle != IntPtr.Zero) SetFocus(Handle);
    }

    public void Destroy()
    {
        var handle = Handle;
        if (handle == IntPtr.Zero) return;
        ShowWindow(handle, 0);
        DestroyWindow(handle);
    }

    private void CreateFonts()
    {
        if (_font != IntPtr.Zero) DeleteObject(_font);
        if (_boldFont != IntPtr.Zero) DeleteObject(_boldFont);
        int height = -Scale(13);
        _font = CreateFont(height, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _boldFont = CreateFont(-Scale(16), 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
    }

    // ------------------------------------------------------------------ contenido

    public void ShowMessage(string message)
    {
        _message = message;
        _document?.Dispose();
        _document = null;
        ResetPages();
        UpdateScrollBars();
        Invalidate();
    }

    public void ShowDocument(Pdfium.Document document)
    {
        _document = document;
        _message = null;
        _zoomStep = 0;
        _scrollX = _scrollY = 0;
        ResetPages();
        UpdateScrollBars();
        Invalidate();
    }

    /// <summary>
    /// Abre el PDF y lo muestra. Se hace en este mismo hilo: dentro de prevhost.exe crear hilos nuevos
    /// (Task.Run, GDI+, WinForms…) puede dejarlo bloqueado y, con él, al Explorador. PDFium abre un PDF en milisegundos.
    /// </summary>
    public void Load(byte[] data)
    {
        try
        {
            var document = new Pdfium.Document(data);
            ShowDocument(document);
        }
        catch (Exception ex)
        {
            ShowMessage("Pliego no puede mostrar la vista previa.\n" + ex.Message);
        }
    }

    private void Invalidate()
    {
        if (Handle != IntPtr.Zero) InvalidateRect(Handle, IntPtr.Zero, false);
    }

    private (int Width, int Height) Client()
    {
        GetClientRect(Handle, out var r);
        return (Math.Max(1, r.Width), Math.Max(1, r.Height));
    }

    private int PageWidth => Math.Max(50, (int)Math.Round((Client().Width - 2 * Pad) * Zoom));

    private int PageHeight(int index)
    {
        var size = _document!.Sizes[index];
        return size.Width <= 0 ? PageWidth : (int)Math.Round(PageWidth * size.Height / size.Width);
    }

    private int TotalHeight()
    {
        if (_document is null) return 0;
        int total = Pad;
        for (int i = 0; i < _document.PageCount; i++) total += PageHeight(i) + Pad;
        return total;
    }

    private void ResetPages()
    {
        _generation++;
        _pending.Clear();
        _cache.Clear();
    }

    /// <summary>La barra vertical siempre está (desactivada si no hace falta): el ancho de la página no cambia solo.</summary>
    private void UpdateScrollBars()
    {
        if (Handle == IntPtr.Zero) return;
        var (width, height) = Client();
        int total = Math.Max(1, TotalHeight());
        _scrollY = Math.Clamp(_scrollY, 0, Math.Max(0, total - height));
        var v = new SCROLLINFO
        {
            cbSize = Marshal.SizeOf<SCROLLINFO>(),
            fMask = SIF_RANGE | SIF_PAGE | SIF_POS | SIF_DISABLENOSCROLL,
            nMin = 0, nMax = total - 1, nPage = (uint)height, nPos = _scrollY
        };
        SetScrollInfo(Handle, SB_VERT, ref v, true);

        bool wide = _document is not null && _zoomStep > 0;
        int contentWidth = PageWidth + 2 * Pad;
        _scrollX = wide ? Math.Clamp(_scrollX, 0, Math.Max(0, contentWidth - width)) : 0;
        var h = new SCROLLINFO
        {
            cbSize = Marshal.SizeOf<SCROLLINFO>(),
            fMask = SIF_RANGE | SIF_PAGE | SIF_POS,
            nMin = 0, nMax = wide ? contentWidth - 1 : 0, nPage = (uint)width, nPos = _scrollX
        };
        SetScrollInfo(Handle, SB_HORZ, ref h, true);
        ShowScrollBar(Handle, SB_HORZ, wide);
    }

    private void ScrollTo(int y, int? x = null)
    {
        _scrollY = y;
        if (x is { } sx) _scrollX = sx;
        UpdateScrollBars();
        Invalidate();
    }

    private void SetZoomStep(int step, int atX, int atY)
    {
        step = Math.Clamp(step, 0, Zooms.Length - 1);
        if (step == _zoomStep || _document is null) return;
        double fy = (_scrollY + atY) / (double)Math.Max(1, TotalHeight());
        double fx = (_scrollX + atX) / (double)Math.Max(1, PageWidth + 2 * Pad);
        _zoomStep = step;
        ResetPages();
        UpdateScrollBars(); // puede aparecer la barra horizontal
        ScrollTo((int)(fy * TotalHeight() - atY), (int)(fx * (PageWidth + 2 * Pad) - atX));
    }

    // ------------------------------------------------------------------ mensajes

    private static IntPtr StaticProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        PreviewWindow? window;
        lock (Windows)
        {
            if (!Windows.TryGetValue(hwnd, out window) && _creating is not null)
            {
                window = _creating;
                window.Handle = hwnd;
                Windows[hwnd] = window;
            }
        }
        if (window is null) return DefWindowProc(hwnd, msg, wParam, lParam);
        try
        {
            return window.Proc(hwnd, msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            PreviewLog.Write("Error en la ventana: " + ex.Message);
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }
    }

    private IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_ERASEBKGND:
                return new IntPtr(1); // todo se pinta en WM_PAINT (sin parpadeo)
            case WM_PAINT:
                Paint();
                return IntPtr.Zero;
            case WM_SIZE:
                ResetPages();
                UpdateScrollBars();
                Invalidate();
                return IntPtr.Zero;
            case WM_VSCROLL:
                OnScroll(SB_VERT, LoWord(wParam));
                return IntPtr.Zero;
            case WM_HSCROLL:
                OnScroll(SB_HORZ, LoWord(wParam));
                return IntPtr.Zero;
            case WM_MOUSEWHEEL:
            {
                int delta = HiWord(wParam);
                var point = new POINT { X = LoWord(lParam), Y = HiWord(lParam) };
                ScreenToClient(hwnd, ref point);
                if ((GetKeyState(VK_CONTROL) & 0x8000) != 0) SetZoomStep(_zoomStep + (delta > 0 ? 1 : -1), point.X, point.Y);
                else ScrollTo(_scrollY - delta * Scale(100) / 120);
                return IntPtr.Zero;
            }
            case WM_MOUSEACTIVATE:
                return new IntPtr(MA_ACTIVATE);
            case WM_LBUTTONDOWN:
                SetFocus(hwnd);
                return IntPtr.Zero;
            case WM_LBUTTONUP:
            {
                int x = LoWord(lParam), y = HiWord(lParam);
                if (Inside(_minus, x, y)) SetZoomStep(_zoomStep - 1, Client().Width / 2, Client().Height / 2);
                else if (Inside(_plus, x, y)) SetZoomStep(_zoomStep + 1, Client().Width / 2, Client().Height / 2);
                else if (Inside(_fit, x, y)) SetZoomStep(0, Client().Width / 2, Client().Height / 2);
                return IntPtr.Zero;
            }
            case WM_LBUTTONDBLCLK:
            {
                int x = LoWord(lParam), y = HiWord(lParam);
                if (!Inside(_minus, x, y) && !Inside(_plus, x, y) && !Inside(_fit, x, y))
                    SetZoomStep(_zoomStep == 0 ? 3 : 0, x, y);
                return IntPtr.Zero;
            }
            case WM_GETDLGCODE:
                return new IntPtr(DLGC_WANTARROWS | DLGC_WANTCHARS);
            case WM_KEYDOWN:
                if (OnKey((int)wParam)) return IntPtr.Zero;
                break;
            case WM_DESTROY:
                lock (Windows) Windows.Remove(hwnd);
                _generation++;
                _cache.Clear();
                _document?.Dispose();
                _document = null;
                if (_font != IntPtr.Zero) DeleteObject(_font);
                if (_boldFont != IntPtr.Zero) DeleteObject(_boldFont);
                _font = _boldFont = IntPtr.Zero;
                Handle = IntPtr.Zero;
                return IntPtr.Zero;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private static bool Inside(RECT r, int x, int y) => r.Width > 0 && x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;

    private void OnScroll(int bar, int code)
    {
        var (width, height) = Client();
        var info = new SCROLLINFO { cbSize = Marshal.SizeOf<SCROLLINFO>(), fMask = SIF_TRACKPOS };
        GetScrollInfo(Handle, bar, ref info);
        int view = bar == SB_VERT ? height : width;
        int current = bar == SB_VERT ? _scrollY : _scrollX;
        int line = Scale(40);
        int next = code switch
        {
            SB_LINEUP => current - line,
            SB_LINEDOWN => current + line,
            SB_PAGEUP => current - (view - line),
            SB_PAGEDOWN => current + (view - line),
            SB_THUMBTRACK or 4 /* SB_THUMBPOSITION */ => info.nTrackPos,
            SB_TOP => 0,
            SB_BOTTOM => int.MaxValue / 2,
            _ => current
        };
        if (bar == SB_VERT) ScrollTo(next);
        else ScrollTo(_scrollY, next);
    }

    private bool OnKey(int key)
    {
        var (width, height) = Client();
        int line = Scale(40);
        switch (key)
        {
            case VK_ADD or VK_OEM_PLUS: SetZoomStep(_zoomStep + 1, width / 2, height / 2); return true;
            case VK_SUBTRACT or VK_OEM_MINUS: SetZoomStep(_zoomStep - 1, width / 2, height / 2); return true;
            case 0x30 or 0x60: SetZoomStep(0, width / 2, height / 2); return true; // 0
            case VK_DOWN: ScrollTo(_scrollY + line); return true;
            case VK_UP: ScrollTo(_scrollY - line); return true;
            case VK_NEXT: ScrollTo(_scrollY + height - line); return true;
            case VK_PRIOR: ScrollTo(_scrollY - height + line); return true;
            case VK_HOME: ScrollTo(0); return true;
            case VK_END: ScrollTo(int.MaxValue / 2); return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ páginas en segundo plano

    /// <summary>Dibuja la página (en este hilo, ver <see cref="Load"/>). Solo las que se ven y se guardan las cercanas.</summary>
    private void RequestPage(int index, int width, int height)
    {
        if (_document is null || !_pending.Add(index)) return;
        try
        {
            var image = _document.Render(index, width, height);
            if (image is not null) _cache[index] = image;
        }
        catch (Exception ex)
        {
            PreviewLog.Write("Error al dibujar la página: " + ex.Message);
        }
        finally
        {
            _pending.Remove(index);
        }
    }

    // ------------------------------------------------------------------ dibujo

    private void Paint()
    {
        var ps = new PAINTSTRUCT();
        IntPtr hdc = BeginPaint(Handle, out ps);
        try
        {
            var (width, height) = Client();
            IntPtr memory = CreateCompatibleDC(hdc);
            IntPtr bitmap = CreateCompatibleBitmap(hdc, width, height);
            IntPtr oldBitmap = SelectObject(memory, bitmap);
            try
            {
                Draw(memory, width, height);
                BitBlt(hdc, 0, 0, width, height, memory, 0, 0, SRCCOPY);
            }
            finally
            {
                SelectObject(memory, oldBitmap);
                DeleteObject(bitmap);
                DeleteDC(memory);
            }
        }
        finally
        {
            EndPaint(Handle, ref ps);
        }
    }

    private void Draw(IntPtr dc, int width, int height)
    {
        var all = new RECT { Left = 0, Top = 0, Right = width, Bottom = height };
        Fill(dc, all, Rgb(0xE3, 0xE7, 0xEC));
        SetBkMode(dc, TRANSPARENT);

        if (_document is null)
        {
            if (_message is null) return;
            IntPtr old = SelectObject(dc, _font);
            SetTextColor(dc, Rgb(60, 60, 60));
            var box = new RECT { Left = Pad * 2, Top = 0, Right = width - Pad * 2, Bottom = height };
            var measure = box;
            DrawText(dc, _message, -1, ref measure, DT_CENTER | DT_WORDBREAK | DT_CALCRECT | DT_NOPREFIX);
            int top = Math.Max(0, (height - measure.Height) / 2);
            box.Top = top;
            DrawText(dc, _message, -1, ref box, DT_CENTER | DT_WORDBREAK | DT_NOPREFIX);
            SelectObject(dc, old);
            return;
        }

        int pageWidth = PageWidth;
        int x = Pad - _scrollX;
        int y = Pad - _scrollY;
        int shadow = Math.Max(1, Scale(2));
        var visible = new List<int>();
        for (int i = 0; i < _document.PageCount; i++)
        {
            int h = PageHeight(i);
            if (y + h >= 0 && y <= height)
            {
                visible.Add(i);
                Fill(dc, new RECT { Left = x + shadow, Top = y + shadow, Right = x + pageWidth + shadow, Bottom = y + h + shadow }, Rgb(0xC5, 0xCB, 0xD3));
                if (_cache.TryGetValue(i, out var image) && image.Width == pageWidth && image.Height == h)
                    DrawImage(dc, image, x, y);
                else
                {
                    RequestPage(i, pageWidth, h);
                    if (_cache.TryGetValue(i, out var fresh)) DrawImage(dc, fresh, x, y);
                    else Fill(dc, new RECT { Left = x, Top = y, Right = x + pageWidth, Bottom = y + h }, Rgb(255, 255, 255));
                }
            }
            y += h + Pad;
            if (y > height) break;
        }

        // Memoria: solo las páginas cercanas a las que se ven
        int first = visible.Count > 0 ? visible[0] : 0;
        foreach (int key in _cache.Keys.Where(k => !visible.Contains(k) && Math.Abs(k - first) > 3).ToList())
            _cache.Remove(key);

        DrawOverlay(dc, width, height);
    }

    private static void DrawImage(IntPtr dc, PageImage image, int x, int y)
    {
        var header = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = image.Width,
            biHeight = -image.Height, // de arriba abajo
            biPlanes = 1,
            biBitCount = 32
        };
        SetDIBitsToDevice(dc, x, y, image.Width, image.Height, 0, 0, 0, image.Height, image.Pixels, ref header, DIB_RGB_COLORS);
    }

    private static void Fill(IntPtr dc, RECT rect, uint color)
    {
        IntPtr brush = CreateSolidBrush(color);
        FillRect(dc, ref rect, brush);
        DeleteObject(brush);
    }

    /// <summary>Abajo a la derecha: número de páginas y zoom, con botones − / + / ajustar.</summary>
    private void DrawOverlay(IntPtr dc, int width, int height)
    {
        string info = (_document!.PageCount == 1 ? "1 página" : $"{_document.PageCount} páginas") + $"  ·  {Zoom * 100:0} %";
        IntPtr oldFont = SelectObject(dc, _font);
        var measure = new RECT();
        DrawText(dc, info, -1, ref measure, DT_SINGLELINE | DT_CALCRECT | DT_NOPREFIX);
        int pad = Scale(8), margin = Scale(12), boxH = measure.Height + Scale(8);
        var box = new RECT
        {
            Right = width - margin, Bottom = height - margin,
            Left = width - margin - measure.Width - 2 * pad, Top = height - margin - boxH
        };
        IntPtr brush = CreateSolidBrush(Rgb(0x1E, 0x32, 0x50));
        IntPtr oldBrush = SelectObject(dc, brush);
        IntPtr oldPen = SelectObject(dc, GetStockObject(NULL_PEN));
        RoundRect(dc, box.Left, box.Top, box.Right, box.Bottom, boxH, boxH);
        int gap = Scale(6);
        _plus = new RECT { Right = box.Left - gap, Left = box.Left - gap - boxH, Top = box.Top, Bottom = box.Bottom };
        _minus = new RECT { Right = _plus.Left - gap, Left = _plus.Left - gap - boxH, Top = box.Top, Bottom = box.Bottom };
        _fit = _zoomStep > 0
            ? new RECT { Right = _minus.Left - gap, Left = _minus.Left - gap - boxH, Top = box.Top, Bottom = box.Bottom }
            : new RECT();
        Ellipse(dc, _plus.Left, _plus.Top, _plus.Right, _plus.Bottom);
        Ellipse(dc, _minus.Left, _minus.Top, _minus.Right, _minus.Bottom);
        if (_fit.Width > 0) Ellipse(dc, _fit.Left, _fit.Top, _fit.Right, _fit.Bottom);
        SelectObject(dc, oldPen);
        SelectObject(dc, oldBrush);
        DeleteObject(brush);

        SetTextColor(dc, Rgb(255, 255, 255));
        DrawText(dc, info, -1, ref box, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
        SelectObject(dc, _boldFont);
        DrawText(dc, "+", -1, ref _plus, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        DrawText(dc, "−", -1, ref _minus, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        if (_fit.Width > 0) DrawText(dc, "↔", -1, ref _fit, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        SelectObject(dc, oldFont);
    }
}
