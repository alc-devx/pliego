using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Pliego.Pdf;

namespace Pliego;

/// <summary>
/// Herramienta "Seleccionar" (la de por defecto): clic en una imagen o un texto para seleccionarlo,
/// arrastrar para moverlo, tiradores para cambiar el tamaño, Supr para borrar,
/// doble clic en un texto para editarlo, botón derecho para más opciones.
/// </summary>
public partial class MainWindow
{
    private sealed record SelectedItem(int? ImageIndex, TextBlockInfo? Block, Rect Bounds);

    private sealed class Selection
    {
        public Selection(PageItem page, FrameworkElement element, List<SelectedItem> items)
        {
            Page = page;
            Element = element;
            Items = items;
        }

        public PageItem Page { get; }
        public FrameworkElement Element { get; }
        public List<SelectedItem> Items { get; }

        public int[] Indices => Items
            .SelectMany(i => i.ImageIndex is { } x ? new[] { x } : i.Block?.ObjectIndices ?? Array.Empty<int>())
            .Distinct().ToArray();

        public Rect Bounds
        {
            get
            {
                var r = Items[0].Bounds;
                foreach (var item in Items.Skip(1)) r.Union(item.Bounds);
                return r;
            }
        }

        public bool Single => Items.Count == 1;
        public int? ImageIndex => Single ? Items[0].ImageIndex : null;
        public TextBlockInfo? Block => Single ? Items[0].Block : null;
        public bool AllImages => Items.All(i => i.ImageIndex is not null);
        public bool CanResize => !Single || Items[0].ImageIndex is not null;

        /// <summary>Estirar (sin mantener la proporción) solo tiene sentido con imágenes: el texto se deformaría.</summary>
        public bool CanStretch => AllImages;
    }

    private enum ObjectDragKind { Move, Resize, Rubber }

    private enum Handle { None, TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left }

    private sealed record ObjectDrag(ObjectDragKind Kind, Point Start, Rect StartBounds, PageItem Page, FrameworkElement Element,
        Handle Handle = Handle.None);

    private Selection? _selection;
    private FrameworkElement? _lastPageElement;
    private ObjectDrag? _objectDrag;
    private readonly List<HighlightRect> _selectionMarks = new();
    private PageItem? _selectionMarksPage;
    private const double HandleSize = 0.016;
    private const double MinSize = 0.01;

    // ------------------------------------------------------------------ selección

    private SelectedItem? HitTest(PageItem page, double fx, double fy)
    {
        if (_doc is null) return null;
        try
        {
            var image = _doc.GetImageObjects(page.Index)
                .Where(i => i.Bounds.Contains(fx, fy))
                .OrderBy(i => i.Bounds.Width * i.Bounds.Height)
                .FirstOrDefault();
            if (image is not null) return new SelectedItem(image.Index, null, image.Bounds);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error al buscar imágenes en la página");
        }
        var block = BlockAt(page, fx, fy);
        return block is null ? null : new SelectedItem(null, block, block.Bounds);
    }

    /// <summary>Todo lo que toca un rectángulo (selección por arrastre).</summary>
    private List<SelectedItem> ItemsIn(PageItem page, Rect area)
    {
        var items = new List<SelectedItem>();
        if (_doc is null) return items;
        try
        {
            items.AddRange(_doc.GetImageObjects(page.Index).Where(i => i.Bounds.IntersectsWith(area))
                .Select(i => new SelectedItem(i.Index, null, i.Bounds)));
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error al buscar imágenes en la página");
        }
        items.AddRange(GetBlocks(page.Index).Where(b => b.Bounds.IntersectsWith(area))
            .Select(b => new SelectedItem(null, b, b.Bounds)));
        return items;
    }

    private void SetSelection(PageItem page, FrameworkElement element, List<SelectedItem> items)
    {
        ClearSelection();
        if (items.Count == 0) return;
        _selection = new Selection(page, element, items);
        DrawSelection(_selection.Bounds);
        if (items.Count > 1)
            SetStatus($"{items.Count} elementos seleccionados: arrástralos para moverlos juntos, esquinas para el tamaño, flechas para ajustar, clic derecho para alinear.");
        else if (items[0].ImageIndex is not null)
            SetStatus("Imagen: arrastra para mover · esquinas = tamaño proporcional (Mayús = libre) · lados = estirar · +/− = tamaño · clic derecho = girar, recortar, reemplazar…");
        else
            SetStatus("Texto seleccionado: arrástralo para moverlo, doble clic para editarlo, Supr para borrarlo. Ctrl+clic para añadir más.");
    }

    private void Select(PageItem page, FrameworkElement element, SelectedItem item) =>
        SetSelection(page, element, new List<SelectedItem> { item });

    private void ClearMarks()
    {
        if (_selectionMarksPage is not null)
            foreach (var mark in _selectionMarks) _selectionMarksPage.Highlights.Remove(mark);
        _selectionMarks.Clear();
        _selectionMarksPage = null;
    }

