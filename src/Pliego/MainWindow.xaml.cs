using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Pliego.Pdf;

namespace Pliego;

public partial class MainWindow : Window
{
    private const string PdfFilter = "Documentos PDF (*.pdf)|*.pdf|Todos los archivos (*.*)|*.*";
    private const double PageMargin = 10;         // margen arriba y abajo de cada página (igual que Margin="0,10,0,10" en el XAML)
    private const double MinZoom = 0.1;
    private const double MaxZoom = 6.0;
    private const double MaxRenderPixels = 36_000_000;

    private PdfDocument? _doc;
    private ObservableCollection<PageItem> _pages = new();
    private double _zoom = 1.0;
    private int _docVersion;          // cambia cada vez que se reconstruye la lista de páginas
    private int _renderGeneration;
    private int _currentPage;
    private bool _suppressThumbNavigation;
    private readonly DispatcherTimer _renderTimer;
    private readonly SemaphoreSlim _thumbGate = new(1, 1);

    // Búsqueda
    private List<SearchHit> _hits = new();
    private List<List<HighlightRect>> _hitRects = new();
    private int _hitIndex = -1;
    private bool _hasSearch;
    private string _lastQuery = string.Empty;
    private bool _lastMatchCase;
    private CancellationTokenSource? _searchCts;

    public MainWindow(string? startupFile)
    {
        InitializeComponent();

        _renderTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
        _renderTimer.Tick += (_, _) =>
        {
            _renderTimer.Stop();
            _ = RenderVisibleAsync();
        };

        BindPages();
        UpdateUiState();
        InitShellIntegration();
        CheckUpdatesOnStartup();
        InitTextFormatRibbon();
        InitZoomBoxes();

        if (!string.IsNullOrWhiteSpace(startupFile) && File.Exists(startupFile))
            Loaded += (_, _) => OpenFile(startupFile);
    }

