using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Pliego.Preview;

/// <summary>
/// Panel con las páginas una debajo de otra, ajustadas al ancho. Solo dibuja (y renderiza) las que se ven,
/// así un PDF de cientos de páginas se previsualiza igual de rápido.
/// Se puede ampliar con Ctrl + rueda, con + y − o con los botones de abajo, para leer la letra pequeña.
/// </summary>
internal sealed class PreviewControl : ScrollableControl
{
    private static readonly double[] Zooms = { 1, 1.25, 1.5, 2, 2.5, 3, 4 };
    private Pdfium.Document? _document;
    private string? _message;
    private readonly Dictionary<int, Bitmap> _cache = new();
    private int _cacheWidth;
    private int _zoomStep;
    private Rectangle _minusButton, _plusButton, _fitButton;

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);

    public PreviewControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw, true);
        BackColor = Color.FromArgb(0xE3, 0xE7, 0xEC);
        AutoScroll = true;
        TabStop = true;
    }

    /// <summary>1 a 100 %, 1,5 a 150 %… de la pantalla (la ventana se crea consciente del DPI).</summary>
    private float DpiScale
    {
        get
        {
            try
            {
                uint dpi = IsHandleCreated ? GetDpiForWindow(Handle) : 96;
                return dpi > 0 ? dpi / 96f : 1f;
            }
            catch (Exception)
            {
                return 1f;
            }
        }
    }

    private int Pad => (int)Math.Round(10 * DpiScale);
    private int Gap => (int)Math.Round(10 * DpiScale);
    private double Zoom => Zooms[_zoomStep];

    public void ShowDocument(Pdfium.Document document)
    {
        _document = document;
        _message = null;
        _zoomStep = 0;
        ClearCache();
        UpdateLayoutSize();
        Invalidate();
    }

    public void ShowMessage(string message)
    {
        _message = message;
        _document = null;
        ClearCache();
        AutoScrollMinSize = Size.Empty;
        Invalidate();
    }

    private int FitWidth => Math.Max(50, ClientSize.Width - 2 * Pad);

    private int PageWidth => (int)Math.Round(FitWidth * Zoom);

    private int PageHeight(int index)
    {
        var size = _document!.Sizes[index];
        return size.Width <= 0 ? PageWidth : (int)Math.Round(PageWidth * size.Height / size.Width);
    }

    private void UpdateLayoutSize()
    {
        if (_document is null) return;
        int total = Pad;
        for (int i = 0; i < _document.PageCount; i++) total += PageHeight(i) + Gap;
        AutoScrollMinSize = new Size(Zoom > 1 ? PageWidth + 2 * Pad : 0, total + Pad);
    }

    private void SetZoomStep(int step, Point? anchor = null)
    {
        step = Math.Clamp(step, 0, Zooms.Length - 1);
        if (step == _zoomStep || _document is null) return;
        // Mantener a la vista el mismo punto del documento
        var at = anchor ?? new Point(ClientSize.Width / 2, ClientSize.Height / 2);
        double fx = (at.X - AutoScrollPosition.X) / (double)Math.Max(1, AutoScrollMinSize.Width > 0 ? AutoScrollMinSize.Width : ClientSize.Width);
        double fy = (at.Y - AutoScrollPosition.Y) / (double)Math.Max(1, AutoScrollMinSize.Height);
        _zoomStep = step;
        ClearCache();
        UpdateLayoutSize();
        int width = AutoScrollMinSize.Width > 0 ? AutoScrollMinSize.Width : ClientSize.Width;
        AutoScrollPosition = new Point((int)(fx * width - at.X), (int)(fy * AutoScrollMinSize.Height - at.Y));
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_document is not null && PageWidth != _cacheWidth)
        {
            ClearCache();
            UpdateLayoutSize();
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_document is null)
        {
            if (_message is not null)
                TextRenderer.DrawText(g, _message, ScaledFont(1f), ClientRectangle, Color.FromArgb(60, 60, 60),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }

        int scrollY = -AutoScrollPosition.Y, scrollX = -AutoScrollPosition.X;
        int y = Pad - scrollY;
        int width = PageWidth;
        int x = Zoom > 1 ? Pad - scrollX : Pad;
        int shadow = Math.Max(1, (int)Math.Round(2 * DpiScale));
        var visible = new HashSet<int>();
        for (int i = 0; i < _document.PageCount; i++)
        {
            int h = PageHeight(i);
            if (y + h >= 0 && y <= ClientSize.Height)
            {
                visible.Add(i);
                var rect = new Rectangle(x, y, width, h);
                using (var brush = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
                    g.FillRectangle(brush, rect.X + shadow, rect.Y + shadow, rect.Width, rect.Height);
                var bitmap = GetPage(i, width, h);
                if (bitmap is not null) g.DrawImageUnscaled(bitmap, rect.Location);
                else g.FillRectangle(Brushes.White, rect);
            }
            y += h + Gap;
            if (y > ClientSize.Height) break;
        }

        // Liberar memoria de las páginas que ya no se ven
        int first = visible.DefaultIfEmpty(0).Min();
        foreach (var key in _cache.Keys.Where(k => !visible.Contains(k) && Math.Abs(k - first) > 4).ToList())
        {
            _cache[key].Dispose();
            _cache.Remove(key);
        }

        DrawOverlay(g);
    }

    private Font ScaledFont(float factor) => new(Font.FontFamily, Font.SizeInPoints * factor, FontStyle.Regular, GraphicsUnit.Point);

    /// <summary>Abajo a la derecha: número de páginas, zoom y botones − / + / ajustar.</summary>
    private void DrawOverlay(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var font = ScaledFont(1f);
        string info = (_document!.PageCount == 1 ? "1 página" : $"{_document.PageCount} páginas") + $"  ·  {Zoom * 100:0} %";
        var size = TextRenderer.MeasureText(info, font);
        int pad = (int)Math.Round(5 * DpiScale), margin = (int)Math.Round(12 * DpiScale);
        int boxH = size.Height + pad;
        var box = new Rectangle(ClientSize.Width - size.Width - 2 * pad - margin - (VerticalScroll.Visible ? 0 : 0),
            ClientSize.Height - boxH - margin, size.Width + 2 * pad, boxH);
        using (var back = new SolidBrush(Color.FromArgb(185, 30, 50, 80))) FillRounded(g, back, box, boxH / 2);
        TextRenderer.DrawText(g, info, font, box, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        int b = boxH;
        _plusButton = new Rectangle(box.Left - b - pad, box.Top, b, b);
        _minusButton = new Rectangle(_plusButton.Left - b - pad, box.Top, b, b);
        _fitButton = _zoomStep > 0 ? new Rectangle(_minusButton.Left - b - pad, box.Top, b, b) : Rectangle.Empty;
        DrawButton(g, _minusButton, "−", _zoomStep > 0, font);
        DrawButton(g, _plusButton, "+", _zoomStep < Zooms.Length - 1, font);
        if (!_fitButton.IsEmpty) DrawButton(g, _fitButton, "↔", true, font);
    }

    private static void DrawButton(Graphics g, Rectangle r, string text, bool enabled, Font font)
    {
        using (var back = new SolidBrush(Color.FromArgb(enabled ? 200 : 90, 30, 50, 80))) g.FillEllipse(back, r);
        using var bold = new Font(font.FontFamily, font.SizeInPoints * 1.25f, FontStyle.Bold, GraphicsUnit.Point);
        TextRenderer.DrawText(g, text, bold, r, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private static void FillRounded(Graphics g, Brush brush, Rectangle r, int radius)
    {
        using var path = new GraphicsPath();
        int d = Math.Max(1, radius * 2);
        path.AddArc(r.Left, r.Top, d, d, 90, 180);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 180);
        path.CloseFigure();
        g.FillPath(brush, path);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        Focus();
        if (_minusButton.Contains(e.Location)) SetZoomStep(_zoomStep - 1);
        else if (_plusButton.Contains(e.Location)) SetZoomStep(_zoomStep + 1);
        else if (_fitButton.Contains(e.Location)) SetZoomStep(0);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (_minusButton.Contains(e.Location) || _plusButton.Contains(e.Location) || _fitButton.Contains(e.Location)) return;
        // Doble clic sobre la página: ampliar ahí (o volver a ajustar)
        SetZoomStep(_zoomStep == 0 ? 3 : 0, e.Location);
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Add or Keys.Subtract or Keys.Oemplus or Keys.OemMinus || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Add or Keys.Oemplus) SetZoomStep(_zoomStep + 1);
        else if (e.KeyCode is Keys.Subtract or Keys.OemMinus) SetZoomStep(_zoomStep - 1);
        else if (e.KeyCode is Keys.D0 or Keys.NumPad0) SetZoomStep(0);
    }

    protected override void OnScroll(ScrollEventArgs se)
    {
        base.OnScroll(se);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if ((ModifierKeys & Keys.Control) != 0)
        {
            SetZoomStep(_zoomStep + (e.Delta > 0 ? 1 : -1), e.Location);
            return;
        }
        base.OnMouseWheel(e);
        Invalidate();
    }

    private Bitmap? GetPage(int index, int width, int height)
    {
        if (_cacheWidth != width)
        {
            ClearCache();
            _cacheWidth = width;
        }
        if (_cache.TryGetValue(index, out var cached)) return cached;
        var bitmap = _document!.Render(index, width, height);
        if (bitmap is not null) _cache[index] = bitmap;
        return bitmap;
    }

    private void ClearCache()
    {
        foreach (var bitmap in _cache.Values) bitmap.Dispose();
        _cache.Clear();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ClearCache();
        base.Dispose(disposing);
    }
}
