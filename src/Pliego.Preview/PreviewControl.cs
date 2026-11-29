using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Pliego.Preview;

/// <summary>
/// Panel con las páginas una debajo de otra, ajustadas al ancho. Solo dibuja (y renderiza) las que se ven,
/// así un PDF de cientos de páginas se previsualiza igual de rápido.
/// </summary>
internal sealed class PreviewControl : ScrollableControl
{
    private const int Gap = 10, Pad = 10;
    private Pdfium.Document? _document;
    private string? _message;
    private readonly Dictionary<int, Bitmap> _cache = new();
    private int _cacheWidth;

    public PreviewControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw, true);
        BackColor = Color.FromArgb(0xE3, 0xE7, 0xEC);
        AutoScroll = true;
        TabStop = true;
    }

    public void ShowDocument(Pdfium.Document document)
    {
        _document = document;
        _message = null;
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

    private int PageWidth => Math.Max(50, ClientSize.Width - 2 * Pad);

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
        AutoScrollMinSize = new Size(0, total + Pad);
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
                TextRenderer.DrawText(g, _message, Font, ClientRectangle, Color.FromArgb(60, 60, 60),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }

        int scroll = -AutoScrollPosition.Y;
        int y = Pad - scroll;
        int width = PageWidth;
        var visible = new HashSet<int>();
        for (int i = 0; i < _document.PageCount; i++)
        {
            int h = PageHeight(i);
            if (y + h >= 0 && y <= ClientSize.Height)
            {
                visible.Add(i);
                var rect = new Rectangle(Pad, y, width, h);
                using (var shadow = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
                    g.FillRectangle(shadow, rect.X + 2, rect.Y + 2, rect.Width, rect.Height);
                var bitmap = GetPage(i, width, h);
                if (bitmap is not null) g.DrawImageUnscaled(bitmap, rect.Location);
                else g.FillRectangle(Brushes.White, rect);
            }
            y += h + Gap;
            if (y > ClientSize.Height) break;
        }

        // Liberar memoria de las páginas que ya no se ven
        foreach (var key in _cache.Keys.Where(k => !visible.Contains(k) && Math.Abs(k - visible.DefaultIfEmpty(0).Min()) > 4).ToList())
        {
            _cache[key].Dispose();
            _cache.Remove(key);
        }

        // Número de páginas abajo a la derecha
        string info = _document.PageCount == 1 ? "1 página" : $"{_document.PageCount} páginas";
        var size = TextRenderer.MeasureText(info, Font);
        var box = new Rectangle(ClientSize.Width - size.Width - 18, ClientSize.Height - size.Height - 12, size.Width + 10, size.Height + 4);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var back = new SolidBrush(Color.FromArgb(170, 30, 50, 80))) g.FillRectangle(back, box);
        TextRenderer.DrawText(g, info, Font, box, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    protected override void OnScroll(ScrollEventArgs se)
    {
        base.OnScroll(se);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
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
