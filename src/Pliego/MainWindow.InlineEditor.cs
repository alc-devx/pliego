using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Pliego.Pdf;

namespace Pliego;

/// <summary>
/// Editor de texto sobre la página: se escribe directamente encima del PDF, como en un procesador de textos.
/// Al aplicar, el texto se recoloca en líneas dentro del ancho del párrafo.
/// </summary>
public partial class MainWindow
{
    private sealed class EditorState
    {
        public required PageItem Page;
        public required FrameworkElement PageElement;
        public TextBlockInfo? Block;               // null = texto nuevo
        public Rect NormRect;                      // posición del editor (0..1 sobre la página mostrada)
        public Point TopLeft;                      // solo texto nuevo: esquina superior izquierda en PDF
        public Point Origin;                       // bloque existente: línea base de la primera línea
        public double WidthPt;
        public double LineSpacing;
        public Vector Ux, Uy;
        public string OriginalText = "";
        public required TextBox Box;
        public required Border Bar;
        public required ToggleButton BoldButton, ItalicButton;
        public required ComboBox FamilyBox, SizeBox, ColorBox, AlignBox;
        public Color OriginalColor;
    }

    private static readonly (string Name, Color Color)[] EditorColors =
    {
        ("Negro", Color.FromRgb(0, 0, 0)), ("Gris oscuro", Color.FromRgb(64, 64, 64)), ("Gris", Color.FromRgb(118, 118, 118)),
        ("Azul", Color.FromRgb(20, 50, 160)), ("Azul claro", Color.FromRgb(0, 112, 192)), ("Verde", Color.FromRgb(20, 120, 50)),
        ("Rojo", Color.FromRgb(190, 20, 20)), ("Naranja", Color.FromRgb(214, 100, 0)), ("Violeta", Color.FromRgb(112, 48, 160)),
        ("Blanco", Color.FromRgb(255, 255, 255))
    };

    private EditorState? _editor;
    private readonly Dictionary<int, (int Version, List<TextBlockInfo> Blocks)> _blockCache = new();
    private HighlightRect? _hover;
    private PageItem? _hoverPage;

    // ------------------------------------------------------------------ bloques

    private List<TextBlockInfo> GetBlocks(int pageIndex)
    {
        if (_doc is null) return new List<TextBlockInfo>();
        int version = _doc.EditVersion;
        if (_blockCache.TryGetValue(pageIndex, out var cached) && cached.Version == version) return cached.Blocks;
        List<TextBlockInfo> blocks;
        try
        {
            blocks = _doc.GetTextBlocks(pageIndex);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error al analizar el texto de la página");
            blocks = new List<TextBlockInfo>();
        }
        _blockCache[pageIndex] = (version, blocks);
        return blocks;
    }

    private TextBlockInfo? BlockAt(PageItem page, double fx, double fy)
    {
        const double pad = 0.004;
        return GetBlocks(page.Index)
            .Where(b => fx >= b.Bounds.Left - pad && fx <= b.Bounds.Right + pad &&
                        fy >= b.Bounds.Top - pad && fy <= b.Bounds.Bottom + pad)
            .OrderBy(b => b.Bounds.Width * b.Bounds.Height)
            .FirstOrDefault();
    }

    private void ShowHover(PageItem? page, Rect? bounds)
    {
        if (_hoverPage is not null && _hover is not null) _hoverPage.Highlights.Remove(_hover);
        _hover = null;
        _hoverPage = null;
        if (page is null || bounds is not { } r) return;
        _hover = new HighlightRect
        {
            Kind = HighlightKind.Hover,
            X = r.X * 1000 - 3,
            Y = r.Y * 1000 - 3,
            W = r.Width * 1000 + 6,
            H = r.Height * 1000 + 6
        };
        _hoverPage = page;
        page.Highlights.Add(_hover);
    }

    // ------------------------------------------------------------------ abrir el editor