    // =====================================================================
    //  Documento
    // =====================================================================

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        var dialog = new OpenFileDialog { Filter = PdfFilter, Title = "Abrir PDF" };
        if (dialog.ShowDialog(this) == true) OpenFile(dialog.FileName);
    }

    private void OpenFile(string path)
    {
        if (ActivateIfOpenElsewhere(path, _doc?.FilePath))
        {
            SetStatus($"«{Path.GetFileName(path)}» ya está abierto en otra ventana de Pliego: se ha traído al frente.");
            return;
        }
        var doc = TryOpenWithPassword(path);
        if (doc is null) return;
        SetDocument(doc);
        int signatures = doc.SignatureCount;
        if (doc.Permissions is { Restricted: true } rights)
        {
            var denied = new List<string>();
            if (!rights.Print) denied.Add("imprimir");
            if (!rights.Copy) denied.Add("copiar el texto");
            if (!rights.Modify) denied.Add("modificarlo");
            if (!rights.Annotate) denied.Add("añadir comentarios");
            string list = string.Join(", ", denied);
            SetStatus($"Abierto: {path} — el autor de este PDF no permite {list}.");
            if (MessageBox.Show(this, $"El autor de este PDF lo ha protegido y no permite {list}.\n\n" +
                                      "Pliego respeta esas restricciones, como Acrobat.\n\n¿Tienes la contraseña de propietario para quitarlas?",
                    "PDF con restricciones", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes)
                return;
            string? owner = InputDialog.Ask(this, "Contraseña de propietario", "Contraseña de propietario del PDF:", isPassword: true);
            if (string.IsNullOrEmpty(owner)) return;
            try
            {
                var full = PdfDocument.Open(path, owner);
                if (full.Permissions.Restricted)
                {
                    full.Dispose();
                    MessageBox.Show(this, "Esa no es la contraseña de propietario. El documento sigue con sus restricciones.", "Pliego");
                    return;
                }
                SetDocument(full);
                SetStatus($"Abierto: {path} — con la contraseña de propietario: sin restricciones.");
            }
            catch (PdfOpenException)
            {
                MessageBox.Show(this, "Esa no es la contraseña de propietario. El documento sigue con sus restricciones.", "Pliego");
            }
            return;
        }
        SetStatus(signatures > 0
            ? $"Abierto: {path} — tiene {signatures} firma(s) digital(es). Míralas en Firmar → Ver firmas."
            : _documentHasForm
                ? $"Abierto: {path} — es un formulario: haz clic en los campos azules para rellenarlos (el azul solo se ve en pantalla, no se imprime)."
                : LooksScanned(doc)
                    ? $"Abierto: {path} — parece escaneado (no tiene texto): Editar → Reconocer texto para poder buscar y copiar."
                    : $"Abierto: {path} — para marcar casillas o escribir encima: pestaña Firmar → Rellenar.");
    }

    /// <summary>Las primeras páginas no tienen texto (son imágenes): un escaneo o una foto.</summary>
    private static bool LooksScanned(PdfDocument doc)
    {
        try
        {
            int pages = Math.Min(3, doc.PageCount);
            return pages > 0 && Enumerable.Range(0, pages).All(i => doc.GetPageText(i).Trim().Length < 20);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private PdfDocument? TryOpenWithPassword(string path)
    {
        string? password = null;
        while (true)
        {
            try
            {
                using (new WaitCursor())
                    return PdfDocument.Open(path, password);
            }
            catch (PdfOpenException ex) when (ex.IsPasswordError)
            {
                string message = password is null
                    ? $"«{Path.GetFileName(path)}» está protegido. Introduce la contraseña:"
                    : "La contraseña no es correcta. Inténtalo de nuevo:";
                password = InputDialog.Ask(this, "Contraseña", message, isPassword: true);
                if (password is null) return null;
            }
            catch (Exception ex)
            {
                ShowError($"No se pudo abrir «{Path.GetFileName(path)}».", ex);
                return null;
            }
        }
    }

    private void SetDocument(PdfDocument? doc)
    {
        CloseEditor(commit: false);
        CancelClickMode();
        ClearSearch();
        ClearUndo();
        _blockCache.Clear();
        _doc?.Dispose();
        _doc = doc;
        _zoom = 1.0;
        RebuildPages(0);
        UpdateUiState();
        SetClickMode(DefaultMode, string.Empty);
        if (doc is not null && doc.FilePath is not null) RecentFiles.Add(doc.FilePath);

        if (doc is not null)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                FitWidth();
                if (_zoom > 2.0) SetZoom(2.0);
                GoToPage(0);
            });
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Save(saveAs: false);
    private void SaveAs_Click(object sender, RoutedEventArgs e) => Save(saveAs: true);

    private bool Save(bool saveAs)
    {
        CommitFormEditor();
        if (_doc is null) return false;
        if (_pages.Count == 0)
        {
            ShowError("El documento no tiene páginas.");
            return false;
        }

        if (_doc.IsModified && _doc.SignatureCount > 0 &&
            MessageBox.Show(this,
                "Este documento tiene firmas digitales. Si guardas los cambios, las firmas dejarán de ser válidas.\n\n" +
                "Consejo: usa «Guardar como» para conservar el original firmado. ¿Continuar?",
                "Documento firmado", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            return false;

        string? path = _doc.FilePath;
        if (saveAs || path is null)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Documento PDF (*.pdf)|*.pdf",
                FileName = _doc.DisplayName,
                DefaultExt = ".pdf",
                AddExtension = true,
                Title = "Guardar PDF"
            };
            if (path is not null) dialog.InitialDirectory = Path.GetDirectoryName(path);
            if (dialog.ShowDialog(this) != true) return false;
            path = dialog.FileName;
        }

        try
        {
            using (new WaitCursor())
                _doc.Save(path);
        }
        catch (Exception ex)
        {
            ShowError("No se pudo guardar el documento. Comprueba que no esté abierto en otro programa.", ex);
            return false;
        }

        UpdateTitle();
        RecentFiles.Add(path);
        SetStatus($"Guardado: {path}");
        return true;
    }

    private void CloseDoc_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null || !ConfirmDiscard()) return;
        SetDocument(null);
        SetStatus("Documento cerrado.");
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_closingForUpdate && !ConfirmDiscard())
        {
            e.Cancel = true;
            return;
        }
        _searchCts?.Cancel();
        _doc?.Dispose();
        _doc = null;
        ReleaseOpenSignal();
    }

    /// <summary>Si hay cambios sin guardar, pregunta. Devuelve false si el usuario cancela.</summary>
    private bool ConfirmDiscard()
    {
        CommitFormEditor();
        if (_doc is null || !_doc.IsModified) return true;
        var answer = MessageBox.Show(this, $"¿Quieres guardar los cambios en «{_doc.DisplayName}»?",
            "Pliego", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer switch
        {
            MessageBoxResult.Yes => Save(saveAs: false),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    // ---- Combinar e imágenes ----

    private void Merge_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        var dialog = new OpenFileDialog
        {
            Filter = PdfFilter,
            Multiselect = true,
            Title = "Selecciona los PDF que quieres combinar"
        };
        if (dialog.ShowDialog(this) != true) return;

        var sorted = dialog.FileNames.OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase).ToList();
        var ordered = MergeOrderDialog.Ask(this, sorted, MergeWarning(sorted));
        if (ordered is null) return;
        var files = ordered.ToArray();
        var doc = PdfDocument.CreateEmpty();
        try
        {
            int at = 0;
            using (new WaitCursor())
            {
                foreach (var file in files)
                {
                    Logger.Info($"Combinar: añadiendo «{Path.GetFileName(file)}»");
                    at += InsertPdfFile(doc, file, at);
                }
                doc = FinishImports(doc, bookmarks: true);
            }
        }
        catch (Exception ex)
        {
            doc.Dispose();
            ShowError("No se pudieron combinar los archivos.", ex);
            return;
        }

        if (doc.PageCount == 0)
        {
            doc.Dispose();
            return;
        }
        SetDocument(doc);
        SetStatus($"{files.Length} archivos combinados. Puedes reordenar páginas y después guardar.");
    }

    /// <summary>
    /// Al combinar se conservan formularios, enlaces internos y marcadores; las firmas digitales no pueden pasar
    /// (el resultado es otro documento): se avisa antes para que nadie se lleve la sorpresa.
    /// </summary>
    private static string? MergeWarning(IEnumerable<string> files)
    {
        bool signed = false;
        foreach (string file in files)
        {
            try
            {
                string text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file));
                signed |= text.Contains("/ByteRange", StringComparison.Ordinal);
            }
            catch (Exception)
            {
                // se avisará al abrirlo
            }
        }
        // Los formularios, los enlaces internos y los marcadores se conservan (ver PdfImportFixer); las firmas no
        return signed
            ? "Atención: las firmas digitales no pasan al documento combinado (sería un documento nuevo, sin firmar). " +
              "Si hace falta, fírmalo de nuevo después de combinar."
            : null;
    }

    private async void NewFromImages_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        var dialog = new OpenFileDialog { Filter = ImageImport.DialogFilter, Multiselect = true, Title = "Selecciona las imágenes" };
        if (dialog.ShowDialog(this) != true) return;

        var doc = PdfDocument.CreateEmpty();
        int added = await InsertImagesAsync(doc, SortByName(dialog.FileNames), 0);
        if (added == 0)
        {
            doc.Dispose();
            return;
        }
        SetDocument(doc);
        SetStatus($"PDF creado con {added} imágenes. Recuerda guardarlo.");
    }

    // =====================================================================
    //  Páginas: lista, posiciones y renderizado
    // =====================================================================

    private void BindPages()
    {
        PageList.ItemsSource = _pages;
        ThumbList.ItemsSource = _pages;
    }

    /// <summary>Vuelve a leer las páginas del documento (tras abrir o editar).</summary>
    private void RebuildPages(int scrollToPage)
    {
        CloseEditor(commit: false);
        CloseFormEditor();
        ShowHover(null, null);
        ClearSelection();
        _blockCache.Clear();
        _docVersion++;
        _renderGeneration++;
        ClearSearch();

        var pages = new ObservableCollection<PageItem>();
        if (_doc is not null)
        {
            int count = _doc.PageCount;
            for (int i = 0; i < count; i++)
            {
                var size = _doc.GetPageSize(i);
                var page = new PageItem(i, size.Width, size.Height);
                page.SetZoom(_zoom);
                pages.Add(page);
            }
        }

        _pages = pages;
        BindPages();
        LoadFormFields();
        _currentPage = Math.Clamp(scrollToPage, 0, Math.Max(0, _pages.Count - 1));
        UpdateTitle();
        UpdatePageInfo();

        int target = _currentPage;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            GoToPage(target);
            ScheduleRender();
        });
    }

    private double GetSlotTop(int index)
    {
        double y = 0;
        for (int i = 0; i < index && i < _pages.Count; i++)
            y += _pages[i].DisplayHeight + 2 * PageMargin;
        return y;
    }

    private (int First, int Last) GetVisibleRange()
    {
        if (_pages.Count == 0) return (0, -1);
        double top = Viewer.VerticalOffset;
        double bottom = top + Math.Max(1, Viewer.ViewportHeight);
        double y = 0;
        int first = -1, last = -1;
        for (int i = 0; i < _pages.Count; i++)
        {
            double h = _pages[i].DisplayHeight + 2 * PageMargin;
            if (y + h >= top && y <= bottom)
            {
                if (first < 0) first = i;
                last = i;
            }
            else if (y > bottom)
            {
                break;
            }
            y += h;
        }
        if (first < 0) first = last = _pages.Count - 1;
        return (first, last);
    }

    private void GoToPage(int index)
    {
        if (_pages.Count == 0) return;
        index = Math.Clamp(index, 0, _pages.Count - 1);
        _currentPage = index;
        Viewer.ScrollToVerticalOffset(GetSlotTop(index));
        ThumbList.ScrollIntoView(_pages[index]);
        UpdatePageInfo();
        ScheduleRender();
    }

    private void ScheduleRender()
    {
        _renderTimer.Stop();
        _renderTimer.Start();
    }

    /// <summary>Renderiza las páginas visibles (y una antes y otra después); libera las lejanas.</summary>
    private async Task RenderVisibleAsync()
    {
        var doc = _doc;
        if (doc is null || _pages.Count == 0) return;

        int generation = ++_renderGeneration;
        int version = _docVersion;
        var pages = _pages;
        var (first, last) = GetVisibleRange();
        int from = Math.Max(0, first - 1);
        int to = Math.Min(pages.Count - 1, last + 1);

        for (int i = 0; i < pages.Count; i++)
        {
            if ((i < from - 3 || i > to + 3) && pages[i].Image is not null)
                pages[i].Image = null;
        }

        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double scale = _zoom * dpi;
        var order = Enumerable.Range(first, last - first + 1).Append(first - 1).Append(last + 1)
            .Where(i => i >= 0 && i < pages.Count)
            .ToList();

        foreach (int index in order)
        {
            if (generation != _renderGeneration || version != _docVersion || !ReferenceEquals(doc, _doc)) return;

            var page = pages[index];
            if (page.Image is not null && Math.Abs(page.RenderedScale - scale) < 0.001) continue;

            double pixelWidth = page.DisplayWidth * dpi;
            double pixelHeight = page.DisplayHeight * dpi;
            double area = pixelWidth * pixelHeight;
            if (area > MaxRenderPixels)
            {
                double f = Math.Sqrt(MaxRenderPixels / area);
                pixelWidth *= f;
                pixelHeight *= f;
            }
            int w = Math.Max(1, (int)Math.Round(pixelWidth));
            int h = Math.Max(1, (int)Math.Round(pixelHeight));

            BitmapSource? bitmap;
            try
            {
                bitmap = await Task.Run(() => doc.RenderPage(index, w, h));
            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"Error al renderizar la página {index + 1}");
                continue;
            }

            if (version != _docVersion || !ReferenceEquals(doc, _doc)) return;
            if (bitmap is not null)
            {
                page.Image = bitmap;
                page.RenderedScale = scale;
            }
        }
    }

    private async void Thumb_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not PageItem page) return;
        await RenderThumbnailAsync(page, element);
    }

    private async Task RenderThumbnailAsync(PageItem page, FrameworkElement? element)
    {
        if (page.Thumbnail is not null) return;
        var doc = _doc;
        if (doc is null) return;
        int version = _docVersion;

        await _thumbGate.WaitAsync();
        try
        {
            if (version != _docVersion || page.Thumbnail is not null || (element is not null && !element.IsLoaded)) return;
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int w = Math.Max(1, (int)Math.Round(page.ThumbWidth * dpi));
            int h = Math.Max(1, (int)Math.Round(page.ThumbHeight * dpi));
            int index = page.Index;
            var bitmap = await Task.Run(() => doc.RenderPage(index, w, h));
            if (version == _docVersion) page.Thumbnail = bitmap;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error al generar una miniatura");
        }
        finally
        {
            _thumbGate.Release();
        }
    }

    private void Thumb_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PageItem page }) page.Thumbnail = null;
    }

    // =====================================================================
    //  Navegación y zoom
    // =====================================================================

    private void Viewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        PositionEditor();
        PositionFormEditor();
        UpdateCurrentPageFromScroll();
        ScheduleRender();
    }

    private void Viewer_SizeChanged(object sender, SizeChangedEventArgs e) => ScheduleRender();

    private void Viewer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) => Viewer.Focus();

    private void Viewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || _doc is null) return;
        SetZoom(e.Delta > 0 ? _zoom * 1.1 : _zoom / 1.1);
        e.Handled = true;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ScheduleRender();
    }

    private void UpdateCurrentPageFromScroll()
    {
        if (_pages.Count == 0) return;
        if (_pinnedPage is int pinned && pinned < _pages.Count && Math.Abs(Viewer.VerticalOffset - _pinnedOffset) < 2) return;
        _pinnedPage = null;

        int index;
        if (Viewer.ScrollableHeight > 0 && Viewer.VerticalOffset >= Viewer.ScrollableHeight - 1)
        {
            index = _pages.Count - 1;
        }
        else
        {
            double reference = Viewer.VerticalOffset + Math.Min(Viewer.ViewportHeight * 0.3, 60);
            double y = 0;
            index = _pages.Count - 1;
            for (int i = 0; i < _pages.Count; i++)
            {
                y += _pages[i].DisplayHeight + 2 * PageMargin;
                if (reference < y)
                {
                    index = i;
                    break;
                }
            }
        }

        if (index == _currentPage) return;
        _currentPage = index;
        UpdatePageInfo();
        ThumbList.ScrollIntoView(_pages[index]);
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e) => GoToPage(_currentPage - 1);
    private void NextPage_Click(object sender, RoutedEventArgs e) => GoToPage(_currentPage + 1);

    private void PageBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (int.TryParse(PageBox.Text, out int number) && number >= 1 && number <= _pages.Count)
            GoToPage(number - 1);
        else
            UpdatePageInfo();
        e.Handled = true;
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom * 1.25);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom / 1.25);
    private void FitWidth_Click(object sender, RoutedEventArgs e) => FitWidth();
    private void ActualSize_Click(object sender, RoutedEventArgs e) => SetZoom(1.0);

    private void FitPage_Click(object sender, RoutedEventArgs e)
    {
        if (_pages.Count == 0 || Viewer.ViewportWidth <= 0) return;
        var page = _pages[_currentPage];
        double zoomW = (Viewer.ViewportWidth - 24) / (page.WidthPt * 96.0 / 72.0);
        double zoomH = (Viewer.ViewportHeight - 2 * PageMargin - 4) / (page.HeightPt * 96.0 / 72.0);
        SetZoom(Math.Min(zoomW, zoomH));
        GoToPage(_currentPage);
    }

    private void FitWidth()
    {
        if (_pages.Count == 0) return;
        double available = Viewer.ViewportWidth - 24;
        if (available < 50) return;
        double widest = _pages.Max(p => p.WidthPt) * 96.0 / 72.0;
        SetZoom(available / widest);
    }

    private void SetZoom(double zoom)
    {
        if (_doc is null) return;
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        if (Math.Abs(zoom - _zoom) < 0.0001) return;

        // Mantener la misma zona a la vista
        int anchor = _currentPage;
        double fraction = 0;
        if (_pages.Count > 0)
        {
            double slotHeight = _pages[anchor].DisplayHeight + 2 * PageMargin;
            fraction = (Viewer.VerticalOffset - GetSlotTop(anchor)) / slotHeight;
        }
        double horizontalFraction = Viewer.ScrollableWidth > 0 ? Viewer.HorizontalOffset / Viewer.ScrollableWidth : 0.5;

        _zoom = zoom;
        foreach (var page in _pages) page.SetZoom(zoom);
        Viewer.UpdateLayout();

        if (_pages.Count > 0)
        {
            double slotHeight = _pages[anchor].DisplayHeight + 2 * PageMargin;
            Viewer.ScrollToVerticalOffset(GetSlotTop(anchor) + fraction * slotHeight);
            Viewer.ScrollToHorizontalOffset(horizontalFraction * Viewer.ScrollableWidth);
        }

        UpdatePageInfo();
        ScheduleRender();
        if (_editor is not null)
            Dispatcher.BeginInvoke(ApplyEditorStyle, DispatcherPriority.Loaded);
    }

    // =====================================================================
    //  Operaciones con páginas
    // =====================================================================

    /// <summary>Páginas seleccionadas en las miniaturas; si no hay ninguna, la página actual.</summary>
    private List<int> GetSelectedPages()
    {
        var selected = ThumbList.SelectedItems.Cast<PageItem>().Select(p => p.Index).Distinct().OrderBy(i => i).ToList();
        if (selected.Count == 0 && _pages.Count > 0) selected.Add(_currentPage);
        return selected;
    }

    private int GetInsertPosition()
    {
        if (_pages.Count == 0) return 0;
        var selected = ThumbList.SelectedItems.Cast<PageItem>().Select(p => p.Index).ToList();
        return selected.Count > 0 ? selected.Max() + 1 : _currentPage + 1;
    }

    private void AfterEdit(int scrollTo, IEnumerable<int>? reselect = null)
    {
        RebuildPages(scrollTo);
        if (reselect is not null)
        {
            _suppressThumbNavigation = true;
            try
            {
                ThumbList.SelectedItems.Clear();
                foreach (int i in reselect)
                    if (i >= 0 && i < _pages.Count) ThumbList.SelectedItems.Add(_pages[i]);
            }
            finally
            {
                _suppressThumbNavigation = false;
            }
        }
        UpdateUiState();
    }

    private void RotateLeft_Click(object sender, RoutedEventArgs e) => RotateSelected(-1);
    private void RotateRight_Click(object sender, RoutedEventArgs e) => RotateSelected(1);

    private void RotateSelected(int quarterTurns)
    {
        if (_doc is null) return;
        Guard("No se pudieron girar las páginas.", () =>
        {
            var selected = GetSelectedPages();
            PushUndo();
            _doc.RotatePages(selected, quarterTurns);
            AfterEdit(_currentPage, selected);
            SetStatus(selected.Count == 1 ? $"Página {selected[0] + 1} girada." : $"{selected.Count} páginas giradas.");
        });
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        var selected = GetSelectedPages();
        if (selected.Count >= _pages.Count)
        {
            ShowError("No se pueden eliminar todas las páginas del documento.");
            return;
        }
        string question = selected.Count == 1
            ? $"¿Eliminar la página {selected[0] + 1}?"
            : $"¿Eliminar {selected.Count} páginas?";
        if (MessageBox.Show(this, question, "Eliminar páginas", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            return;

        Guard("No se pudieron eliminar las páginas.", () =>
        {
            PushUndo();
            _doc.DeletePages(selected);
            AfterEdit(selected[0]);
            SetStatus(selected.Count == 1 ? "Página eliminada." : $"{selected.Count} páginas eliminadas.");
        });
    }

    private void ThumbList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && _doc is not null)
        {
            Delete_Click(sender, e);
            e.Handled = true;
        }
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void MoveSelected(int direction)
    {
        if (_doc is null) return;
        var selected = GetSelectedPages();
        int destination = direction < 0 ? selected[0] - 1 : selected[0] + 1;
        if (destination < 0 || destination > _pages.Count - selected.Count) return;

        Guard("No se pudieron mover las páginas.", () =>
        {
            PushUndo();
            if (!_doc.MovePages(selected.ToArray(), destination))
                throw new InvalidOperationException("PDFium rechazó el movimiento.");
            AfterEdit(destination, Enumerable.Range(destination, selected.Count));
            SetStatus("Páginas movidas.");
        });
    }

    private void InsertPdf_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        var dialog = new OpenFileDialog { Filter = PdfFilter, Multiselect = true, Title = "Insertar PDF" };
        if (dialog.ShowDialog(this) != true) return;

        int at = GetInsertPosition();
        PushUndo();
        Guard("No se pudo insertar el PDF.", () =>
        {
            int inserted = 0;
            using (new WaitCursor())
            {
                foreach (var file in SortByName(dialog.FileNames))
                    inserted += InsertPdfFile(_doc, file, at + inserted);
                FinishImports(_doc, bookmarks: false);
            }
            AfterEdit(at, Enumerable.Range(at, inserted));
            SetStatus($"{inserted} páginas insertadas.");
        });
    }

    /// <summary>
    /// Después de insertar PDF y antes de dibujar: reconstruye campos, enlaces y marcadores (ver
    /// PdfDocument.CompleteImports). Si el documento es el abierto, lo sustituye. Devuelve el documento que queda.
    /// </summary>
    private PdfDocument FinishImports(PdfDocument doc, bool bookmarks)
    {
        var rebuilt = doc.CompleteImports(bookmarks);
        if (rebuilt is null) return doc;
        if (ReferenceEquals(doc, _doc))
        {
            _doc = rebuilt;
            _blockCache.Clear();
        }
        doc.Dispose();
        return rebuilt;
    }

    /// <summary>Inserta un PDF pidiendo contraseña si hace falta. Devuelve las páginas insertadas.</summary>
    private int InsertPdfFile(PdfDocument target, string path, int at)
    {
        string? password = null;
        while (true)
        {
            try
            {
                return target.InsertDocument(path, at, password);
            }
            catch (PdfOpenException ex) when (ex.IsPasswordError)
            {
                password = InputDialog.Ask(this, "Contraseña",
                    $"«{Path.GetFileName(path)}» está protegido. Introduce la contraseña:", isPassword: true);
                if (password is null) return 0;
            }
        }
    }

    private async void InsertImages_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        var dialog = new OpenFileDialog { Filter = ImageImport.DialogFilter, Multiselect = true, Title = "Insertar imágenes" };
        if (dialog.ShowDialog(this) != true) return;

        int at = GetInsertPosition();
        PushUndo();
        int added = await InsertImagesAsync(_doc, SortByName(dialog.FileNames), at);
        if (added > 0)
        {
            AfterEdit(at, Enumerable.Range(at, added));
            SetStatus(added == 1 ? "1 página insertada desde la imagen." : $"{added} páginas insertadas desde las imágenes.");
        }
    }

    private async Task<int> InsertImagesAsync(PdfDocument target, IReadOnlyList<string> files, int at)
    {
        var prepared = new List<PreparedImage>();
        var failed = new List<string>();

        using (new WaitCursor())
        {
            foreach (var file in files)
            {
                try
                {
                    // Un TIFF de escáner puede traer varias páginas: se insertan todas
                    int pages = await Task.Run(() => ImageImport.PageCount(file));
                    for (int page = 0; page < pages; page++)
                    {
                        int current = page;
                        prepared.Add(await Task.Run(() => ImageImport.Prepare(file, current)));
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, $"Imagen no válida: {file}");
                    failed.Add($"• {Path.GetFileName(file)}: {ex.Message}");
                }
            }

            if (prepared.Count > 0)
            {
                try
                {
                    target.InsertImages(prepared, at);
                }
                catch (Exception ex)
                {
                    ShowError("No se pudieron insertar las imágenes.", ex);
                    return 0;
                }
            }
        }

        if (failed.Count > 0)
            ShowError("Algunas imágenes no se pudieron leer:\n\n" + string.Join("\n", failed));
        return prepared.Count;
    }

    private void Extract_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null || !CheckAllowed(DocAction.Copy)) return;
        var selected = GetSelectedPages();
        string baseName = Path.GetFileNameWithoutExtension(_doc.DisplayName);
        var dialog = new SaveFileDialog
        {
            Filter = "Documento PDF (*.pdf)|*.pdf",
            FileName = $"{baseName}_pag_{DescribeRanges(selected)}.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            Title = "Guardar páginas extraídas"
        };
        if (_doc.FilePath is not null) dialog.InitialDirectory = Path.GetDirectoryName(_doc.FilePath);
        if (dialog.ShowDialog(this) != true) return;

        Guard("No se pudieron extraer las páginas.", () =>
        {
            using (new WaitCursor())
                _doc.ExtractPages(selected, dialog.FileName);
            SetStatus($"{selected.Count} páginas guardadas en {dialog.FileName}");
        });
    }

    private void Split_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        string? input = InputDialog.Ask(this, "Dividir PDF",
            $"El documento tiene {_pages.Count} páginas. ¿Cuántas páginas quieres en cada archivo?", "1");
        if (input is null) return;
        if (!int.TryParse(input.Trim(), out int perFile) || perFile < 1)
        {
            ShowError("Escribe un número entero mayor que 0.");
            return;
        }

        var folderDialog = new OpenFolderDialog { Title = "Carpeta donde guardar los archivos" };
        if (_doc.FilePath is not null) folderDialog.InitialDirectory = Path.GetDirectoryName(_doc.FilePath);
        if (folderDialog.ShowDialog(this) != true) return;

        string folder = folderDialog.FolderName;
        string baseName = Path.GetFileNameWithoutExtension(_doc.DisplayName);
        var parts = new List<(List<int> Pages, string Path)>();
        for (int start = 0; start < _pages.Count; start += perFile)
        {
            int end = Math.Min(_pages.Count, start + perFile);
            string name = end - start == 1 ? $"{baseName}_p{start + 1}.pdf" : $"{baseName}_p{start + 1}-{end}.pdf";
            parts.Add((Enumerable.Range(start, end - start).ToList(), Path.Combine(folder, name)));
        }

        int existing = parts.Count(p => File.Exists(p.Path));
        if (existing > 0 && MessageBox.Show(this, $"{existing} archivos ya existen en esa carpeta y se sobrescribirán. ¿Continuar?",
                "Dividir PDF", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            return;

        Guard("No se pudo dividir el documento.", () =>
        {
            using (new WaitCursor())
                foreach (var part in parts)
                    _doc.ExtractPages(part.Pages, part.Path);
            SetStatus($"Documento dividido en {parts.Count} archivos en {folder}");
        });
    }

    // =====================================================================
    //  Búsqueda
    // =====================================================================

    /// <summary>La casilla «Aa» (distinguir mayúsculas) solo aparece cuando se está buscando algo.</summary>
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) =>
        MatchCaseBox.Visibility = SearchBox.Text.Length > 0 || MatchCaseBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            RunSearch((Keyboard.Modifiers & ModifierKeys.Shift) == 0);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            SearchBox.Clear();
            ClearSearch();
            e.Handled = true;
        }
    }

    private void SearchNext_Click(object sender, RoutedEventArgs e) => RunSearch(true);
    private void SearchPrev_Click(object sender, RoutedEventArgs e) => RunSearch(false);

    private async void RunSearch(bool forward)
    {
        if (_doc is null) return;
        string query = SearchBox.Text.Trim();
        bool matchCase = MatchCaseBox.IsChecked == true;
        if (query.Length == 0)
        {
            ClearSearch();
            return;
        }

        if (!_hasSearch || query != _lastQuery || matchCase != _lastMatchCase)
        {
            _searchCts?.Cancel();
            var cts = new CancellationTokenSource();
            _searchCts = cts;
            var doc = _doc;
            int version = _docVersion;
            SetStatus($"Buscando «{query}»…");

            List<SearchHit> hits;
            try
            {
                hits = await Task.Run(() => doc.Search(query, matchCase, cts.Token));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                ShowError("Error al buscar.", ex);
                return;
            }
            if (cts.IsCancellationRequested || version != _docVersion || !ReferenceEquals(doc, _doc)) return;

            ClearSearch();
            _hasSearch = true;
            _lastQuery = query;
            _lastMatchCase = matchCase;
            _hits = hits;

            foreach (var hit in hits)
            {
                var rects = hit.Rects.Select(r => new HighlightRect
                {
                    X = r.X * 1000 - 1,
                    Y = r.Y * 1000 - 1,
                    W = r.Width * 1000 + 2,
                    H = r.Height * 1000 + 2
                }).ToList();
                foreach (var rect in rects) _pages[hit.PageIndex].Highlights.Add(rect);
                _hitRects.Add(rects);
            }

            if (hits.Count == 0)
            {
                SearchInfo.Text = "Sin resultados";
                SetStatus($"No se encontró «{query}».");
                return;
            }

            int start = hits.FindIndex(h => h.PageIndex >= _currentPage);
            _hitIndex = start < 0 ? 0 : start;
            ShowCurrentHit();
            SetStatus($"{hits.Count} resultados para «{query}».");
            return;
        }

        if (_hits.Count == 0) return;
        _hitIndex = (_hitIndex + (forward ? 1 : -1) + _hits.Count) % _hits.Count;
        ShowCurrentHit();
    }

    private void ShowCurrentHit()
    {
        foreach (var list in _hitRects)
            foreach (var rect in list)
                rect.IsCurrent = false;
        foreach (var rect in _hitRects[_hitIndex]) rect.IsCurrent = true;

        var hit = _hits[_hitIndex];
        var page = _pages[hit.PageIndex];
        var first = hit.Rects[0];

        double y = GetSlotTop(hit.PageIndex) + PageMargin + first.Y * page.DisplayHeight;
        Viewer.ScrollToVerticalOffset(Math.Max(0, y - Viewer.ViewportHeight / 3));
        // Con páginas de tamaños distintos la posición calculada puede no coincidir con la real: se corrige con la
        // posición de la página ya dibujada y el resultado queda en el tercio superior de la vista
        try
        {
            Viewer.UpdateLayout();
            if (PageList.ItemContainerGenerator.ContainerFromIndex(hit.PageIndex) is FrameworkElement container)
            {
                double top = container.TransformToAncestor(Viewer).Transform(new Point(0, 0)).Y + Viewer.VerticalOffset;
                double target = top + PageMargin + first.Y * page.DisplayHeight;
                if (Math.Abs(target - y) > 1) Viewer.ScrollToVerticalOffset(Math.Max(0, target - Viewer.ViewportHeight / 3));
            }
        }
        catch (InvalidOperationException)
        {
            // la página aún no está en pantalla: vale la posición calculada
        }

        if (Viewer.ScrollableWidth > 0)
        {
            double pageLeft = Math.Max(0, (Viewer.ExtentWidth - page.DisplayWidth) / 2);
            double x = pageLeft + first.X * page.DisplayWidth;
            Viewer.ScrollToHorizontalOffset(Math.Max(0, x - Viewer.ViewportWidth / 2));
        }

        SearchInfo.Text = $"{_hitIndex + 1} de {_hits.Count}";

        // El contador de páginas dice la página del resultado (arriba de la vista aún se ve la anterior) hasta que
        // se desplace la vista a mano
        Viewer.UpdateLayout();
        _pinnedPage = hit.PageIndex;
        _pinnedOffset = Viewer.VerticalOffset;
        if (_currentPage != hit.PageIndex)
        {
            _currentPage = hit.PageIndex;
            UpdatePageInfo();
            ThumbList.ScrollIntoView(_pages[hit.PageIndex]);
        }
    }

    private int? _pinnedPage;
    private double _pinnedOffset;

    private void ClearSearch()
    {
        _searchCts?.Cancel();
        foreach (var page in _pages)
            for (int i = page.Highlights.Count - 1; i >= 0; i--)
                if (page.Highlights[i].Kind == HighlightKind.Search) page.Highlights.RemoveAt(i);
        _hits = new List<SearchHit>();
        _hitRects = new List<List<HighlightRect>>();
        _hitIndex = -1;
        _hasSearch = false;
        if (SearchInfo is not null) SearchInfo.Text = string.Empty;
    }

    // =====================================================================
    //  Arrastrar y soltar, teclado
    // =====================================================================

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

        // Un documento de Word, Excel o PowerPoint: se convierte a PDF y se abre
        if (files.Length == 1 && OfficeConverter.IsSupported(files[0]))
        {
            await ConvertOfficeAsync(files[0]);
            return;
        }
        var pdfs = SortByName(files.Where(f => string.Equals(Path.GetExtension(f), ".pdf", StringComparison.OrdinalIgnoreCase)));
        var images = SortByName(files.Where(ImageImport.IsImageFile));
        if (pdfs.Count == 0 && images.Count == 0)
        {
            SetStatus("Se pueden soltar PDF, imágenes o un documento de Word, Excel o PowerPoint (se convierte a PDF).");
            return;
        }

        bool insert = false;
        if (_doc is not null && !Allowed(DocAction.Modify))
        {
            // PDF protegido que no se puede modificar: no se le pueden añadir páginas, se abren aparte
            if (!ConfirmDiscard()) return;
        }
        else if (_doc is not null)
        {
            var answer = MessageBox.Show(this,
                "¿Añadir los archivos al final del documento actual?\n\nSí: añadirlos al documento abierto.\nNo: abrirlos como documento nuevo.",
                "Pliego", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return;
            insert = answer == MessageBoxResult.Yes;
            if (!insert && !ConfirmDiscard()) return;
        }

        try
        {
            if (insert && _doc is not null)
            {
                PushUndo();
                int at = _pages.Count;
                int added = 0;
                using (new WaitCursor())
                {
                    foreach (var pdf in pdfs)
                        added += InsertPdfFile(_doc, pdf, at + added);
                    FinishImports(_doc, bookmarks: false);
                }
                added += await InsertImagesAsync(_doc, images, at + added);
                AfterEdit(at, Enumerable.Range(at, added));
                SetStatus($"{added} páginas añadidas.");
                return;
            }

            if (pdfs.Count == 1 && images.Count == 0)
            {
                OpenFile(pdfs[0]);
                return;
            }

            var doc = PdfDocument.CreateEmpty();
            int count = 0;
            using (new WaitCursor())
            {
                foreach (var pdf in pdfs)
                    count += InsertPdfFile(doc, pdf, count);
                doc = FinishImports(doc, bookmarks: true);
            }
            count += await InsertImagesAsync(doc, images, count);
            if (count == 0)
            {
                doc.Dispose();
                return;
            }
            SetDocument(doc);
            SetStatus($"Documento nuevo con {count} páginas. Recuerda guardarlo.");
        }
        catch (Exception ex)
        {
            ShowError("No se pudieron cargar los archivos.", ex);
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (_editor is not null && HandleEditorKeys(e, key, ctrl) && (e.Handled || !(ctrl && key == Key.S)))
            return;

        if (ctrl && !shift && key is Key.Z or Key.Y && !(Keyboard.FocusedElement is TextBox))
        {
            if (key == Key.Z) Undo(); else Redo();
            e.Handled = true;
            return;
        }

        bool typing = Keyboard.FocusedElement is TextBox;
        if (key == Key.Escape && (_selection is not null || _clickMode is not (ClickMode.None or ClickMode.Select)))
        {
            ClearSelection();
            CancelClickMode();
            e.Handled = true;
            return;
        }
        if (_selection is not null && !typing && !ThumbList.IsKeyboardFocusWithin && key is Key.Left or Key.Right or Key.Up or Key.Down && !ctrl)
        {
            NudgeSelection(key, shift);
            e.Handled = true;
            return;
        }
        bool freeKeys = !typing && !ThumbList.IsKeyboardFocusWithin;
        if (_selection is not null && freeKeys && !ctrl && key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract)
        {
            ScaleSelectionStep(key is Key.OemPlus or Key.Add, shift);
            e.Handled = true;
            return;
        }
        if (ctrl && freeKeys && key == Key.D && _selection is not null)
        {
            DuplicateSelection();
            e.Handled = true;
            return;
        }
        if (ctrl && freeKeys && key == Key.C && _selection is not null && CopySelection())
        {
            e.Handled = true;
            return;
        }
        if (ctrl && freeKeys && key == Key.A && _doc is not null && _editor is null)
        {
            var element = _selection?.Element ?? _lastPageElement;
            if (element is { DataContext: PageItem page })
            {
                SelectAllOnPage(page, element);
                e.Handled = true;
                return;
            }
        }
        if (key == Key.Delete && _selection is not null && !typing)
        {
            DeleteSelection();
            e.Handled = true;
            return;
        }
        if (ctrl && key == Key.V && !typing && _doc is not null && Clipboard.ContainsImage() && _pages.Count > 0)
        {
            PasteImage(_pages[_currentPage], 0.5, 0.4);
            e.Handled = true;
            return;
        }
        if (ctrl && key == Key.P && _doc is not null)
        {
            Print_Click(this, e);
            e.Handled = true;
            return;
        }

        if (ctrl)
        {
            switch (key)
            {
                case Key.O: Open_Click(this, e); break;
                case Key.S: Save(saveAs: shift); break;
                case Key.W: CloseDoc_Click(this, e); break;
                case Key.F:
                    if (_doc is null) return;
                    SearchBox.Focus();
                    SearchBox.SelectAll();
                    break;
                case Key.OemPlus: case Key.Add: SetZoom(_zoom * 1.25); break;
                case Key.OemMinus: case Key.Subtract: SetZoom(_zoom / 1.25); break;
                case Key.D0: case Key.NumPad0: FitWidth(); break;
                case Key.D1: case Key.NumPad1: SetZoom(1.0); break;
                default: return;
            }
            e.Handled = true;
        }
        else if (key == Key.F3)
        {
            RunSearch(!shift);
            e.Handled = true;
        }
    }

    // =====================================================================
    //  Estado de la interfaz
    // =====================================================================

    private void ThumbList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressThumbNavigation) return;
        if (ThumbList.SelectedItems.Count == 1 && ThumbList.SelectedItem is PageItem page)
            GoToPage(page.Index);
    }

    private void UpdateUiState()
    {
        bool hasDoc = _doc is not null;
        BtnSave.IsEnabled = hasDoc;
        QuickSave.IsEnabled = hasDoc;
        ViewToolBar.IsEnabled = hasDoc;
        PageToolBar.IsEnabled = hasDoc;
        SearchControls.IsEnabled = hasDoc; // el aviso de versión nueva sigue activo sin documento
        MenuSave.IsEnabled = hasDoc;
        MenuSaveAs.IsEnabled = hasDoc;
        MenuClose.IsEnabled = hasDoc;
        EditTab.IsEnabled = hasDoc;
        CommentTab.IsEnabled = hasDoc;
        ViewTab.IsEnabled = hasDoc;
        SignToolBar.IsEnabled = hasDoc;
        FillToolBar.IsEnabled = hasDoc;
        SignTabDoc.IsEnabled = hasDoc;
        EditToolBar.IsEnabled = hasDoc;
        UpdateUndoButtons();
        WelcomePanel.Visibility = hasDoc ? Visibility.Collapsed : Visibility.Visible;
        if (!hasDoc) ShowRecentFiles();
        // PDF protegido por su autor (sin la contraseña de propietario): se respeta lo que no permite, como Acrobat
        var rights = _doc?.Permissions;
        BtnPrint.IsEnabled = hasDoc && rights?.Print != false;
        MenuPrint.IsEnabled = hasDoc && rights?.Print != false;
        if (rights is { Modify: false })
        {
            EditTab.IsEnabled = false;
            EditToolBar.IsEnabled = false;
            PageToolBar.IsEnabled = false;
        }
        if (rights is { Annotate: false }) CommentTab.IsEnabled = false;
        MenuExportImages.IsEnabled = hasDoc && Allowed(DocAction.Copy);
        MenuExportWord.IsEnabled = hasDoc && Allowed(DocAction.Copy);
        MenuProtect.IsEnabled = hasDoc && Allowed(DocAction.Modify);
        BtnHandwriting.IsEnabled = BtnHandwriting2.IsEnabled = hasDoc && Allowed(DocAction.Modify);
        BtnSignCert.IsEnabled = BtnSignCert2.IsEnabled = hasDoc && Allowed(DocAction.Sign);
        if (!Allowed(DocAction.Modify)) FillToolBar.IsEnabled = false;
        MenuCompare.IsEnabled = hasDoc;
        UpdateTitle();
        UpdatePageInfo();
    }

    private void UpdateTitle()
    {
        Title = _doc is null ? "Pliego" : $"{(_doc.IsModified ? "● " : "")}{_doc.DisplayName} — Pliego";
        SyncOpenSignal();
    }

    private void UpdatePageInfo()
    {
        int count = _pages.Count;
        PageBox.Text = count == 0 ? string.Empty : (_currentPage + 1).ToString();
        PageCountText.Text = $"/ {count}";
        ShowZoomValue();
        StatusPage.Text = count == 0 ? string.Empty : $"Página {_currentPage + 1} de {count}";
    }

    private void SetStatus(string message) => StatusText.Text = message;

    private void ShowError(string message, Exception? ex = null)
    {
        if (ex is ActionNotAllowedException || ex?.InnerException is ActionNotAllowedException) return; // ya se dijo en la barra de estado
        if (ex is not null) Logger.Error(ex, message);
        string text = ex is null ? message : $"{message}\n\n{ex.Message}";
        MessageBox.Show(this, text, "Pliego", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void Guard(string errorMessage, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            ShowError(errorMessage, ex);
            UpdateTitle();
        }
    }

    private static List<string> SortByName(IEnumerable<string> files) =>
        files.OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>[0,1,2,5] → "1-3_6"</summary>
    private static string DescribeRanges(IReadOnlyList<int> sorted)
    {
        var parts = new List<string>();
        int i = 0;
        while (i < sorted.Count)
        {
            int start = sorted[i];
            int end = start;
            while (i + 1 < sorted.Count && sorted[i + 1] == end + 1)
            {
                end++;
                i++;
            }
            parts.Add(start == end ? $"{start + 1}" : $"{start + 1}-{end + 1}");
            i++;
        }
        string text = string.Join("_", parts);
        return text.Length > 60 ? text[..60] : text;
    }
}