    private void AddMark(PageItem page, HighlightRect mark)
    {
        _selectionMarksPage = page;
        _selectionMarks.Add(mark);
        page.Highlights.Add(mark);
    }

    /// <summary>Posición (normalizada) de cada tirador sobre un rectángulo.</summary>
    private static IEnumerable<(Handle Handle, Point Point)> HandlePoints(Rect b, bool edges)
    {
        yield return (Handle.TopLeft, b.TopLeft);
        yield return (Handle.TopRight, b.TopRight);
        yield return (Handle.BottomRight, b.BottomRight);
        yield return (Handle.BottomLeft, b.BottomLeft);
        if (!edges) yield break;
        double cx = b.X + b.Width / 2, cy = b.Y + b.Height / 2;
        yield return (Handle.Top, new Point(cx, b.Top));
        yield return (Handle.Right, new Point(b.Right, cy));
        yield return (Handle.Bottom, new Point(cx, b.Bottom));
        yield return (Handle.Left, new Point(b.Left, cy));
    }

    private void DrawSelection(Rect bounds)
    {
        ClearMarks();
        if (_selection is null) return;
        var page = _selection.Page;
        if (!_selection.Single)
            foreach (var item in _selection.Items)
                AddMark(page, new HighlightRect
                {
                    Kind = HighlightKind.Hover,
                    X = item.Bounds.X * 1000, Y = item.Bounds.Y * 1000, W = item.Bounds.Width * 1000, H = item.Bounds.Height * 1000
                });
        AddMark(page, new HighlightRect
        {
            Kind = HighlightKind.Frame,
            X = bounds.X * 1000 - 2, Y = bounds.Y * 1000 - 2,
            W = bounds.Width * 1000 + 4, H = bounds.Height * 1000 + 4
        });
        if (!_selection.CanResize) return;
        double hw = HandleSize, hh = HandleSize * page.WidthPt / page.HeightPt;
        foreach (var (_, p) in HandlePoints(bounds, _selection.CanStretch))
            AddMark(page, new HighlightRect
            {
                Kind = HighlightKind.Hover,
                X = (p.X - hw / 2) * 1000, Y = (p.Y - hh / 2) * 1000, W = hw * 1000, H = hh * 1000
            });
    }

    private void ClearSelection()
    {
        ClearMarks();
        _selection = null;
        _objectDrag = null;
    }

    private static Handle HandleAt(Selection selection, double fx, double fy)
    {
        if (!selection.CanResize) return Handle.None;
        double hx = HandleSize * 0.9;
        double hy = HandleSize * 0.9 * selection.Page.WidthPt / selection.Page.HeightPt;
        foreach (var (handle, p) in HandlePoints(selection.Bounds, selection.CanStretch))
            if (Math.Abs(fx - p.X) <= hx && Math.Abs(fy - p.Y) <= hy)
                return handle;
        return Handle.None;
    }

    private static Cursor CursorFor(Handle handle) => handle switch
    {
        Handle.TopLeft or Handle.BottomRight => Cursors.SizeNWSE,
        Handle.TopRight or Handle.BottomLeft => Cursors.SizeNESW,
        Handle.Top or Handle.Bottom => Cursors.SizeNS,
        _ => Cursors.SizeWE
    };

    // ------------------------------------------------------------------ ratón (llamado desde los manejadores de página)

    private void SelectMouseDown(PageItem page, FrameworkElement element, double fx, double fy, MouseButtonEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

        // Doble clic sobre texto: editar
        if (e.ClickCount == 2 && !ctrl)
        {
            var block = BlockAt(page, fx, fy);
            if (block is not null)
            {
                ClearSelection();
                OpenEditorForBlock(page, element, block);
                return;
            }
        }

        // Ctrl+clic: añadir o quitar de la selección
        if (ctrl)
        {
            var hit = HitTest(page, fx, fy);
            if (hit is null) return;
            var items = _selection is { } sel && ReferenceEquals(sel.Page, page) ? new List<SelectedItem>(sel.Items) : new List<SelectedItem>();
            int existing = items.FindIndex(i => SameItem(i, hit));
            if (existing >= 0) items.RemoveAt(existing);
            else items.Add(hit);
            if (items.Count == 0) ClearSelection();
            else SetSelection(page, element, items);
            return;
        }

        if (_selection is { } current && ReferenceEquals(current.Page, page))
        {
            var handle = HandleAt(current, fx, fy);
            if (handle != Handle.None)
            {
                StartObjectDrag(ObjectDragKind.Resize, page, element, fx, fy, current.Bounds, handle);
                return;
            }
            if (current.Bounds.Contains(fx, fy))
            {
                StartObjectDrag(ObjectDragKind.Move, page, element, fx, fy, current.Bounds);
                return;
            }
        }

        var target = HitTest(page, fx, fy);
        if (target is null)
        {
            // Zona vacía: arrastrar dibuja un rectángulo de selección
            ClearSelection();
            StartObjectDrag(ObjectDragKind.Rubber, page, element, fx, fy, new Rect(fx, fy, 0, 0));
            SetStatus("Arrastra para seleccionar varios párrafos o imágenes.");
            return;
        }
        Select(page, element, target);
        StartObjectDrag(ObjectDragKind.Move, page, element, fx, fy, target.Bounds);
    }