    private void OpenEditorForBlock(PageItem page, FrameworkElement element, TextBlockInfo block)
    {
        if (!CheckAllowed(DocAction.Modify)) return;
        ShowHover(null, null);
        var state = CreateEditor(page, element, block.Text, block, block.Bold, block.Italic,
            block.FontSize, block.Color, block.Align, hasBlock: true);
        state.Block = block;
        state.NormRect = block.EditRect;
        state.Origin = block.Origin;
        state.WidthPt = block.Width;
        state.LineSpacing = block.LineSpacing;
        state.Ux = block.Ux;
        state.Uy = block.Uy;
        state.OriginalText = block.Text;
        ShowEditor(state);
        if (block.Unreadable)
        {
            SetStatus("Atención: este PDF no guarda bien los caracteres de este texto (fuente sin mapa Unicode). Borra lo que aparece y escribe el texto completo.");
            return;
        }
        SetStatus(block.LineCount > 1
            ? $"Editando un párrafo de {block.LineCount} líneas. Ctrl+Intro o «Aplicar» para terminar, Esc para cancelar."
            : "Editando texto. Ctrl+Intro o «Aplicar» para terminar, Esc para cancelar.");
    }

    private void OpenEditorForNewText(PageItem page, FrameworkElement element, double fx, double fy)
    {
        if (_doc is null || !CheckAllowed(DocAction.Modify)) return;
        var (point, ux, uy) = _doc.GetDisplayAxes(page.Index, fx, fy);
        const float size = 12;
        double widthPt = Math.Max(80, (1 - fx) * page.WidthPt - 36);
        var state = CreateEditor(page, element, string.Empty, null, false, false, size,
            Colors.Black, TextAlign.Left, hasBlock: false);
        state.TopLeft = point;
        state.WidthPt = widthPt;
        state.LineSpacing = size * 1.25;
        state.Ux = ux;
        state.Uy = uy;
        state.NormRect = new Rect(fx, fy, widthPt / page.WidthPt, size * 1.5 / page.HeightPt);
        ShowEditor(state);
        SetStatus("Escribe el texto. Ctrl+Intro o «Aplicar» para terminar, Esc para cancelar.");
    }

    private const string OriginalFontPrefix = "Original";

    private static string OriginalLabel(TextBlockInfo block)
    {
        string name = block.InstalledFamily ?? FontResolver.Parse(block.OriginalFontName).Family;
        return string.IsNullOrWhiteSpace(name) ? OriginalFontPrefix : $"{OriginalFontPrefix} ({name})";
    }

    private static FontChoice GuessChoice(string family) => family.ToLowerInvariant() switch
    {
        var f when f.Contains("courier") || f.Contains("mono") || f.Contains("consolas") => FontChoice.Mono,
        var f when f.Contains("times") || f.Contains("georgia") || f.Contains("garamond") || f.Contains("antiqua") ||
                   f.Contains("cambria") || f.Contains("serif") && !f.Contains("sans") => FontChoice.Serif,
        _ => FontChoice.Sans
    };

