using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShapePath = System.Windows.Shapes.Path;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace Pliego;

/// <summary>
/// Tamaño y posición exactos (en centímetros o en %), como en Word: ancho, alto, mantener la proporción,
/// y la posición desde la esquina superior izquierda de la página.
/// </summary>
public sealed class ImageSizeDialog : SmallDialog
{
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");
    private readonly TextBox _width = Box(), _height = Box(), _percent = Box(), _x = Box(), _y = Box();
    private readonly CheckBox _lock = new() { Content = "Mantener la proporción", IsChecked = true, Margin = new Thickness(0, 6, 0, 0) };
    private readonly double _pageW, _pageH;
    private readonly Rect _original;
    private bool _updating;

    private static TextBox Box() => new() { Width = 80, Padding = new Thickness(3), HorizontalContentAlignment = HorizontalAlignment.Right };

    private ImageSizeDialog(double pageWidthPt, double pageHeightPt, Rect bounds, bool canStretch) : base("Tamaño y posición")
    {
        _pageW = pageWidthPt;
        _pageH = pageHeightPt;
        _original = bounds;

        var grid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        for (int i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int i = 0; i < 4; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Put(UIElement element, int row, int column)
        {
            if (element is FrameworkElement fe) fe.Margin = new Thickness(column % 2 == 0 ? 0 : 6, 4, 16, 4);
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }
        TextBlock L(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
        Put(L("Ancho (cm):"), 0, 0); Put(_width, 0, 1);
        Put(L("Alto (cm):"), 0, 2); Put(_height, 0, 3);
        Put(L("Escala (%):"), 1, 0); Put(_percent, 1, 1);
        Put(L("Desde la izquierda (cm):"), 2, 0); Put(_x, 2, 1);
        Put(L("Desde arriba (cm):"), 2, 2); Put(_y, 2, 3);
        Body.Children.Add(grid);
        Body.Children.Add(_lock);
        if (!canStretch)
        {
            _lock.IsChecked = true;
            _lock.IsEnabled = false;
            _lock.Content = "Mantener la proporción (el texto no se puede deformar)";
        }

        var quick = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        foreach (int p in new[] { 50, 75, 100, 150, 200 })
        {
            var b = new Button { Content = p + " %", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 0) };
            b.Click += (_, _) => _percent.Text = p.ToString(Es);
            quick.Children.Add(b);
        }
        Body.Children.Add(quick);
        Body.Children.Add(Label("Escribe los números con coma decimal (por ejemplo 7,5). Página: " +
                                $"{Cm(pageWidthPt):0.#} × {Cm(pageHeightPt):0.#} cm.", 10));

        _width.Text = Format(Cm(bounds.Width * _pageW));
        _height.Text = Format(Cm(bounds.Height * _pageH));
        _percent.Text = "100";
        _x.Text = Format(Cm(bounds.X * _pageW));
        _y.Text = Format(Cm(bounds.Y * _pageH));

        _width.TextChanged += (_, _) => Linked(fromWidth: true);
        _height.TextChanged += (_, _) => Linked(fromWidth: false);
        _percent.TextChanged += (_, _) => FromPercent();

        var ok = AddButton("Aplicar", isDefault: true);
        ok.Click += (_, _) =>
        {
            if (Result is null)
            {
                MessageBox.Show(this, "Revisa los números: tienen que ser mayores que cero.", "Tamaño y posición",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            DialogResult = true;
        };
        AddButton("Cancelar", isCancel: true);
        Loaded += (_, _) =>
        {
            _width.Focus();
            _width.SelectAll();
        };
    }

    private static double Cm(double points) => points / 72 * 2.54;
    private static double Points(double cm) => cm / 2.54 * 72;
    private static string Format(double value) => value.ToString("0.##", Es);

    private static double? Parse(string text)
    {
        text = text.Trim().Replace('.', ',');
        return double.TryParse(text, NumberStyles.Float, Es, out double value) ? value : null;
    }

    private void Linked(bool fromWidth)
    {
        if (_updating) return;
        _updating = true;
        try
        {
            double aspect = _original.Height * _pageH / (_original.Width * _pageW);
            if (fromWidth && Parse(_width.Text) is { } w && w > 0)
            {
                if (_lock.IsChecked == true) _height.Text = Format(w * aspect);
                _percent.Text = Format(w / Cm(_original.Width * _pageW) * 100);
            }
            else if (!fromWidth && Parse(_height.Text) is { } h && h > 0)
            {
                if (_lock.IsChecked == true) _width.Text = Format(h / aspect);
                _percent.Text = Format(h / Cm(_original.Height * _pageH) * 100);
            }
        }
        finally
        {
            _updating = false;
        }
    }

    private void FromPercent()
    {
        if (_updating || Parse(_percent.Text) is not { } p || p <= 0) return;
        _updating = true;
        try
        {
            _width.Text = Format(Cm(_original.Width * _pageW) * p / 100);
            _height.Text = Format(Cm(_original.Height * _pageH) * p / 100);
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>Rectángulo normalizado resultante, o null si algún número no es válido.</summary>
    private Rect? Result
    {
        get
        {
            if (Parse(_width.Text) is not { } w || Parse(_height.Text) is not { } h ||
                Parse(_x.Text) is not { } x || Parse(_y.Text) is not { } y || w <= 0 || h <= 0)
                return null;
            return new Rect(Points(x) / _pageW, Points(y) / _pageH, Points(w) / _pageW, Points(h) / _pageH);
        }
    }

    public static Rect? Ask(Window owner, double pageWidthPt, double pageHeightPt, Rect bounds, bool canStretch)
    {
        var dialog = new ImageSizeDialog(pageWidthPt, pageHeightPt, bounds, canStretch) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }
}

/// <summary>Recortar una imagen: se arrastra un rectángulo sobre ella; fuera queda oscurecido.</summary>
public sealed class CropDialog : SmallDialog
{
    private readonly BitmapSource _bitmap;
    private readonly Canvas _canvas = new() { Background = Brushes.Transparent, Cursor = Cursors.Cross };
    private readonly ShapePath _shade = new() { Fill = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)), IsHitTestVisible = false };
    private readonly Rectangle _frame = new() { Stroke = Brushes.White, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 }, IsHitTestVisible = false };
    private readonly TextBlock _info = new() { Foreground = Brushes.DimGray, Margin = new Thickness(0, 6, 0, 0) };
    private readonly double _w, _h;
    private Rect _crop;
    private Point? _start;

    private CropDialog(BitmapSource bitmap) : base("Recortar imagen")
    {
        _bitmap = bitmap;
        // Se muestra a un tamaño cómodo (las pequeñas se amplían, las grandes se reducen)
        double scale = Math.Min(620.0 / bitmap.PixelWidth, 440.0 / bitmap.PixelHeight);
        _w = Math.Max(40, bitmap.PixelWidth * scale);
        _h = Math.Max(40, bitmap.PixelHeight * scale);
        _crop = new Rect(0, 0, _w, _h);

        Body.Children.Add(Label("Arrastra sobre la imagen para marcar la parte que quieres conservar.", 0));
        var grid = new Grid { Width = _w, Height = _h, Background = new SolidColorBrush(Color.FromRgb(230, 230, 230)) };
        grid.Children.Add(new Image { Source = bitmap, Stretch = Stretch.Fill, Width = _w, Height = _h });
        _canvas.Width = _w;
        _canvas.Height = _h;
        _canvas.Children.Add(_shade);
        _canvas.Children.Add(_frame);
        grid.Children.Add(_canvas);
        Body.Children.Add(new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = grid, HorizontalAlignment = HorizontalAlignment.Left });
        Body.Children.Add(_info);

        _canvas.MouseLeftButtonDown += (_, e) =>
        {
            _start = Clamp(e.GetPosition(_canvas));
            _canvas.CaptureMouse();
        };
        _canvas.MouseMove += (_, e) =>
        {
            if (_start is not { } s) return;
            var p = Clamp(e.GetPosition(_canvas));
            _crop = new Rect(s, p);
            Draw();
        };
        _canvas.MouseLeftButtonUp += (_, _) =>
        {
            _start = null;
            _canvas.ReleaseMouseCapture();
            if (_crop.Width < 4 || _crop.Height < 4) _crop = new Rect(0, 0, _w, _h);
            Draw();
        };

        var reset = AddButton("Toda la imagen");
        reset.Click += (_, _) =>
        {
            _crop = new Rect(0, 0, _w, _h);
            Draw();
        };
        var ok = AddButton("Recortar", isDefault: true);
        ok.Click += (_, _) => DialogResult = true;
        AddButton("Cancelar", isCancel: true);
        Draw();
    }

    private Point Clamp(Point p) => new(Math.Clamp(p.X, 0, _w), Math.Clamp(p.Y, 0, _h));

    private void Draw()
    {
        _shade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, _w, _h)), new RectangleGeometry(_crop));
        Canvas.SetLeft(_frame, _crop.X);
        Canvas.SetTop(_frame, _crop.Y);
        _frame.Width = _crop.Width;
        _frame.Height = _crop.Height;
        var px = PixelRect;
        _info.Text = $"Se conservan {px.Width} × {px.Height} píxeles de {_bitmap.PixelWidth} × {_bitmap.PixelHeight}.";
    }

    private Int32Rect PixelRect
    {
        get
        {
            double sx = _bitmap.PixelWidth / _w, sy = _bitmap.PixelHeight / _h;
            int x = (int)Math.Round(_crop.X * sx), y = (int)Math.Round(_crop.Y * sy);
            int w = Math.Clamp((int)Math.Round(_crop.Width * sx), 1, _bitmap.PixelWidth - x);
            int h = Math.Clamp((int)Math.Round(_crop.Height * sy), 1, _bitmap.PixelHeight - y);
            return new Int32Rect(x, y, w, h);
        }
    }

    /// <summary>Zona a conservar en píxeles de la imagen, o null si se cancela o no se recorta nada.</summary>
    public static Int32Rect? Ask(Window owner, BitmapSource bitmap)
    {
        var dialog = new CropDialog(bitmap) { Owner = owner };
        if (dialog.ShowDialog() != true) return null;
        var r = dialog.PixelRect;
        return r.Width >= bitmap.PixelWidth && r.Height >= bitmap.PixelHeight ? null : r;
    }
}
