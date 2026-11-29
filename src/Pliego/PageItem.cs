using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pliego;

/// <summary>Una página en pantalla: tamaño, imagen renderizada, miniatura y resaltados de búsqueda.</summary>
public sealed class PageItem : INotifyPropertyChanged
{
    public const double ThumbWidthDip = 120;

    private double _displayWidth;
    private double _displayHeight;
    private BitmapSource? _image;
    private BitmapSource? _thumbnail;

    public PageItem(int index, double widthPt, double heightPt)
    {
        Index = index;
        WidthPt = widthPt > 0 ? widthPt : 595;
        HeightPt = heightPt > 0 ? heightPt : 842;
    }

    public int Index { get; }
    public int Number => Index + 1;
    public double WidthPt { get; }
    public double HeightPt { get; }

    public double ThumbWidth => ThumbWidthDip;
    public double ThumbHeight => Math.Round(ThumbWidthDip * HeightPt / WidthPt);

    public double DisplayWidth
    {
        get => _displayWidth;
        private set => Set(ref _displayWidth, value);
    }

    public double DisplayHeight
    {
        get => _displayHeight;
        private set => Set(ref _displayHeight, value);
    }

    public BitmapSource? Image
    {
        get => _image;
        set => Set(ref _image, value);
    }

    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        set => Set(ref _thumbnail, value);
    }

    /// <summary>Escala (zoom × DPI) con la que se generó <see cref="Image"/>.</summary>
    public double RenderedScale { get; set; }

    public ObservableCollection<HighlightRect> Highlights { get; } = new();

    /// <summary>1 punto PDF = 96/72 píxeles lógicos a zoom 100 %.</summary>
    public void SetZoom(double zoom)
    {
        DisplayWidth = Math.Max(1, Math.Round(WidthPt * 96.0 / 72.0 * zoom));
        DisplayHeight = Math.Max(1, Math.Round(HeightPt * 96.0 / 72.0 * zoom));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

public enum HighlightKind { Search, Hover, Frame, Form }

/// <summary>Rectángulo dibujado sobre la página (búsqueda, contorno al pasar el ratón, marco al arrastrar) en un espacio de 1000×1000.</summary>
public sealed class HighlightRect : INotifyPropertyChanged
{
    private static readonly Brush NormalBrush = Frozen(Color.FromArgb(90, 255, 214, 0));
    private static readonly Brush CurrentBrush = Frozen(Color.FromArgb(140, 255, 110, 0));
    private static readonly Brush HoverFill = Frozen(Color.FromArgb(28, 0, 120, 215));
    private static readonly Brush HoverStroke = Frozen(Color.FromArgb(220, 0, 120, 215));
    private static readonly Brush FrameFill = Frozen(Color.FromArgb(35, 46, 160, 67));
    private static readonly Brush FrameStroke = Frozen(Color.FromArgb(230, 46, 140, 67));
    private static readonly Brush FormFill = Frozen(Color.FromArgb(70, 120, 170, 255));

    private bool _isCurrent;

    public double X { get; init; }
    public double Y { get; init; }
    public double W { get; init; }
    public double H { get; init; }
    public HighlightKind Kind { get; init; }

    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent == value) return;
            _isCurrent = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Fill)));
        }
    }

    public Brush Fill => Kind switch
    {
        HighlightKind.Hover => HoverFill,
        HighlightKind.Frame => FrameFill,
        HighlightKind.Form => FormFill,
        _ => _isCurrent ? CurrentBrush : NormalBrush
    };

    public Brush? Stroke => Kind switch
    {
        HighlightKind.Hover => HoverStroke,
        HighlightKind.Frame => FrameStroke,
        _ => null
    };

    public double StrokeThickness => Kind is HighlightKind.Search or HighlightKind.Form ? 0 : 1.6;

    public event PropertyChangedEventHandler? PropertyChanged;

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