    private EditorState CreateEditor(PageItem page, FrameworkElement element, string text, TextBlockInfo? block,
        bool bold, bool italic, float size, Color color, TextAlign align, bool hasBlock)
    {
        var box = new TextBox
        {
            Text = text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0, 120, 215)),
            BorderThickness = new Thickness(1.5),
            Background = Brushes.White,
            Padding = new Thickness(0)
        };
        TextBlock.SetLineStackingStrategy(box, LineStackingStrategy.BlockLineHeight);

        ToggleButton Toggle(string label, FontWeight weight, FontStyle style, string tip, bool on) => new()
        {
            Content = label, FontWeight = weight, FontStyle = style, Width = 26, IsChecked = on,
            ToolTip = tip, Margin = new Thickness(1, 0, 1, 0), Focusable = false
        };
        var boldButton = Toggle("N", FontWeights.Bold, FontStyles.Normal, "Negrita (Ctrl+B)", bold);
        var italicButton = Toggle("K", FontWeights.Normal, FontStyles.Italic, "Cursiva (Ctrl+I)", italic);

        var familyBox = new ComboBox { Width = 150, Margin = new Thickness(4, 0, 0, 0), ToolTip = "Fuente" };
        if (block is not null) familyBox.Items.Add(OriginalLabel(block));
        foreach (var f in FontResolver.CommonFamilies) familyBox.Items.Add(f);
        if (familyBox.Items.Count == 0) familyBox.Items.Add("Arial");
        familyBox.SelectedIndex = block is not null ? 0 : Math.Max(0, familyBox.Items.IndexOf("Arial"));

        var sizeBox = new ComboBox { Width = 58, IsEditable = true, Margin = new Thickness(4, 0, 0, 0), ToolTip = "Tamaño (pt)" };
        foreach (var s in new[] { 8, 9, 10, 11, 12, 14, 16, 18, 20, 24, 28, 36, 48 }) sizeBox.Items.Add(s.ToString());
        sizeBox.Text = size.ToString("0.#", CultureInfo.InvariantCulture);

        var colorBox = new ComboBox { Width = 96, Margin = new Thickness(4, 0, 0, 0), ToolTip = "Color" };
        bool known = EditorColors.Any(c => c.Color == color);
        if (!known) colorBox.Items.Add("Original");
        foreach (var (name, _) in EditorColors) colorBox.Items.Add(name);
        colorBox.SelectedIndex = known ? Array.FindIndex(EditorColors, c => c.Color == color) : 0;

        var alignBox = new ComboBox { Width = 100, Margin = new Thickness(4, 0, 0, 0), ToolTip = "Alineación" };
        foreach (var a in new[] { "Izquierda", "Centrado", "Derecha", "Justificado" }) alignBox.Items.Add(a);
        alignBox.SelectedIndex = (int)align;

        var apply = new Button { Content = "✔ Aplicar", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(8, 1, 8, 1), Focusable = false };
        var cancel = new Button { Content = "Cancelar", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 1, 6, 1), Focusable = false };

        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        bar.Children.Add(boldButton);
        bar.Children.Add(italicButton);
        bar.Children.Add(familyBox);
        bar.Children.Add(sizeBox);
        bar.Children.Add(colorBox);
        bar.Children.Add(alignBox);
        bar.Children.Add(apply);
        bar.Children.Add(cancel);
        if (hasBlock)
        {
            var duplicate = new Button { Content = "Duplicar", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 1, 6, 1), Focusable = false, ToolTip = "Hacer una copia de este texto debajo (Ctrl+D)" };
            duplicate.Click += (_, _) => DuplicateFromEditor();
            bar.Children.Add(duplicate);
            var delete = new Button { Content = "Eliminar", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 1, 6, 1), Focusable = false };
            delete.Click += (_, _) => DeleteEditorBlock();
            bar.Children.Add(delete);
        }

        var barBorder = new Border
        {
            Child = bar,
            Background = new SolidColorBrush(Color.FromRgb(250, 250, 250)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(160, 160, 160)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4)
        };

        var state = new EditorState
        {
            Page = page,
            PageElement = element,
            Box = box,
            Bar = barBorder,
            BoldButton = boldButton,
            ItalicButton = italicButton,
            FamilyBox = familyBox,
            SizeBox = sizeBox,
            ColorBox = colorBox,
            AlignBox = alignBox,
            OriginalColor = color
        };

        boldButton.Click += (_, _) => ApplyEditorStyle();
        italicButton.Click += (_, _) => ApplyEditorStyle();
        box.TextChanged += (_, _) => { if (_editor?.Box == box) SyncFormatRibbon(); };
        familyBox.SelectionChanged += (_, _) => ApplyEditorStyle();
        sizeBox.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(ApplyEditorStyle);
        sizeBox.LostKeyboardFocus += (_, _) => ApplyEditorStyle();
        colorBox.SelectionChanged += (_, _) => ApplyEditorStyle();
        alignBox.SelectionChanged += (_, _) => ApplyEditorStyle();
        apply.Click += (_, _) => CommitEditor();
        cancel.Click += (_, _) => CloseEditor(commit: false);
        box.SizeChanged += (_, _) => PositionEditor();
        return state;
    }

    private void ShowEditor(EditorState state)
    {
        CloseEditor(commit: false);
        _editor = state;
        EditorLayer.Children.Add(state.Box);
        EditorLayer.Children.Add(state.Bar);
        ApplyEditorStyle();
        ShowTextFormatRibbon(true);
        PositionEditor();
        Dispatcher.BeginInvoke(() =>
        {
            PositionEditor();
            state.Box.Focus();
            state.Box.CaretIndex = state.Box.Text.Length;
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // ------------------------------------------------------------------ estilo y posición

    /// <summary>FamilyName null = fuente original del bloque.</summary>
    private (string? FamilyName, FontChoice Family, bool Bold, bool Italic, float Size, Color Color, TextAlign Align) ReadEditorStyle(EditorState e)
    {
        string selected = e.FamilyBox.SelectedItem as string ?? "Arial";
        string? familyName = selected.StartsWith(OriginalFontPrefix, StringComparison.Ordinal) ? null : selected;
        var family = familyName is null ? (e.Block?.Family ?? FontChoice.Sans) : GuessChoice(familyName);
        float size = float.TryParse(e.SizeBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float s) &&
                     s is > 2 and < 300 ? s : (e.Block?.FontSize ?? 12);
        string? colorName = e.ColorBox.SelectedItem as string;
        var color = colorName is null or "Original"
            ? e.OriginalColor
            : EditorColors.First(c => c.Name == colorName).Color;
        var align = (TextAlign)Math.Max(0, e.AlignBox.SelectedIndex);
        return (familyName, family, e.BoldButton.IsChecked == true, e.ItalicButton.IsChecked == true, size, color, align);
    }

    private void ApplyEditorStyle()
    {
        var e = _editor;
        if (e is null) return;
        var style = ReadEditorStyle(e);
        double scale = 96.0 / 72.0 * _zoom;
        e.Box.FontFamily = new FontFamily(style.FamilyName ?? e.Block?.InstalledFamily ?? style.Family switch
        {
            FontChoice.Serif => "Times New Roman",
            FontChoice.Mono => "Courier New",
            _ => "Arial"
        });
        e.Box.FontWeight = style.Bold ? FontWeights.Bold : FontWeights.Normal;
        e.Box.FontStyle = style.Italic ? FontStyles.Italic : FontStyles.Normal;
        e.Box.FontSize = Math.Max(4, style.Size * scale);
        e.Box.Foreground = new SolidColorBrush(style.Color);
        e.Box.TextAlignment = style.Align switch
        {
            TextAlign.Center => TextAlignment.Center,
            TextAlign.Right => TextAlignment.Right,
            TextAlign.Justify => TextAlignment.Justify,
            _ => TextAlignment.Left
        };
        double spacing = e.Block is { } b ? b.LineSpacing * style.Size / b.FontSize : style.Size * 1.25;
        TextBlock.SetLineHeight(e.Box, Math.Max(1, spacing * scale));
        PositionEditor();
        SyncFormatRibbon();
    }

    private void PositionEditor()
    {
        var e = _editor;
        if (e is null || !e.PageElement.IsLoaded) return;
        Point origin;
        try
        {
            origin = e.PageElement.TranslatePoint(new Point(0, 0), EditorLayer);
        }
        catch (InvalidOperationException)
        {
            return;
        }
        double pageWidth = e.PageElement.ActualWidth;
        double pageHeight = e.PageElement.ActualHeight;
        const double inset = 3; // borde + margen interno del TextBox

        double left = origin.X + e.NormRect.X * pageWidth - inset;
        double top = origin.Y + e.NormRect.Y * pageHeight - inset;
        e.Box.Width = Math.Max(40, e.NormRect.Width * pageWidth + 2 * inset + 4);
        e.Box.MinHeight = Math.Max(20, e.NormRect.Height * pageHeight + 2 * inset);
        Canvas.SetLeft(e.Box, left);
        Canvas.SetTop(e.Box, top);

        e.Bar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double barHeight = e.Bar.DesiredSize.Height;
        double barTop = top - barHeight - 4;
        if (barTop < 0) barTop = top + Math.Max(e.Box.ActualHeight, e.Box.MinHeight) + 4;
        double barLeft = Math.Clamp(left, 0, Math.Max(0, EditorLayer.ActualWidth - e.Bar.DesiredSize.Width));
        Canvas.SetLeft(e.Bar, barLeft);
        Canvas.SetTop(e.Bar, barTop);
    }

    // ------------------------------------------------------------------ aplicar / cerrar

    private void CloseEditor(bool commit)
    {
        if (_editor is null) return;
        if (commit)
        {
            CommitEditor();
            return;
        }
        EditorLayer.Children.Remove(_editor.Box);
        EditorLayer.Children.Remove(_editor.Bar);
        _editor = null;
        ShowTextFormatRibbon(false);
    }

    private void CommitEditor()
    {
        var e = _editor;
        if (e is null || _doc is null) return;
        var style = ReadEditorStyle(e);
        string text = e.Box.Text.Replace("\r\n", "\n").TrimEnd();
        CloseEditor(commit: false);

        var block = e.Block;
        bool sameStyle = block is not null && style.FamilyName is null && style.Bold == block.Bold &&
                         style.Italic == block.Italic && Math.Abs(style.Size - block.FontSize) < 0.05 &&
                         style.Color == block.Color && style.Align == block.Align;
        if (block is not null && text == e.OriginalText && sameStyle) return;
        if (block is null && string.IsNullOrWhiteSpace(text)) return;

        PushUndo();

        // Cambio pequeño con el mismo estilo (una palabra, una cifra, una fecha…): se cambia solo ese trozo
        // y se conserva exactamente su fuente, tamaño y color, y el resto del párrafo (como en Acrobat)
        if (block is not null && sameStyle && text != e.OriginalText)
        {
            bool done = false;
            try
            {
                done = _doc.TryEditInPlace(e.Page.Index, block, text);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Edición en el sitio");
            }
            if (done)
            {
                RefreshPage(e.Page.Index);
                SetStatus("Texto cambiado conservando su formato original (fuente, tamaño y color). Recuerda guardar.");
                return;
            }
        }

        Point origin = block is not null
            ? block.Origin - e.Uy * ((style.Size - block.FontSize) * 0.85)
            : e.TopLeft - e.Uy * (style.Size * 0.85);
        double spacing = block is not null ? block.LineSpacing * style.Size / block.FontSize : style.Size * 1.25;
        bool keepOriginal = block is not null && style.FamilyName is null && style.Bold == block.Bold && style.Italic == block.Italic;
        var layout = new TextLayout(text, origin, e.WidthPt, style.Size, spacing, style.Family, style.Bold,
            style.Italic, style.Color, style.Align, e.Ux, e.Uy,
            SystemFamily: style.FamilyName ?? block?.InstalledFamily,
            KeepOriginalFont: keepOriginal,
            OriginalObjectIndex: block?.MainObjectIndex ?? -1,
            OriginalChars: block?.OriginalChars,
            OriginalFontName: block?.OriginalFontName);

        Guard("No se pudo aplicar el texto.", () =>
        {
            int newLines = _doc.CountLayoutLines(layout, e.Page.Index);
            string font = _doc.ReplaceTextBlock(e.Page.Index, block?.ObjectIndices ?? Array.Empty<int>(), layout);
            RefreshPage(e.Page.Index);
            if (block is not null && newLines > block.LineCount)
                SetStatus($"Hecho con {font}. El texto ocupa ahora {newLines} líneas (antes {block.LineCount}): revisa que no tape lo de debajo. Ctrl+Z para deshacer.");
            else
                SetStatus($"{(block is null ? "Texto añadido" : "Texto cambiado")} con {font}. Recuerda guardar.");
        });
    }

    private void DeleteEditorBlock()
    {
        var e = _editor;
        if (e?.Block is null || _doc is null) return;
        CloseEditor(commit: false);
        PushUndo();
        Guard("No se pudo eliminar el texto.", () =>
        {
            var empty = new TextLayout(string.Empty, e.Block.Origin, 1, 1, 1, FontChoice.Sans, false, false,
                Colors.Black, TextAlign.Left, e.Ux, e.Uy);
            _doc.ReplaceTextBlock(e.Page.Index, e.Block.ObjectIndices, empty);
            RefreshPage(e.Page.Index);
            SetStatus("Texto eliminado. Ctrl+Z para deshacer.");
        });
    }

    /// <summary>Atajos mientras se escribe en el editor. Devuelve true si la tecla se ha gestionado.</summary>
    private bool HandleEditorKeys(KeyEventArgs args, Key key, bool ctrl)
    {
        var e = _editor;
        if (e is null || !e.Box.IsKeyboardFocusWithin) return false;
        if (key == Key.Escape)
        {
            CloseEditor(commit: false);
            SetStatus("Edición cancelada.");
            args.Handled = true;
            return true;
        }
        if (ctrl && key == Key.Enter)
        {
            CommitEditor();
            args.Handled = true;
            return true;
        }
        if (ctrl && key == Key.B)
        {
            e.BoldButton.IsChecked = e.BoldButton.IsChecked != true;
            ApplyEditorStyle();
            args.Handled = true;
            return true;
        }
        if (ctrl && key == Key.I)
        {
            e.ItalicButton.IsChecked = e.ItalicButton.IsChecked != true;
            ApplyEditorStyle();
            args.Handled = true;
            return true;
        }
        if (ctrl && key == Key.D)
        {
            DuplicateFromEditor();
            args.Handled = true;
            return true;
        }
        if (ctrl && key == Key.S)
        {
            CommitEditor();
            return false; // que siga y guarde
        }
        // El resto (Ctrl+Z dentro del cuadro, flechas, etc.) lo gestiona el propio cuadro de texto
        return true;
    }
}
