using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Pliego.Pdf;

namespace Pliego;

/// <summary>
/// Pestaña «Comentar» (resaltar, subrayar, tachar, notas, formas y dibujo a mano), tablas,
/// números de página, marca de agua y el tamaño de la interfaz.
/// </summary>
public partial class MainWindow
{
    private TableSpec? _pendingTable;

    /// <summary>Herramientas que siguen activas tras usarlas (para resaltar varias frases seguidas).</summary>
    private static bool IsStickyMode(ClickMode mode) =>
        mode is ClickMode.Highlight or ClickMode.Underline or ClickMode.StrikeOut or ClickMode.Ink or ClickMode.Redact;

    private static bool IsDragMode(ClickMode mode) =>
        mode is ClickMode.PlaceImage or ClickMode.PlaceHandwriting or ClickMode.PlaceDigitalSignature or ClickMode.PlaceTable
            or ClickMode.Highlight or ClickMode.Underline or ClickMode.StrikeOut or ClickMode.Rectangle or ClickMode.Ellipse
            or ClickMode.Redact;

    // ------------------------------------------------------------------ colores

    private Color MarkupColor(ClickMode mode)
    {
        if (MarkupColorBox.SelectedItem is ComboBoxItem { Tag: string hex } && hex.Length == 7)
            return (Color)ColorConverter.ConvertFromString(hex);
        return mode switch
        {
            ClickMode.Highlight => Color.FromRgb(0xFF, 0xE0, 0x3D),
            ClickMode.Note => Color.FromRgb(0xFF, 0xD2, 0x3F),
            ClickMode.Underline => Color.FromRgb(0x1F, 0x6F, 0xC5),
            _ => Color.FromRgb(0xD3, 0x2F, 0x2F)
        };
    }

    // ------------------------------------------------------------------ botones de la cinta

    private void StartTool(ClickMode mode, string message)
    {
        if (_doc is null) return;
        if (_clickMode == mode)
        {
            CancelClickMode(); // pulsar otra vez el mismo botón la desactiva
            return;
        }
        SetClickMode(mode, message);
    }

    private void Highlight_Click(object sender, RoutedEventArgs e) =>
        StartTool(ClickMode.Highlight, "Resaltar: arrastra sobre el texto. Sigue activo para resaltar más; Esc para terminar.");

    private void Underline_Click(object sender, RoutedEventArgs e) =>
        StartTool(ClickMode.Underline, "Subrayar: arrastra sobre el texto. Esc para terminar.");

    private void StrikeOut_Click(object sender, RoutedEventArgs e) =>
        StartTool(ClickMode.StrikeOut, "Tachar: arrastra sobre el texto. Esc para terminar.");

    private void Note_Click(object sender, RoutedEventArgs e) =>
        StartTool(ClickMode.Note, "Nota: haz clic donde quieras dejarla.");

    private void Rectangle_Click(object sender, RoutedEventArgs e) =>
        StartTool(ClickMode.Rectangle, "Rectángulo: arrastra para dibujarlo.");

    private void Ellipse_Click(object sender, RoutedEventArgs e) =>
        StartTool(ClickMode.Ellipse, "Círculo: arrastra para dibujarlo.");

    // ------------------------------------------------------------------ rellenar como en papel (pestaña Firmar)

    private void MarkCheck_Click(object sender, RoutedEventArgs e) =>
        StartTool(ClickMode.MarkCheck, "Marcar ✓: haz clic en el centro de cada casilla. Esc para terminar.");

    private void MarkCross_Click(object sender, RoutedEventArgs e) =>
        StartTool(ClickMode.MarkCross, "Marcar ✗: haz clic en el centro de cada casilla. Esc para terminar.");

    private void MarkDot_Click(object sender, RoutedEventArgs e) =>
        StartTool(ClickMode.MarkDot, "Punto: haz clic en el centro de cada círculo. Esc para terminar.");

    private void MarkDate_Click(object sender, RoutedEventArgs e) =>
        StartTool(ClickMode.MarkDate, $"Fecha: haz clic donde empiece «{DateTime.Now:dd/MM/yyyy}».");

    private double MarkSize => MarkSizeBox.SelectedItem is ComboBoxItem { Tag: string tag } &&
                               double.TryParse(tag, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double size)
        ? size : 11;

