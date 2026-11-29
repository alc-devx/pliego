using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Pliego.Pdf;

namespace Pliego;

/// <summary>
/// Pestaña «Formato de texto» de la cinta, como en Word: aparece al editar un texto y muestra
/// su fuente, tamaño, estilo, color y alineación. Va sincronizada con la barra pequeña que flota sobre el texto.
/// También: duplicar un texto.
/// </summary>
public partial class MainWindow
{
    private static readonly int[] FontSizes = { 6, 7, 8, 9, 10, 11, 12, 14, 16, 18, 20, 22, 24, 28, 32, 36, 48, 60, 72 };

    private bool _syncingFormat;
    private int _tabBeforeFormat = -1;

    private void InitTextFormatRibbon()
    {
        foreach (int s in FontSizes) FmtSize.Items.Add(s.ToString(CultureInfo.InvariantCulture));

        FmtFamily.SelectionChanged += (_, _) => FromRibbon(e =>
        {
            if (FmtFamily.SelectedItem is ComboBoxItem { Tag: string name }) e.FamilyBox.SelectedItem = name;
        });
        FmtFamily.DropDownClosed += (_, _) => FocusEditorBox();
        FmtSize.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(() => FromRibbon(e => e.SizeBox.Text = FmtSize.Text));
        FmtSize.DropDownClosed += (_, _) => FocusEditorBox();
        FmtSize.LostKeyboardFocus += (_, _) => FromRibbon(e => e.SizeBox.Text = FmtSize.Text);
        FmtSize.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            FromRibbon(e => e.SizeBox.Text = FmtSize.Text);
            FocusEditorBox();
            args.Handled = true;
        };
        FmtGrow.Click += (_, _) => StepFontSize(bigger: true);
        FmtShrink.Click += (_, _) => StepFontSize(bigger: false);
        FmtBold.Click += (_, _) => { FromRibbon(e => e.BoldButton.IsChecked = FmtBold.IsChecked); FocusEditorBox(); };
        FmtItalic.Click += (_, _) => { FromRibbon(e => e.ItalicButton.IsChecked = FmtItalic.IsChecked); FocusEditorBox(); };
        var aligns = new[] { FmtAlignLeft, FmtAlignCenter, FmtAlignRight, FmtAlignJustify };
        for (int i = 0; i < aligns.Length; i++)
        {
            int index = i;
            aligns[i].Click += (_, _) => { FromRibbon(e => e.AlignBox.SelectedIndex = index); FocusEditorBox(); };
        }
        FmtDuplicate.Click += (_, _) => DuplicateFromEditor();
        FmtDelete.Click += (_, _) => DeleteEditorBlock();
        FmtApply.Click += (_, _) => CommitEditor();
        FmtCancel.Click += (_, _) => CloseEditor(commit: false);
    }

    private void FromRibbon(Action<EditorState> change)
    {
        if (_syncingFormat || _editor is null) return;
        change(_editor);
        ApplyEditorStyle();
    }

    private void FocusEditorBox()
    {
        var e = _editor;
        if (e is null) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_editor == e) e.Box.Focus();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void StepFontSize(bool bigger)
    {
        var e = _editor;
        if (e is null) return;
        float current = ReadEditorStyle(e).Size;
        float next = bigger
            ? FontSizes.Where(s => s > current + 0.05).Select(s => (float)s).DefaultIfEmpty(current + 4).First()
            : FontSizes.Where(s => s < current - 0.05).Select(s => (float)s).DefaultIfEmpty(Math.Max(4, current - 1)).Last();
        e.SizeBox.Text = next.ToString("0.#", CultureInfo.InvariantCulture);
        ApplyEditorStyle();
        FocusEditorBox();
    }

    /// <summary>Muestra la pestaña al abrir el editor y la quita al cerrarlo (volviendo a la pestaña de antes).</summary>
    private void ShowTextFormatRibbon(bool show)
    {
        if (show)
        {
            if (TextFormatTabItem.Visibility != Visibility.Visible)
            {
                _tabBeforeFormat = Ribbon.SelectedIndex;
                TextFormatTabItem.Visibility = Visibility.Visible;
            }
            Ribbon.SelectedItem = TextFormatTabItem;
            SyncFormatRibbon();
            return;
        }
        if (TextFormatTabItem.Visibility != Visibility.Visible) return;
        bool wasSelected = ReferenceEquals(Ribbon.SelectedItem, TextFormatTabItem);
        TextFormatTabItem.Visibility = Visibility.Collapsed;
        if (wasSelected) Ribbon.SelectedIndex = _tabBeforeFormat >= 0 && _tabBeforeFormat < Ribbon.Items.Count - 1 ? _tabBeforeFormat : 0;
    }

    /// <summary>Copia el estado del editor a la cinta.</summary>
    private void SyncFormatRibbon()
    {
        var e = _editor;
        if (e is null) return;
        _syncingFormat = true;
        try
        {
            var names = e.FamilyBox.Items.Cast<object>().Select(i => i.ToString() ?? "").ToList();
            var current = FmtFamily.Items.Cast<ComboBoxItem>().Select(i => i.Tag as string ?? "").ToList();
            if (!names.SequenceEqual(current))
            {
                FmtFamily.Items.Clear();
                foreach (string name in names)
                {
                    string shown = name.StartsWith(OriginalFontPrefix, StringComparison.Ordinal)
                        ? e.Block?.InstalledFamily ?? "Segoe UI"
                        : name;
                    FmtFamily.Items.Add(new ComboBoxItem { Content = name, Tag = name, FontFamily = new FontFamily(shown), FontSize = 13 });
                }
            }
            string? selected = e.FamilyBox.SelectedItem as string;
            FmtFamily.SelectedItem = FmtFamily.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == selected);
            if (FmtSize.Text != e.SizeBox.Text) FmtSize.Text = e.SizeBox.Text;
            FmtBold.IsChecked = e.BoldButton.IsChecked == true;
            FmtItalic.IsChecked = e.ItalicButton.IsChecked == true;
            var aligns = new[] { FmtAlignLeft, FmtAlignCenter, FmtAlignRight, FmtAlignJustify };
            for (int i = 0; i < aligns.Length; i++) aligns[i].IsChecked = e.AlignBox.SelectedIndex == i;
            BuildColorSwatches(e);
            FmtDelete.IsEnabled = e.Block is not null;
            FmtDuplicate.IsEnabled = e.Block is not null || e.Box.Text.Trim().Length > 0;
            FmtInfo.Text = e.Block is { } block ? "Texto original: " + DescribeBlock(block) : "Texto nuevo";
        }
        finally
        {
            _syncingFormat = false;
        }
    }

    private void BuildColorSwatches(EditorState e)
    {
        FmtColors.Children.Clear();
        string? selected = e.ColorBox.SelectedItem as string;
        foreach (var item in e.ColorBox.Items)
        {
            string name = item.ToString() ?? "";
            var color = name == "Original" ? e.OriginalColor : EditorColors.First(c => c.Name == name).Color;
            bool on = name == selected;
            var swatch = new Button
            {
                Width = 18, Height = 18, Margin = new Thickness(1), Cursor = Cursors.Hand, Focusable = false,
                ToolTip = name == "Original" ? "Color original del texto" : name,
                Template = SwatchTemplate(color, on, name == "Original")
            };
            AutomationProperties.SetName(swatch, "Color " + name);
            swatch.Click += (_, _) => { FromRibbon(ed => ed.ColorBox.SelectedItem = name); FocusEditorBox(); };
            FmtColors.Children.Add(swatch);
        }
    }

    private static ControlTemplate SwatchTemplate(Color color, bool selected, bool original)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new SolidColorBrush(color));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(selected ? 2.5 : 1));
        border.SetValue(Border.BorderBrushProperty, selected
            ? new SolidColorBrush(Color.FromRgb(0x7A, 0x3F, 0xB8))
            : new SolidColorBrush(Color.FromRgb(0xB0, 0xB8, 0xC4)));
        if (original)
        {
            var mark = new FrameworkElementFactory(typeof(TextBlock));
            mark.SetValue(TextBlock.TextProperty, "O");
            mark.SetValue(TextBlock.FontSizeProperty, 9.0);
            mark.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
            mark.SetValue(TextBlock.ForegroundProperty, color.R + color.G + color.B > 380 ? Brushes.Black : Brushes.White);
            mark.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            mark.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(mark);
        }
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    /// <summary>"Calibri, 11 pt, negrita": lo que es el texto, como lo enseñaría Word.</summary>
    private static string DescribeBlock(TextBlockInfo block)
    {
        string family = block.InstalledFamily ?? FontResolver.Parse(block.OriginalFontName).Family;
        if (string.IsNullOrWhiteSpace(family)) family = block.Family switch
        {
            FontChoice.Serif => "con remates (tipo Times)",
            FontChoice.Mono => "de ancho fijo (tipo Courier)",
            _ => "sin remates (tipo Arial)"
        };
        var parts = new List<string> { family, block.FontSize.ToString("0.#", CultureInfo.CurrentCulture) + " pt" };
        if (block.Bold) parts.Add("negrita");
        if (block.Italic) parts.Add("cursiva");
        if (block.LineCount > 1) parts.Add($"{block.LineCount} líneas");
        return string.Join(", ", parts);
    }

    // ------------------------------------------------------------------ duplicar texto

    /// <summary>
    /// Copia exacta del texto justo debajo: cada trozo conserva su fuente, tamaño, color y estilo
    /// (si el párrafo tiene una palabra en negrita o en rojo, la copia también). Queda seleccionada para moverla.
    /// </summary>
    private void DuplicateTextBlock(PageItem page, FrameworkElement element, TextBlockInfo block)
    {
        if (_doc is null) return;
        // Separación de una línea en blanco: así la copia es un párrafo aparte (no se une al original al editar)
        double shift = Math.Max(block.LineCount * block.LineSpacing + block.LineSpacing * 1.2,
                                (block.LineCount - 1) * block.LineSpacing + block.FontSize * 2.3);
        bool below = block.Bounds.Bottom + shift / page.HeightPt <= 0.985;
        Vector move = below ? -block.Uy * shift : block.Ux * 14 - block.Uy * 14;

        if (_clickMode != DefaultMode) SetClickMode(DefaultMode, string.Empty);
        ClearSelection();
        PushUndo();
        Guard("No se pudo duplicar el texto.", () =>
        {
            var created = _doc.DuplicateObjects(page.Index, block.ObjectIndices, move.X, move.Y);
            if (created.Count == 0)
            {
                // Fuente sin mapa de caracteres: se escribe de nuevo con el estilo principal
                var layout = new TextLayout(block.Text, block.Origin + move, block.Width, block.FontSize, block.LineSpacing,
                    block.Family, block.Bold, block.Italic, block.Color, block.Align, block.Ux, block.Uy,
                    SystemFamily: block.InstalledFamily, KeepOriginalFont: true, OriginalObjectIndex: block.MainObjectIndex,
                    OriginalChars: block.OriginalChars, OriginalFontName: block.OriginalFontName);
                int before = GetBlocks(page.Index).SelectMany(b => b.ObjectIndices).DefaultIfEmpty(-1).Max();
                _doc.ReplaceTextBlock(page.Index, Array.Empty<int>(), layout);
                created = Enumerable.Range(before + 1, 1000).ToList();
            }
            RefreshPage(page.Index);
            int first = created.Min();
            var copy = GetBlocks(page.Index)
                .Where(b => b.ObjectIndices.Length > 0 && b.ObjectIndices.Min() >= first)
                .OrderByDescending(b => b.Text.Length)
                .FirstOrDefault();
            if (copy is not null) Select(page, element, new SelectedItem(null, copy, copy.Bounds));
            SetStatus("Texto duplicado tal cual" + (below ? " debajo" : "") +
                      ": arrástralo a su sitio o haz doble clic para cambiarlo. Ctrl+Z para deshacer.");
        });
    }

    /// <summary>Duplica todo lo seleccionado (texto e imágenes) un poco desplazado, tal cual está.</summary>
    private void DuplicateItems(Selection selection)
    {
        if (_doc is null) return;
        var page = selection.Page;
        var element = selection.Element;
        double dfx = 14 / page.WidthPt, dfy = 14 / page.HeightPt;
        var bounds = selection.Bounds;
        if (bounds.Bottom + dfy > 1) dfy = -dfy;
        if (bounds.Right + dfx > 1) dfx = -dfx;
        ClearSelection();
        PushUndo();
        Guard("No se pudo duplicar.", () =>
        {
            var offset = _doc.DisplayOffsetToPage(page.Index, dfx, dfy);
            var created = _doc.DuplicateObjects(page.Index, selection.Indices, offset.X, offset.Y);
            RefreshPage(page.Index);
            if (created.Count == 0)
            {
                SetStatus("No se pudo duplicar lo seleccionado.");
                return;
            }
            int first = created.Min();
            var shifted = new Rect(bounds.X + dfx, bounds.Y + dfy, bounds.Width, bounds.Height);
            shifted.Inflate(0.01, 0.01);
            var items = ItemsIn(page, shifted)
                .Where(i => i.ImageIndex is { } index ? index >= first : i.Block!.ObjectIndices.Min() >= first)
                .ToList();
            if (items.Count > 0) SetSelection(page, element, items);
            SetStatus($"Duplicado ({created.Count} {(created.Count == 1 ? "elemento" : "elementos")}): arrástralo a su sitio. Ctrl+Z para deshacer.");
        });
    }

    /// <summary>Desde el editor: aplica lo escrito y duplica el resultado.</summary>
    private void DuplicateFromEditor()
    {
        var e = _editor;
        if (e is null) return;
        var page = e.Page;
        var element = e.PageElement;
        double fx = e.NormRect.X + Math.Min(0.004, e.NormRect.Width / 2);
        double fy = e.NormRect.Y + Math.Min(0.006, e.NormRect.Height / 2);
        CommitEditor();
        var block = BlockAt(page, fx, fy);
        if (block is null)
        {
            SetStatus("No se encontró el texto para duplicarlo.");
            return;
        }
        DuplicateTextBlock(page, element, block);
    }
}