    private static bool SameItem(SelectedItem a, SelectedItem b) =>
        a.ImageIndex is { } ia ? b.ImageIndex == ia
            : b.Block is not null && a.Block is not null && a.Block.ObjectIndices.SequenceEqual(b.Block.ObjectIndices);

    private void StartObjectDrag(ObjectDragKind kind, PageItem page, FrameworkElement element, double fx, double fy, Rect bounds,
        Handle handle = Handle.None)
    {
        _objectDrag = new ObjectDrag(kind, new Point(fx, fy), bounds, page, element, handle);
        element.CaptureMouse();
    }

    private bool SelectMouseMove(PageItem page, FrameworkElement element, double fx, double fy)
    {
        if (_objectDrag is { } drag && ReferenceEquals(drag.Page, page))
        {
            if (drag.Kind == ObjectDragKind.Rubber)
            {
                ClearMarks();
                var r = new Rect(drag.Start, new Point(fx, fy));
                AddMark(page, new HighlightRect { Kind = HighlightKind.Frame, X = r.X * 1000, Y = r.Y * 1000, W = r.Width * 1000, H = r.Height * 1000 });
            }
            else if (_selection is not null)
            {
                var preview = PreviewBounds(drag, fx, fy);
                DrawSelection(preview);
                if (drag.Kind == ObjectDragKind.Resize) SetStatus(SizeText(page, preview, drag.StartBounds));
            }
            return true;
        }

        // Cursor según lo que hay debajo
        if (_selection is { } s && ReferenceEquals(s.Page, page) && HandleAt(s, fx, fy) is var h && h != Handle.None)
            element.Cursor = CursorFor(h);
        else if (_selection is { } s2 && ReferenceEquals(s2.Page, page) && s2.Bounds.Contains(fx, fy))
            element.Cursor = Cursors.SizeAll;
        else
            element.Cursor = null;
        return false;
    }

    /// <summary>"Ancho 8,2 cm · Alto 5,1 cm · 120 %" para la barra de estado.</summary>
    private static string SizeText(PageItem page, Rect now, Rect before)
    {
        double w = now.Width * page.WidthPt / 72 * 2.54, h = now.Height * page.HeightPt / 72 * 2.54;
        double pw = now.Width / Math.Max(1e-9, before.Width) * 100, ph = now.Height / Math.Max(1e-9, before.Height) * 100;
        string pct = Math.Abs(pw - ph) < 0.5 ? $"{pw:0} %" : $"{pw:0} % × {ph:0} %";
        return $"Ancho {w:0.0} cm · Alto {h:0.0} cm · {pct}   (Mayús en una esquina = sin mantener la proporción)";
    }

    private Rect PreviewBounds(ObjectDrag drag, double fx, double fy)
    {
        var b = drag.StartBounds;
        if (drag.Kind == ObjectDragKind.Move)
            return new Rect(b.X + fx - drag.Start.X, b.Y + fy - drag.Start.Y, b.Width, b.Height);
        bool free = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 && _selection is { CanStretch: true };
        return ResizeRect(b, drag.Handle, fx, fy, keepAspect: !free);
    }

    /// <summary>Nuevo rectángulo al arrastrar un tirador: el lado o la esquina opuestos quedan fijos.</summary>
    private static Rect ResizeRect(Rect b, Handle handle, double fx, double fy, bool keepAspect)
    {
        double left = b.Left, top = b.Top, right = b.Right, bottom = b.Bottom;
        bool moveLeft = handle is Handle.Left or Handle.TopLeft or Handle.BottomLeft;
        bool moveRight = handle is Handle.Right or Handle.TopRight or Handle.BottomRight;
        bool moveTop = handle is Handle.Top or Handle.TopLeft or Handle.TopRight;
        bool moveBottom = handle is Handle.Bottom or Handle.BottomLeft or Handle.BottomRight;

        if (moveLeft) left = Math.Min(fx, right - MinSize);
        if (moveRight) right = Math.Max(fx, left + MinSize);
        if (moveTop) top = Math.Min(fy, bottom - MinSize);
        if (moveBottom) bottom = Math.Max(fy, top + MinSize);

        bool corner = (moveLeft || moveRight) && (moveTop || moveBottom);
        if (keepAspect && corner)
        {
            double factor = Math.Max((right - left) / b.Width, (bottom - top) / b.Height);
            factor = Math.Clamp(factor, MinSize / Math.Min(b.Width, b.Height), 50);
            double w = b.Width * factor, h = b.Height * factor;
            if (moveLeft) left = right - w; else right = left + w;
            if (moveTop) top = bottom - h; else bottom = top + h;
        }
        return new Rect(left, top, right - left, bottom - top);
    }