    /// <summary>Marca (✓ ✗ ●) centrada donde se hace clic, o la fecha de hoy. Las marcas siguen activas para marcar varias casillas.</summary>
    private void AddMarkAt(PageItem page, ClickMode mode, double fx, double fy)
    {
        if (_doc is null) return;
        var color = MarkupColorBox.SelectedItem is ComboBoxItem { Tag: string hex } && hex.Length == 7
            ? (Color)ColorConverter.ConvertFromString(hex)
            : Color.FromRgb(0x10, 0x10, 0x10);
        PushUndo(DocAction.Annotate);
        Guard("No se pudo poner la marca.", () =>
        {
            if (mode == ClickMode.MarkDate)
            {
                SetClickMode(DefaultMode, string.Empty);
                double size = MarkSize;
                // El clic marca el centro de la línea: el texto empieza ahí y queda centrado en altura
                _doc.AddText(page.Index, fx, Math.Max(0, fy - size * 0.5 / page.HeightPt), DateTime.Now.ToString("dd/MM/yyyy"),
                    (float)size, FontChoice.Sans, false, color.R, color.G, color.B);
                RefreshPage(page.Index);
                SetStatus("Fecha puesta. Ctrl+Z para deshacer; con «Seleccionar» puedes moverla.");
                return;
            }
            var kind = mode switch { ClickMode.MarkCheck => MarkKind.Check, ClickMode.MarkCross => MarkKind.Cross, _ => MarkKind.Dot };
            _doc.AddMark(page.Index, fx, fy, kind, MarkSize, color);
            RefreshPage(page.Index);
            SetStatus("Marcada. Sigue haciendo clic en otras casillas, Ctrl+Z para deshacer la última, Esc para terminar.");
        });
    }

    private void Ink_Click(object sender, RoutedEventArgs e) =>
        StartTool(ClickMode.Ink, "Dibujo a mano: dibuja con el ratón (o el lápiz). Esc para terminar.");

