using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Pliego.Pdf;

namespace Pliego;

/// <summary>Reordenar miniaturas arrastrando, menú de miniaturas, imprimir, exportar a imágenes y recientes.</summary>
public partial class MainWindow
{
    private const string PageDragFormat = "PliegoPages";
    private Point? _thumbDragStart;

    // ------------------------------------------------------------------ arrastrar miniaturas

    private void ThumbList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        _thumbDragStart = e.GetPosition(ThumbList);

    private void ThumbList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_thumbDragStart is not { } start || e.LeftButton != MouseButtonState.Pressed || _doc is null) return;
        var position = e.GetPosition(ThumbList);
        if (Math.Abs(position.X - start.X) < SystemParameters.MinimumHorizontalDragDistance * 2 &&
            Math.Abs(position.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance * 2)
            return;
        if (ItemUnder(e.OriginalSource as DependencyObject) is null) return;

        _thumbDragStart = null;
        var selected = ThumbList.SelectedItems.Cast<PageItem>().Select(p => p.Index).OrderBy(i => i).ToArray();
        if (selected.Length == 0) return;
        DragDrop.DoDragDrop(ThumbList, new DataObject(PageDragFormat, selected), DragDropEffects.Move);
    }

    private PageItem? ItemUnder(DependencyObject? element)
    {
        while (element is not null && element is not ListBoxItem)
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        return (element as ListBoxItem)?.DataContext as PageItem;
    }

    private void ThumbList_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(PageDragFormat))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            var target = ItemUnder(e.OriginalSource as DependencyObject);
            if (target is not null) SetStatus($"Soltar para colocar junto a la página {target.Number}");
        }
    }

    private void ThumbList_Drop(object sender, DragEventArgs e)
    {
        if (!Allowed(DocAction.Modify))
        {
            CheckAllowed(DocAction.Modify);
            e.Handled = true;
            return;
        }
        if (_doc is null || e.Data.GetData(PageDragFormat) is not int[] pages || pages.Length == 0) return;
        e.Handled = true;

        int count = _pages.Count;
        int insertBefore = count;
        if (ItemUnder(e.OriginalSource as DependencyObject) is { } target &&
            ThumbList.ItemContainerGenerator.ContainerFromItem(target) is ListBoxItem container)
        {
            bool lowerHalf = e.GetPosition(container).Y > container.ActualHeight / 2;
            insertBefore = target.Index + (lowerHalf ? 1 : 0);
        }
        // Posición final teniendo en cuenta que las páginas movidas desaparecen de su sitio
        int destination = insertBefore - pages.Count(p => p < insertBefore);
        destination = Math.Clamp(destination, 0, count - pages.Length);
        bool contiguous = pages[^1] - pages[0] == pages.Length - 1;
        if (contiguous && destination == pages[0])
        {
            SetStatus("Listo");
            return;
        }

        PushUndo();
        Guard("No se pudieron mover las páginas.", () =>
        {
            if (!_doc.MovePages(pages, destination)) throw new InvalidOperationException("PDFium rechazó el movimiento.");
            AfterEdit(destination, Enumerable.Range(destination, pages.Length));
            SetStatus(pages.Length == 1 ? "Página movida. Ctrl+Z para deshacer." : $"{pages.Length} páginas movidas. Ctrl+Z para deshacer.");
        });
    }

    private void ThumbList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (_doc is null)
        {
            e.Handled = true;
            return;
        }
        var menu = new ContextMenu();
        void Add(string header, RoutedEventHandler handler)
        {
            var item = new MenuItem { Header = header };
            item.Click += handler;
            menu.Items.Add(item);
        }
        Add("Girar a la izquierda", RotateLeft_Click);
        Add("Girar a la derecha", RotateRight_Click);
        Add("Eliminar", Delete_Click);
        menu.Items.Add(new Separator());
        Add("Extraer a un PDF nuevo…", Extract_Click);
        Add("Exportar como imagen…", ExportImages_Click);
        menu.Items.Add(new Separator());
        Add("Insertar PDF después…", InsertPdf_Click);
        Add("Insertar imágenes después…", InsertImages_Click);
        Add("Imprimir…", Print_Click);
        menu.Opened += (_, _) =>
        {
            foreach (var item in menu.Items.OfType<MenuItem>()) item.IsEnabled = true;
            ApplyPermissions(menu, ThumbMenuAction);
        };
        ThumbList.ContextMenu = menu;
    }

    // ------------------------------------------------------------------ imprimir

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null || !CheckAllowed(DocAction.Print)) return;
        CloseEditor(commit: true);
        var choice = PrintWindow.Ask(this, _doc, _pages.Count, _currentPage);
        if (choice is null) return;

        try
        {
            using (new WaitCursor())
            {
                SetStatus($"Preparando {choice.Pages.Count} páginas para «{choice.PrinterName}»…");
                using var server = new System.Printing.LocalPrintServer();
                var queue = server.GetPrintQueues(new[] { System.Printing.EnumeratedPrintQueueTypes.Local, System.Printing.EnumeratedPrintQueueTypes.Connections })
                                .FirstOrDefault(q => string.Equals(q.FullName, choice.PrinterName, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidOperationException("La impresora «" + choice.PrinterName + "» ya no está disponible.");
                var ticket = (queue.UserPrintTicket ?? queue.DefaultPrintTicket).Clone();
                int copiesByDriver = 1;
                try
                {
                    var caps = queue.GetPrintCapabilities(ticket);
                    if (caps.MaxCopyCount is { } max && max >= choice.Copies) copiesByDriver = choice.Copies;
                    if (choice.Grayscale && caps.OutputColorCapability.Contains(System.Printing.OutputColor.Grayscale))
                        ticket.OutputColor = System.Printing.OutputColor.Grayscale;
                    if (copiesByDriver > 1 && caps.CollationCapability.Contains(System.Printing.Collation.Collated))
                        ticket.Collation = System.Printing.Collation.Collated;
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "No se pudieron leer las capacidades de la impresora");
                }
                ticket.CopyCount = copiesByDriver;

                // Si el controlador no sabe hacer copias, se mandan las páginas repetidas
                var pages = new List<int>();
                int repeat = copiesByDriver == choice.Copies ? 1 : choice.Copies;
                for (int c = 0; c < repeat; c++) pages.AddRange(choice.Pages);

                // En vectores (nítido y ligero), salvo que haga falta pasar a gris y la impresora no sepa,
                // o que algún campo del formulario no se pueda dibujar así: entonces como imagen, como antes
                bool vector = false;
                if (!choice.Grayscale || ticket.OutputColor == System.Printing.OutputColor.Grayscale)
                {
                    using var copy = _doc.CreatePrintCopy();
                    if (copy is not null)
                    {
                        vector = VectorPrinter.Print(copy, queue.FullName, VectorPrinter.DevModeFor(queue, ticket), pages, choice.FitToPaper, _doc.DisplayName);
                    }
                }
                if (!vector)
                {
                    var dialog = new PrintDialog { PrintQueue = queue, PrintTicket = ticket };
                    var paper = new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight);
                    dialog.PrintDocument(new PdfPaginator(_doc, pages, paper, choice.Grayscale, choice.FitToPaper), _doc.DisplayName);
                }
                Logger.Info($"Impreso en {(vector ? "vectores" : "imagen")}: {Pages(pages.Count)} en «{queue.FullName}»");
            }
            SetStatus(PrintWindow.IsVirtual(choice.PrinterName)
                ? $"{Sent(choice.Pages.Count)} a «{choice.PrinterName}»."
                : $"{Sent(choice.Pages.Count)}{(choice.Copies > 1 ? $" ({choice.Copies} copias)" : "")} a la impresora «{choice.PrinterName}».");
        }
        catch (Exception ex)
        {
            ShowError("No se pudo imprimir.", ex);
        }
    }

    private static string Pages(int n) => n == 1 ? "1 página" : $"{n} páginas";
    private static string Sent(int n) => n == 1 ? "Enviada 1 página" : $"Enviadas {n} páginas";

    /// <summary>Paginador para imprimir: cada página se renderiza a 300 ppp y se ajusta al papel (girándola si conviene).</summary>
    private sealed class PdfPaginator : DocumentPaginator
    {
        private readonly PdfDocument _doc;
        private readonly IReadOnlyList<int> _pages;
        private readonly bool _grayscale;
        private readonly bool _fit;
        private Size _paper;

        public PdfPaginator(PdfDocument doc, IReadOnlyList<int> pages, Size paper, bool grayscale = false, bool fit = true)
        {
            _doc = doc;
            _pages = pages;
            _grayscale = grayscale;
            _fit = fit;
            _paper = paper.Width > 0 && paper.Height > 0 ? paper : new Size(793.7, 1122.5); // A4 a 96 ppp
        }

        public override bool IsPageCountValid => true;
        public override int PageCount => _pages.Count;
        public override Size PageSize { get => _paper; set => _paper = value; }
        public override IDocumentPaginatorSource? Source => null;

        public override DocumentPage GetPage(int pageNumber)
        {
            const double dpi = 300;
            int index = _pages[pageNumber];
            BitmapSource? bitmap = _doc.RenderPageAtDpi(index, dpi);
            if (bitmap is not null && _grayscale) bitmap = new FormatConvertedBitmap(bitmap, PixelFormats.Gray8, null, 0);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                if (bitmap is not null)
                {
                    double w = bitmap.PixelWidth, h = bitmap.PixelHeight;
                    bool rotate = (w > h) != (_paper.Width > _paper.Height);
                    double contentW = rotate ? h : w, contentH = rotate ? w : h;
                    double scale = _fit ? Math.Min(_paper.Width / contentW, _paper.Height / contentH) : 96.0 / dpi;
                    double drawW = w * scale, drawH = h * scale;
                    double boxW = contentW * scale, boxH = contentH * scale;
                    double x = (_paper.Width - boxW) / 2, y = (_paper.Height - boxH) / 2;
                    if (rotate)
                    {
                        dc.PushTransform(new TranslateTransform(x + boxW, y));
                        dc.PushTransform(new RotateTransform(90));
                        dc.DrawImage(bitmap, new Rect(0, 0, drawW, drawH));
                        dc.Pop();
                        dc.Pop();
                    }
                    else
                    {
                        dc.DrawImage(bitmap, new Rect(x, y, drawW, drawH));
                    }
                }
            }
            var box = new Rect(_paper);
            return new DocumentPage(visual, _paper, box, box);
        }
    }

    // ------------------------------------------------------------------ exportar a imágenes

    private void ExportImages_Click(object sender, RoutedEventArgs e)
    {
        // Una imagen de la página se puede imprimir o pasar por OCR: si el autor no permite copiar, tampoco esto
        if (_doc is null || !CheckAllowed(DocAction.Copy)) return;
        var selected = ThumbList.SelectedItems.Cast<PageItem>().Select(p => p.Index).OrderBy(i => i).ToList();
        var options = ExportImagesDialog.Ask(this, _pages.Count, selected.Count);
        if (options is null) return;

        var folderDialog = new OpenFolderDialog { Title = "Carpeta donde guardar las imágenes" };
        if (_doc.FilePath is not null) folderDialog.InitialDirectory = Path.GetDirectoryName(_doc.FilePath);
        if (folderDialog.ShowDialog(this) != true) return;

        var pages = options.OnlySelected && selected.Count > 0 ? selected : Enumerable.Range(0, _pages.Count).ToList();
        string baseName = Path.GetFileNameWithoutExtension(_doc.DisplayName);
        string extension = options.Jpeg ? ".jpg" : ".png";
        Guard("No se pudieron exportar las imágenes.", () =>
        {
            using (new WaitCursor())
            {
                foreach (int index in pages)
                {
                    var bitmap = _doc.RenderPageAtDpi(index, options.Dpi);
                    if (bitmap is null) continue;
                    BitmapEncoder encoder = options.Jpeg ? new JpegBitmapEncoder { QualityLevel = 90 } : new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    string name = pages.Count == 1 ? baseName + extension : $"{baseName}_p{index + 1:000}{extension}";
                    using var stream = File.Create(Path.Combine(folderDialog.FolderName, name));
                    encoder.Save(stream);
                }
            }
            SetStatus($"{(pages.Count == 1 ? "1 imagen guardada" : $"{pages.Count} imágenes guardadas")} en {folderDialog.FolderName}");
        });
    }

    // ------------------------------------------------------------------ recientes

    private void ShowRecentFiles()
    {
        RecentPanel.Children.Clear();
        var recent = RecentFiles.Load();
        RecentHeader.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var path in recent)
        {
            var link = new Button
            {
                // «_» es la tecla de acceso en WPF: se duplica para que se vea tal cual («Ficha_de_cliente.pdf»)
                Content = $"{Path.GetFileName(path)}   —   {Path.GetDirectoryName(path)}".Replace("_", "__"),
                ToolTip = path,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 2, 0, 0),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(220, 220, 220)),
                Cursor = Cursors.Hand,
                MinWidth = 420
            };
            link.Click += (_, _) =>
            {
                if (File.Exists(path)) OpenFile(path);
                else
                {
                    RecentFiles.Remove(path);
                    ShowRecentFiles();
                    ShowError("El archivo ya no existe:\n" + path);
                }
            };
            RecentPanel.Children.Add(link);
        }
    }

    private void MenuRecent_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        MenuRecent.Items.Clear();
        var recent = RecentFiles.Load();
        if (recent.Count == 0)
        {
            MenuRecent.Items.Add(new MenuItem { Header = "(vacío)", IsEnabled = false });
            return;
        }
        foreach (var path in recent)
        {
            var item = new MenuItem { Header = Path.GetFileName(path).Replace("_", "__"), ToolTip = path };
            item.Click += (_, _) =>
            {
                if (!ConfirmDiscard()) return;
                if (File.Exists(path)) OpenFile(path);
                else ShowError("El archivo ya no existe:\n" + path);
            };
            MenuRecent.Items.Add(item);
        }
    }
}

/// <summary>Lista de documentos recientes en %LOCALAPPDATA%\Pliego\recientes.txt.</summary>
public static class RecentFiles
{
    private const int Max = 10;
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pliego", "recientes.txt");

    public static List<string> Load()
    {
        try
        {
            return File.Exists(StorePath)
                ? File.ReadAllLines(StorePath).Where(l => !string.IsNullOrWhiteSpace(l) && File.Exists(l)).Distinct(StringComparer.OrdinalIgnoreCase).Take(Max).ToList()
                : new List<string>();
        }
        catch
        {
            return new List<string>();
        }
    }

    public static void Add(string path)
    {
        var list = Load();
        list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, path);
        Save(list);
    }

    public static void Remove(string path)
    {
        var list = Load();
        list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        Save(list);
    }

    private static void Save(List<string> list)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllLines(StorePath, list.Take(Max));
        }
        catch
        {
            // no es importante
        }
    }
}