    private bool SelectMouseUp(PageItem page, FrameworkElement element, double fx, double fy)
    {
        if (_objectDrag is not { } drag || !ReferenceEquals(drag.Page, page)) return false;
        element.ReleaseMouseCapture();
        _objectDrag = null;
        if (_doc is null) return true;

        if (drag.Kind == ObjectDragKind.Rubber)
        {
            ClearMarks();
            var area = new Rect(drag.Start, new Point(fx, fy));
            if (area.Width < 0.005 && area.Height < 0.005)
            {
                SetStatus("Listo");
                return true;
            }
            var items = ItemsIn(page, area);
            if (items.Count == 0) SetStatus("No hay texto ni imágenes en esa zona.");
            else SetSelection(page, element, items);
            return true;
        }

        if (_selection is not { } selection) return true;
        bool moved = Math.Abs(fx - drag.Start.X) > 0.003 || Math.Abs(fy - drag.Start.Y) > 0.003;
        if (!moved)
        {
            DrawSelection(selection.Bounds);
            return true;
        }

        var target = PreviewBounds(drag, fx, fy);
        ApplyMap(selection, drag.StartBounds, target, drag.Kind == ObjectDragKind.Move ? "Movido." : "Tamaño cambiado.");
        return true;
    }

    // ------------------------------------------------------------------ transformaciones

    /// <summary>
    /// Lleva la selección del rectángulo <paramref name="from"/> al <paramref name="to"/> (mover, escalar, estirar, voltear),
    /// con deshacer, y vuelve a seleccionar los elementos en su nueva posición.
    /// </summary>
    private void ApplyMap(Selection selection, Rect from, Rect to, string message, bool flipH = false, bool flipV = false)
    {
        if (_doc is null) return;
        PushUndo();
        Guard("No se pudo cambiar.", () =>
        {
            _doc.MapObjects(selection.Page.Index, selection.Indices, from, to, flipH, flipV);
            Point Map(Point c) => new(
                to.X + (flipH ? from.Right - c.X : c.X - from.X) / from.Width * to.Width,
                to.Y + (flipV ? from.Bottom - c.Y : c.Y - from.Y) / from.Height * to.Height);
            Reselect(selection, Map);
            SetStatus(message + " Ctrl+Z para deshacer.");
        });
    }

    /// <summary>Vuelve a seleccionar cada elemento buscando lo que hay en su centro transformado.</summary>
    private void Reselect(Selection selection, Func<Point, Point> mapCenter)
    {
        var page = selection.Page;
        RefreshPage(page.Index);
        var items = new List<SelectedItem>();
        foreach (var item in selection.Items)
        {
            var b = item.Bounds;
            var c = mapCenter(new Point(b.X + b.Width / 2, b.Y + b.Height / 2));
            var hit = HitTest(page, c.X, c.Y);
            if (hit is not null && !items.Any(i => SameItem(i, hit))) items.Add(hit);
        }
        SetSelection(page, selection.Element, items);
    }

    /// <summary>Flechas del teclado: mover la selección 1 punto (10 con Mayús).</summary>
    private void NudgeSelection(Key key, bool big)
    {
        if (_selection is not { } selection) return;
        double step = big ? 10 : 1;
        double dx = key switch { Key.Left => -step, Key.Right => step, _ => 0 } / selection.Page.WidthPt;
        double dy = key switch { Key.Up => -step, Key.Down => step, _ => 0 } / selection.Page.HeightPt;
        var b = selection.Bounds;
        ApplyMap(selection, b, new Rect(b.X + dx, b.Y + dy, b.Width, b.Height), "Movido.");
    }

    /// <summary>Teclas + y −: agrandar o reducir la selección desde su centro (5 %, o 25 % con Mayús).</summary>
    private void ScaleSelectionStep(bool bigger, bool big)
    {
        if (_selection is not { CanResize: true } selection) return;
        double factor = big ? 1.25 : 1.05;
        if (!bigger) factor = 1 / factor;
        var b = selection.Bounds;
        double w = b.Width * factor, h = b.Height * factor;
        if (w < MinSize || h < MinSize) return;
        var to = new Rect(b.X + (b.Width - w) / 2, b.Y + (b.Height - h) / 2, w, h);
        ApplyMap(selection, b, to, SizeText(selection.Page, to, b).Split("   ")[0] + ".");
    }