    private void Table_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        var spec = TableDialog.Ask(this);
        if (spec is null) return;
        _pendingTable = spec;
        SetClickMode(ClickMode.PlaceTable, "Haz clic donde empiece la tabla (esquina de arriba a la izquierda), o arrastra para marcar su ancho.");
    }

    private void PageNumbers_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        var options = PageNumbersDialog.Ask(this);
        if (options is null) return;
        PushUndo();
        Guard("No se pudieron poner los números de página.", () =>
        {
            using (new WaitCursor())
            {
                var pages = options.SkipFirstPage ? Enumerable.Range(1, Math.Max(0, _doc.PageCount - 1)).ToList() : null;
                int first = options.SkipFirstPage ? options.First - 1 : options.First;
                _doc.AddPageNumbers(options.Format, options.Position, options.Size, first, pages);
            }
            RebuildPages(_currentPage);
            SetStatus("Números de página añadidos. Ctrl+Z para deshacer.");
        });
    }

    private void Watermark_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        var options = WatermarkDialog.Ask(this);
        if (options is null) return;
        PushUndo();
        Guard("No se pudo poner la marca de agua.", () =>
        {
            using (new WaitCursor()) _doc.AddWatermark(options.Text, options.Color, options.Opacity);
            RebuildPages(_currentPage);
            SetStatus($"Marca de agua «{options.Text}» añadida. Ctrl+Z para deshacer.");
        });
    }

    // ------------------------------------------------------------------ colocar (llamado desde FinishPlacement)

    private void FinishCommentPlacement(PageItem page, ClickMode mode, double fx, double fy, Rect? dragged)
    {
        if (_doc is null) return;
        switch (mode)
        {
            case ClickMode.PlaceTable when _pendingTable is { } spec:
            {
                _pendingTable = null;
                double margin = 36 / page.WidthPt;
                var area = dragged is { Width: > 0.05 } d
                    ? new Rect(d.X, d.Y, d.Width, d.Height)
                    : new Rect(fx, fy, Math.Max(0.2, 1 - margin - fx), 0);
                PushUndo(DocAction.Annotate);
                Guard("No se pudo crear la tabla.", () =>
                {
                    double height = _doc.AddTable(page.Index, area, spec);
                    RefreshPage(page.Index);
                    SetStatus(area.Y + height > 1
                        ? "Tabla creada, pero no cabe entera en la página: Ctrl+Z y colócala más arriba o con letra más pequeña."
                        : "Tabla creada. Doble clic en una celda para cambiar su texto. Ctrl+Z para deshacer.");
                });
                break;
            }

            case ClickMode.Highlight or ClickMode.Underline or ClickMode.StrikeOut:
            {
                if (dragged is not { } area)
                {
                    SetStatus("Arrastra sobre el texto que quieras marcar.");
                    return;
                }
                var kind = mode switch
                {
                    ClickMode.Highlight => MarkupKind.Highlight,
                    ClickMode.Underline => MarkupKind.Underline,
                    _ => MarkupKind.StrikeOut
                };
                PushUndo(DocAction.Annotate);
                Guard("No se pudo marcar el texto.", () =>
                {
                    int lines = _doc.AddTextMarkup(page.Index, area, kind, MarkupColor(mode));
                    if (lines == 0)
                    {
                        DropLastUndo(); // no ha cambiado nada
                        SetStatus("Ahí no hay texto (si es un documento escaneado, no se puede marcar).");
                        return;
                    }
                    RefreshPage(page.Index);
                    SetStatus($"Marcado ({lines} {(lines == 1 ? "línea" : "líneas")}). Sigue arrastrando para marcar más, o Esc.");
                });
                break;
            }

            case ClickMode.Redact:
            {
                if (dragged is { Width: > 0.003, Height: > 0.003 } zone) ApplyRedaction(page, zone);
                else SetStatus("Arrastra un rectángulo sobre lo que quieras tachar.");
                break;
            }

            case ClickMode.Rectangle or ClickMode.Ellipse:
            {
                var area = dragged is { Width: > 0.01, Height: > 0.005 } d ? d : CenteredRect(page, fx, fy, 120, 60);
                PushUndo(DocAction.Annotate);
                Guard("No se pudo dibujar la forma.", () =>
                {
                    _doc.AddShape(page.Index, area, mode == ClickMode.Rectangle ? ShapeKind.Rectangle : ShapeKind.Ellipse, MarkupColor(mode));
                    RefreshPage(page.Index);
                    SetStatus("Forma añadida. Clic derecho encima para borrarla. Ctrl+Z para deshacer.");
                });
                break;
            }
        }
    }

    private void AddNoteAt(PageItem page, double fx, double fy)
    {
        if (_doc is null) return;
        SetClickMode(DefaultMode, string.Empty);
        string? text = NoteDialog.Ask(this);
        if (string.IsNullOrWhiteSpace(text)) return;
        PushUndo(DocAction.Annotate);
        Guard("No se pudo crear la nota.", () =>
        {
            _doc.AddNote(page.Index, fx, fy, text, MarkupColor(ClickMode.Note));
            RefreshPage(page.Index);
            SetStatus("Nota añadida. Haz clic en ella para leerla o cambiarla.");
        });
    }

    // ------------------------------------------------------------------ dibujo a mano

    private sealed record InkStroke(PageItem Page, FrameworkElement Element, List<Point> Points, Polyline Line);
    private InkStroke? _ink;

    private void StartInk(PageItem page, FrameworkElement element, double fx, double fy)
    {
        var color = MarkupColor(ClickMode.Ink);
        var line = new Polyline { Stroke = new SolidColorBrush(color), StrokeThickness = 2 * _zoom, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
        EditorLayer.Children.Add(line);
        _ink = new InkStroke(page, element, new List<Point>(), line);
        AddInkPoint(fx, fy);
        element.CaptureMouse();
    }

    private void AddInkPoint(double fx, double fy)
    {
        if (_ink is not { } ink) return;
        if (ink.Points.Count > 0)
        {
            var last = ink.Points[^1];
            if (Math.Abs(last.X - fx) < 0.0015 && Math.Abs(last.Y - fy) < 0.0015) return;
        }
        ink.Points.Add(new Point(fx, fy));
        try
        {
            var p = ink.Element.TranslatePoint(new Point(fx * ink.Element.ActualWidth, fy * ink.Element.ActualHeight), EditorLayer);
            ink.Line.Points.Add(p);
        }
        catch (InvalidOperationException)
        {
            // la página ya no está en pantalla
        }
    }

    private void FinishInk()
    {
        if (_ink is not { } ink || _doc is null) return;
        _ink = null;
        ink.Element.ReleaseMouseCapture();
        EditorLayer.Children.Remove(ink.Line);
        if (ink.Points.Count < 2) return;
        PushUndo(DocAction.Annotate);
        Guard("No se pudo guardar el dibujo.", () =>
        {
            _doc.AddInk(ink.Page.Index, ink.Points, MarkupColor(ClickMode.Ink));
            RefreshPage(ink.Page.Index);
            SetStatus("Trazo añadido. Sigue dibujando o pulsa Esc. Ctrl+Z para deshacer.");
        });
    }

    // ------------------------------------------------------------------ comentarios existentes

    private AnnotationInfo? AnnotationAt(PageItem page, double fx, double fy)
    {
        if (_doc is null) return null;
        try
        {
            double padX = 4 / page.WidthPt, padY = 4 / page.HeightPt;
            return _doc.GetAnnotations(page.Index)
                .Where(a => new Rect(a.Bounds.X - padX, a.Bounds.Y - padY, a.Bounds.Width + 2 * padX, a.Bounds.Height + 2 * padY).Contains(fx, fy))
                .OrderBy(a => a.Bounds.Width * a.Bounds.Height)
                .FirstOrDefault();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "No se pudieron leer los comentarios");
            return null;
        }
    }

    /// <summary>Clic (modo Seleccionar) sobre una nota: leerla o cambiarla.</summary>
    private bool TryNoteClick(PageItem page, double fx, double fy)
    {
        var note = AnnotationAt(page, fx, fy);
        if (note is not { Subtype: 1 }) return false;
        EditNote(page, note);
        return true;
    }

    private void EditNote(PageItem page, AnnotationInfo note)
    {
        string? text = NoteDialog.Ask(this, note.Contents, existing: true);
        if (text is null || text == note.Contents) return;
        PushUndo(DocAction.Annotate);
        Guard("No se pudo cambiar la nota.", () =>
        {
            if (text.Length == 0) _doc!.DeleteAnnotation(page.Index, note.Index);
            else _doc!.SetAnnotationContents(page.Index, note.Index, text);
            RefreshPage(page.Index);
            SetStatus(text.Length == 0 ? "Nota borrada." : "Nota guardada.");
        });
    }

    private void DeleteAnnotation(PageItem page, AnnotationInfo annotation)
    {
        PushUndo(DocAction.Annotate);
        Guard("No se pudo borrar el comentario.", () =>
        {
            _doc!.DeleteAnnotation(page.Index, annotation.Index);
            RefreshPage(page.Index);
            SetStatus($"{annotation.KindLabel} borrado. Ctrl+Z para deshacer.");
        });
    }

    /// <summary>Opciones del clic derecho cuando hay un comentario debajo del ratón.</summary>
    private void AddAnnotationMenuItems(ContextMenu menu, PageItem page, double fx, double fy)
    {
        var annotation = AnnotationAt(page, fx, fy);
        if (annotation is null) return;
        if (annotation.Subtype == 1)
        {
            var edit = new MenuItem { Header = "Leer o cambiar la nota…" };
            edit.Click += (_, _) => EditNote(page, annotation);
            menu.Items.Add(edit);
        }
        var delete = new MenuItem { Header = $"Borrar comentario ({annotation.KindLabel.ToLowerInvariant()})" };
        delete.Click += (_, _) => DeleteAnnotation(page, annotation);
        menu.Items.Add(delete);
        menu.Items.Add(new Separator());
    }

    // ------------------------------------------------------------------ tamaño de la interfaz (accesibilidad)

    private static readonly double[] UiScales = { 1.0, 1.15, 1.3, 1.5 };

    private void ApplyUiScale(double scale)
    {
        RootPanel.LayoutTransform = Math.Abs(scale - 1) < 0.01 ? Transform.Identity : new ScaleTransform(scale, scale);
        Settings.Set("escala", scale.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private void LargerUi_Click(object sender, RoutedEventArgs e)
    {
        double current = Settings.GetDouble("escala", 1);
        double next = UiScales.FirstOrDefault(s => s > current + 0.01, UiScales[^1]);
        ApplyUiScale(next);
        SetStatus($"Tamaño de la interfaz: {next * 100:0} %.");
    }

    private void SmallerUi_Click(object sender, RoutedEventArgs e)
    {
        double current = Settings.GetDouble("escala", 1);
        double next = UiScales.LastOrDefault(s => s < current - 0.01, UiScales[0]);
        ApplyUiScale(next);
        SetStatus($"Tamaño de la interfaz: {next * 100:0} %.");
    }
}