    private void RotateSelection(bool clockwise)
    {
        if (_doc is null || _selection is not { } selection) return;
        var page = selection.Page;
        var b = selection.Bounds;
        var center = new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
        PushUndo();
        Guard("No se pudo girar.", () =>
        {
            _doc.RotateObjects(page.Index, selection.Indices, center, clockwise);
            // Girar el centro de cada elemento (en puntos, porque la página no es cuadrada)
            Point Map(Point p)
            {
                double dx = (p.X - center.X) * page.WidthPt, dy = (p.Y - center.Y) * page.HeightPt;
                (dx, dy) = clockwise ? (-dy, dx) : (dy, -dx);
                return new Point(center.X + dx / page.WidthPt, center.Y + dy / page.HeightPt);
            }
            Reselect(selection, Map);
            SetStatus("Girado. Ctrl+Z para deshacer.");
        });
    }

    private void Flip(bool horizontal)
    {
        if (_selection is not { } selection) return;
        var b = selection.Bounds;
        ApplyMap(selection, b, b, "Volteado.", flipH: horizontal, flipV: !horizontal);
    }

    private void FitToPageWidth()
    {
        if (_selection is not { } selection) return;
        var page = selection.Page;
        var b = selection.Bounds;
        double margin = Math.Min(0.1, 36 / page.WidthPt);
        double w = 1 - 2 * margin, h = b.Height * w / b.Width;
        if (b.Y + h > 1 - margin * page.WidthPt / page.HeightPt)
        {
            // Si no cabe a lo alto, se ajusta a la altura disponible
            double maxH = Math.Max(MinSize, 1 - margin * page.WidthPt / page.HeightPt - Math.Max(0, Math.Min(b.Y, 0.9)));
            if (h > maxH)
            {
                h = maxH;
                w = b.Width * h / b.Height;
            }
        }
        ApplyMap(selection, b, new Rect((1 - w) / 2, b.Y, w, h), "Ajustado al ancho de la página.");
    }

    private void CenterOnPage(bool vertical)
    {
        if (_selection is not { } selection) return;
        var b = selection.Bounds;
        var to = new Rect((1 - b.Width) / 2, vertical ? (1 - b.Height) / 2 : b.Y, b.Width, b.Height);
        ApplyMap(selection, b, to, "Centrado.");
    }

    private enum AlignKind { Left, Center, Right, Top, Middle, Bottom }

    /// <summary>Alinea varios elementos entre sí (por el borde o el centro del conjunto).</summary>
    private void AlignSelection(AlignKind kind)
    {
        if (_doc is null || _selection is not { Single: false } selection) return;
        var all = selection.Bounds;
        var page = selection.Page;
        PushUndo();
        Guard("No se pudo alinear.", () =>
        {
            var moved = new Dictionary<SelectedItem, Vector>();
            foreach (var item in selection.Items)
            {
                var b = item.Bounds;
                double dx = kind switch
                {
                    AlignKind.Left => all.Left - b.Left,
                    AlignKind.Center => all.X + all.Width / 2 - (b.X + b.Width / 2),
                    AlignKind.Right => all.Right - b.Right,
                    _ => 0
                };
                double dy = kind switch
                {
                    AlignKind.Top => all.Top - b.Top,
                    AlignKind.Middle => all.Y + all.Height / 2 - (b.Y + b.Height / 2),
                    AlignKind.Bottom => all.Bottom - b.Bottom,
                    _ => 0
                };
                moved[item] = new Vector(dx, dy);
                if (Math.Abs(dx) < 1e-6 && Math.Abs(dy) < 1e-6) continue;
                int[] indices = item.ImageIndex is { } x ? new[] { x } : item.Block?.ObjectIndices.ToArray() ?? Array.Empty<int>();
                _doc.MapObjects(page.Index, indices, b, new Rect(b.X + dx, b.Y + dy, b.Width, b.Height));
            }
            RefreshPage(page.Index);
            var items = new List<SelectedItem>();
            foreach (var item in selection.Items)
            {
                var b = item.Bounds;
                var v = moved[item];
                var hit = HitTest(page, b.X + b.Width / 2 + v.X, b.Y + b.Height / 2 + v.Y);
                if (hit is not null && !items.Any(i => SameItem(i, hit))) items.Add(hit);
            }
            SetSelection(page, selection.Element, items);
            SetStatus("Alineado. Ctrl+Z para deshacer.");
        });
    }

    private void Reorder(bool toFront)
    {
        if (_doc is null || _selection is not { } selection) return;
        int pageIndex = selection.Page.Index;
        var indices = selection.Indices;
        ClearSelection();
        PushUndo();
        Guard("No se pudo cambiar el orden.", () =>
        {
            // Si la página tiene varios flujos de contenido, se unen antes (si no, el orden no cambiaría)
            var merged = ContentMerger.MergePageContents(_doc.SaveToBytes(), pageIndex);
            if (merged is not null) RestoreSnapshot(merged);
            _doc!.ReorderObjects(pageIndex, indices, toFront);
            RefreshPage(pageIndex);
            SetStatus((toFront ? "Traído al frente." : "Enviado al fondo.") + " Ctrl+Z para deshacer.");
        });
    }

    private void ShowSizeDialog()
    {
        if (_selection is not { } selection) return;
        var page = selection.Page;
        var b = selection.Bounds;
        var result = ImageSizeDialog.Ask(this, page.WidthPt, page.HeightPt, b, selection.CanStretch);
        if (result is not { } to) return;
        ApplyMap(selection, b, to, "Tamaño y posición aplicados.");
    }

    // ------------------------------------------------------------------ acciones de imagen

    /// <summary>La imagen tal como se ve en pantalla (aplicando el giro de la página).</summary>
    private BitmapSource? VisibleImage(int pageIndex, int imageIndex)
    {
        if (_doc is null) return null;
        var bitmap = _doc.GetImageBitmap(pageIndex, imageIndex);
        if (bitmap is null) return null;
        int rotation = _doc.GetPageRotation(pageIndex);
        if (rotation == 0) return bitmap;
        var rotated = new TransformedBitmap(bitmap, new RotateTransform(rotation));
        rotated.Freeze();
        return rotated;
    }

    private static PreparedImage ToPrepared(BitmapSource bitmap)
    {
        string temp = Path.Combine(Path.GetTempPath(), $"pliego_{Guid.NewGuid():N}.png");
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(temp)) encoder.Save(stream);
            return ImageImport.LoadForPlacement(temp, 4000);
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { }
        }
    }

    /// <summary>Sustituye una imagen por otra en un rectángulo (recortar, reemplazar).</summary>
    private void SwapImage(PageItem page, FrameworkElement element, int imageIndex, PreparedImage image, Rect rect, string message)
    {
        if (_doc is null) return;
        ClearSelection();
        PushUndo();
        Guard("No se pudo cambiar la imagen.", () =>
        {
            _doc.DeleteObjects(page.Index, new[] { imageIndex });
            _doc.PlaceImage(page.Index, image, rect.X, rect.Y, rect.Width, rect.Height);
            RefreshPage(page.Index);
            var hit = HitTest(page, rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            if (hit is not null) Select(page, element, hit);
            SetStatus(message + " Ctrl+Z para deshacer.");
        });
    }

    private void CropImage(PageItem page, FrameworkElement element, int imageIndex, Rect bounds)
    {
        var bitmap = VisibleImage(page.Index, imageIndex);
        if (bitmap is null)
        {
            ShowError("No se pudo leer la imagen.");
            return;
        }
        var crop = CropDialog.Ask(this, bitmap);
        if (crop is not { } c) return;
        var cropped = new CroppedBitmap(bitmap, c);
        cropped.Freeze();
        var rect = new Rect(
            bounds.X + bounds.Width * c.X / bitmap.PixelWidth,
            bounds.Y + bounds.Height * c.Y / bitmap.PixelHeight,
            bounds.Width * c.Width / bitmap.PixelWidth,
            bounds.Height * c.Height / bitmap.PixelHeight);
        SwapImage(page, element, imageIndex, ToPrepared(cropped), rect, "Imagen recortada.");
    }

    private void ReplaceImage(PageItem page, FrameworkElement element, int imageIndex, Rect bounds)
    {
        var dialog = new OpenFileDialog { Filter = ImageImport.DialogFilter, Title = "Imagen nueva" };
        if (dialog.ShowDialog(this) != true) return;
        PreparedImage image;
        try
        {
            image = ImageImport.LoadForPlacement(dialog.FileName);
        }
        catch (Exception ex)
        {
            ShowError("No se pudo leer la imagen.", ex);
            return;
        }
        // Encajar la nueva en el hueco de la anterior, manteniendo su proporción y centrada
        double aspect = (double)image.PixelHeight / Math.Max(1, image.PixelWidth) * (page.WidthPt / page.HeightPt);
        double w = bounds.Width, h = w * aspect;
        if (h > bounds.Height)
        {
            h = bounds.Height;
            w = h / aspect;
        }
        var rect = new Rect(bounds.X + (bounds.Width - w) / 2, bounds.Y + (bounds.Height - h) / 2, w, h);
        SwapImage(page, element, imageIndex, image, rect, "Imagen reemplazada.");
    }

    private void DuplicateSelection()
    {
        if (_doc is not null && _selection is { Block: { } textBlock } textSelection)
        {
            DuplicateTextBlock(textSelection.Page, textSelection.Element, textBlock);
            return;
        }
        if (_doc is not null && _selection is { Single: false } many)
        {
            DuplicateItems(many);
            return;
        }
        if (_doc is null || _selection is not { ImageIndex: { } imageIndex } selection) return;
        var page = selection.Page;
        var bitmap = VisibleImage(page.Index, imageIndex);
        if (bitmap is null) return;
        var b = selection.Bounds;
        double dx = 12 / page.WidthPt, dy = 12 / page.HeightPt;
        var rect = new Rect(Math.Min(b.X + dx, 1 - b.Width), Math.Min(b.Y + dy, 1 - b.Height), b.Width, b.Height);
        var element = selection.Element;
        ClearSelection();
        PushUndo();
        Guard("No se pudo duplicar.", () =>
        {
            _doc.PlaceImage(page.Index, ToPrepared(bitmap), rect.X, rect.Y, rect.Width, rect.Height);
            RefreshPage(page.Index);
            var hit = HitTest(page, rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            if (hit is not null) Select(page, element, hit);
            SetStatus("Imagen duplicada: arrástrala a su sitio. Ctrl+Z para deshacer.");
        });
    }

    // ------------------------------------------------------------------ acciones

    private void DeleteSelection()
    {
        if (_selection is not { } selection || _doc is null) return;
        ClearSelection();
        PushUndo();
        Guard("No se pudo borrar.", () =>
        {
            _doc.DeleteObjects(selection.Page.Index, selection.Indices);
            RefreshPage(selection.Page.Index);
            SetStatus("Borrado. Ctrl+Z para deshacer.");
        });
    }

    /// <summary>Ctrl+C con algo seleccionado: copia la imagen o el texto.</summary>
    private bool CopySelection()
    {
        if (_doc?.Permissions is { Copy: false })
        {
            SetStatus("El autor de este PDF no permite copiar su texto.");
            return true;
        }
        if (_selection is not { } selection) return false;
        if (selection.ImageIndex is { } imageIndex)
        {
            CopyImage(selection.Page.Index, imageIndex);
            return true;
        }
        var text = string.Join(Environment.NewLine + Environment.NewLine,
            selection.Items.Where(i => i.Block is not null).OrderBy(i => i.Bounds.Y).Select(i => i.Block!.Text));
        if (text.Length == 0) return false;
        Clipboard.SetText(text);
        SetStatus("Texto copiado al portapapeles.");
        return true;
    }

    /// <summary>Ctrl+A: seleccionar todo el texto y las imágenes de la página actual.</summary>
    private void SelectAllOnPage(PageItem page, FrameworkElement element)
    {
        var items = ItemsIn(page, new Rect(0, 0, 1, 1));
        if (items.Count == 0) SetStatus("No hay texto ni imágenes que se puedan seleccionar en esta página.");
        else SetSelection(page, element, items);
    }

    private void Page_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_doc is null || sender is not FrameworkElement { DataContext: PageItem page } element) return;
        _lastPageElement = element;
        var (fx, fy) = Normalized(element, e);
        if (_selection is null || !ReferenceEquals(_selection.Page, page) || !_selection.Bounds.Contains(fx, fy))
        {
            var hit = HitTest(page, fx, fy);
            if (hit is not null) Select(page, element, hit);
            else ClearSelection();
        }

        var menu = new ContextMenu();
        MenuItem Add(ItemsControl parent, string header, Action action, bool enabled = true, string? gesture = null)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = gesture ?? "" };
            item.Click += (_, _) => action();
            parent.Items.Add(item);
            return item;
        }
        MenuItem Sub(string header)
        {
            var item = new MenuItem { Header = header };
            menu.Items.Add(item);
            return item;
        }

        double cx = fx, cy = fy;
        AddAnnotationMenuItems(menu, page, cx, cy);
        if (_selection is { } selection)
        {
            var b = selection.Bounds;
            if (selection.Block is { } block)
            {
                Add(menu, "Editar texto", () => { ClearSelection(); OpenEditorForBlock(page, element, block); }, gesture: "Doble clic");
                Add(menu, "Copiar texto", () => CopySelection(), gesture: "Ctrl+C");
                Add(menu, "Duplicar texto", () => DuplicateTextBlock(page, element, block), gesture: "Ctrl+D");
            }
            if (selection.ImageIndex is { } imageIndex)
            {
                Add(menu, "Tamaño y posición…", ShowSizeDialog);
                var rotate = Sub("Girar y voltear");
                Add(rotate, "Girar 90° a la derecha", () => RotateSelection(true));
                Add(rotate, "Girar 90° a la izquierda", () => RotateSelection(false));
                Add(rotate, "Voltear horizontal", () => Flip(true));
                Add(rotate, "Voltear vertical", () => Flip(false));
                Add(menu, "Recortar…", () => CropImage(page, element, imageIndex, b));
                Add(menu, "Reemplazar imagen…", () => ReplaceImage(page, element, imageIndex, b));
                Add(menu, "Duplicar", DuplicateSelection, gesture: "Ctrl+D");
                var place = Sub("Ajustar");
                Add(place, "Al ancho de la página", FitToPageWidth);
                Add(place, "Centrar en horizontal", () => CenterOnPage(false));
                Add(place, "Centrar en la página", () => CenterOnPage(true));
                menu.Items.Add(new Separator());
                Add(menu, "Guardar imagen como…", () => SaveImage(page.Index, imageIndex));
                Add(menu, "Copiar imagen", () => CopyImage(page.Index, imageIndex), gesture: "Ctrl+C");
            }
            if (!selection.Single)
            {
                if (selection.CanResize) Add(menu, "Tamaño y posición…", ShowSizeDialog);
                var align = Sub("Alinear");
                Add(align, "A la izquierda", () => AlignSelection(AlignKind.Left));
                Add(align, "Al centro", () => AlignSelection(AlignKind.Center));
                Add(align, "A la derecha", () => AlignSelection(AlignKind.Right));
                align.Items.Add(new Separator());
                Add(align, "Arriba", () => AlignSelection(AlignKind.Top));
                Add(align, "En medio", () => AlignSelection(AlignKind.Middle));
                Add(align, "Abajo", () => AlignSelection(AlignKind.Bottom));
                if (selection.AllImages)
                {
                    var rotate = Sub("Girar y voltear");
                    Add(rotate, "Girar 90° a la derecha", () => RotateSelection(true));
                    Add(rotate, "Girar 90° a la izquierda", () => RotateSelection(false));
                    Add(rotate, "Voltear horizontal", () => Flip(true));
                    Add(rotate, "Voltear vertical", () => Flip(false));
                }
            }
            if (!selection.Single) Add(menu, "Duplicar todo lo seleccionado", DuplicateSelection, gesture: "Ctrl+D");
            var order = Sub("Orden");
            Add(order, "Traer al frente", () => Reorder(true));
            Add(order, "Enviar al fondo", () => Reorder(false));
            Add(menu, "Eliminar", DeleteSelection, gesture: "Supr");
            menu.Items.Add(new Separator());
        }

        Add(menu, "Añadir texto aquí", () => { ClearSelection(); OpenEditorForNewText(page, element, cx, cy); });
        Add(menu, "Insertar imagen aquí…", () => InsertImageAt(page, element, cx, cy));
        Add(menu, "Pegar imagen aquí", () => PasteImage(page, cx, cy), Clipboard.ContainsImage(), "Ctrl+V");
        menu.Items.Add(new Separator());
        Add(menu, "Poner mi firma manuscrita aquí", () =>
        {
            var signature = AskHandwriting();
            if (signature is not null) PlaceImageAt(page, signature, cx, cy, 160);
        });
        Add(menu, "Firmar con certificado aquí…", () =>
        {
            if (ConfirmSignModified()) StartSigning(page, cx, cy);
        });
        menu.Items.Add(new Separator());
        Add(menu, "Seleccionar todo en esta página", () => SelectAllOnPage(page, element), gesture: "Ctrl+A");
        ApplyPermissions(menu, ViewerMenuAction);
        menu.PlacementTarget = element;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void InsertImageAt(PageItem page, FrameworkElement element, double fx, double fy)
    {
        var dialog = new OpenFileDialog { Filter = ImageImport.DialogFilter, Title = "Imagen para insertar" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var image = ImageImport.LoadForPlacement(dialog.FileName);
            PlaceImageAt(page, image, fx, fy, Math.Min(220, page.WidthPt * 0.35));
            var hit = HitTest(page, fx, fy);
            if (hit is not null) Select(page, element, hit);
        }
        catch (Exception ex)
        {
            ShowError("No se pudo leer la imagen.", ex);
        }
    }

    private void SaveImage(int pageIndex, int imageIndex)
    {
        var bitmap = _doc?.GetImageBitmap(pageIndex, imageIndex);
        if (bitmap is null)
        {
            ShowError("No se pudo extraer la imagen.");
            return;
        }
        var dialog = new SaveFileDialog
        {
            Filter = "PNG (*.png)|*.png|JPEG (*.jpg)|*.jpg",
            FileName = $"imagen_pagina{pageIndex + 1}.png",
            Title = "Guardar imagen"
        };
        if (dialog.ShowDialog(this) != true) return;
        Guard("No se pudo guardar la imagen.", () =>
        {
            BitmapEncoder encoder = dialog.FilterIndex == 2 || dialog.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                ? new JpegBitmapEncoder { QualityLevel = 92 }
                : new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(dialog.FileName);
            encoder.Save(stream);
            SetStatus("Imagen guardada en " + dialog.FileName);
        });
    }

    private void CopyImage(int pageIndex, int imageIndex)
    {
        var bitmap = _doc?.GetImageBitmap(pageIndex, imageIndex);
        if (bitmap is null) return;
        Clipboard.SetImage(bitmap);
        SetStatus("Imagen copiada al portapapeles.");
    }

    /// <summary>Pega la imagen del portapapeles (por ejemplo, una captura) en la página.</summary>
    private void PasteImage(PageItem page, double fx, double fy)
    {
        if (_doc is null || !Clipboard.ContainsImage()) return;
        try
        {
            var source = Clipboard.GetImage();
            if (source is null) return;
            var image = ToPrepared(source);
            PlaceImageAt(page, image, fx, fy, Math.Min(page.WidthPt * 0.5, image.PixelWidth * 0.75));
        }
        catch (Exception ex)
        {
            ShowError("No se pudo pegar la imagen.", ex);
        }
    }
}
