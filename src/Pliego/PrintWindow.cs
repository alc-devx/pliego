using System.Diagnostics;
using System.Globalization;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pliego.Pdf;

namespace Pliego;

/// <summary>Lo elegido en la ventana de imprimir.</summary>
public sealed record PrintChoice(string PrinterName, IReadOnlyList<int> Pages, int Copies, bool Grayscale, bool FitToPaper);

/// <summary>
/// Ventana de imprimir propia: lista de impresoras, páginas, copias, color y una vista previa.
/// Sustituye a la ventana clásica de Windows, que tarda y se queda en negro cuando no hay impresora.
/// </summary>
public sealed class PrintWindow : SmallDialog
{
    private readonly PdfDocument _doc;
    private readonly int _pageCount;
    private readonly int _currentPage;
    private readonly ComboBox _printer = new() { Width = 330, Height = 26, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _printerInfo = new() { Foreground = Brushes.DimGray, FontSize = 11.5, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 340 };
    private readonly RadioButton _all = new() { Content = "Todas", IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
    private readonly RadioButton _current = new() { Margin = new Thickness(0, 2, 0, 2) };
    private readonly RadioButton _range = new() { Content = "Páginas:", Margin = new Thickness(0, 2, 0, 2), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _rangeText = new() { Width = 150, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(3, 2, 3, 2), ToolTip = "Por ejemplo: 1-3, 5, 8-10" };
    private readonly TextBox _copies = new() { Text = "1", Width = 44, TextAlignment = TextAlignment.Center, Padding = new Thickness(2) };
    private readonly CheckBox _gray = new() { Content = "En blanco y negro (ahorra tinta de color)", Margin = new Thickness(0, 8, 0, 0) };
    private readonly RadioButton _fit = new() { Content = "Ajustar al papel", IsChecked = true, GroupName = "scale", Margin = new Thickness(0, 2, 0, 2) };
    private readonly RadioButton _actual = new() { Content = "Tamaño real (100 %)", GroupName = "scale", Margin = new Thickness(0, 2, 0, 2) };
    private readonly Image _preview = new() { Stretch = Stretch.Uniform, Width = 210, Height = 280 };
    private readonly TextBlock _previewInfo = new() { HorizontalAlignment = HorizontalAlignment.Center, Foreground = Brushes.DimGray, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Border _noPrinter;
    private readonly StackPanel _noPrinterPanel = new();
    private readonly TextBlock _noPrinterText = new()
    {
        TextWrapping = TextWrapping.Wrap,
        Text = "No hay ninguna impresora instalada en este equipo. Pulsa «Añadir…» para conectar una " +
               "(Windows la busca en la red o por USB). Si solo quieres un archivo, usa Archivo → Guardar como."
    };
    private readonly Button _startSpooler = new()
    {
        Content = "Activar el servicio de impresión", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 8, 0, 0),
        HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed,
        ToolTip = "Pone en marcha la «Cola de impresión» de Windows (y la deja en automático). Windows pedirá permiso de administrador."
    };
    private bool _spoolerStopped;
    private readonly Button _ok;
    private List<int> _pages = new();
    private int _previewIndex;

    private PrintWindow(PdfDocument doc, int pageCount, int currentPage) : base("Imprimir")
    {
        _doc = doc;
        _pageCount = pageCount;
        _currentPage = currentPage;
        _current.Content = $"Solo la página actual ({currentPage + 1})";

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel();
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        left.Children.Add(Heading("Impresora", 0));
        var printerRow = new StackPanel { Orientation = Orientation.Horizontal };
        printerRow.Children.Add(_printer);
        var add = new Button { Content = "Añadir…", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 2, 8, 2), ToolTip = "Abrir la configuración de Windows para añadir una impresora" };
        add.Click += (_, _) => OpenPrinterSettings();
        printerRow.Children.Add(add);
        left.Children.Add(printerRow);
        left.Children.Add(_printerInfo);
        _printer.Items.Add("Buscando impresoras…");
        _printer.SelectedIndex = 0;
        _printer.IsEnabled = false;

        _noPrinter = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF4, 0xCE)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0xC0, 0x60)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 8, 0, 0),
            MaxWidth = 420,
            Visibility = Visibility.Collapsed,
            Child = _noPrinterPanel
        };
        _noPrinterPanel.Children.Add(_noPrinterText);
        _startSpooler.Click += async (_, _) => await StartSpoolerAsync();
        _noPrinterPanel.Children.Add(_startSpooler);
        left.Children.Add(_noPrinter);

        left.Children.Add(Heading("Páginas"));
        left.Children.Add(_all);
        left.Children.Add(_current);
        var rangeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        rangeRow.Children.Add(_range);
        rangeRow.Children.Add(_rangeText);
        left.Children.Add(rangeRow);
        _rangeText.Text = pageCount == 1 ? "1" : $"1-{pageCount}";
        _rangeText.GotKeyboardFocus += (_, _) => _range.IsChecked = true;
        _rangeText.TextChanged += (_, _) => { if (_range.IsChecked == true) UpdatePages(); };
        _all.Checked += (_, _) => UpdatePages();
        _current.Checked += (_, _) => UpdatePages();
        _range.Checked += (_, _) => UpdatePages();

        left.Children.Add(Heading("Opciones"));
        var copiesRow = new StackPanel { Orientation = Orientation.Horizontal };
        copiesRow.Children.Add(new TextBlock { Text = "Copias:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var minus = new Button { Content = "−", Width = 26, Padding = new Thickness(0) };
        var plus = new Button { Content = "+", Width = 26, Padding = new Thickness(0) };
        minus.Click += (_, _) => _copies.Text = Math.Max(1, Copies - 1).ToString(CultureInfo.InvariantCulture);
        plus.Click += (_, _) => _copies.Text = Math.Min(999, Copies + 1).ToString(CultureInfo.InvariantCulture);
        copiesRow.Children.Add(minus);
        copiesRow.Children.Add(_copies);
        copiesRow.Children.Add(plus);
        left.Children.Add(copiesRow);
        left.Children.Add(_gray);
        _gray.Checked += (_, _) => ShowPreview();
        _gray.Unchecked += (_, _) => ShowPreview();
        var scaleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        scaleRow.Children.Add(_fit);
        _actual.Margin = new Thickness(14, 2, 0, 2);
        scaleRow.Children.Add(_actual);
        left.Children.Add(scaleRow);

        // Vista previa
        var right = new StackPanel();
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        right.Children.Add(Heading("Vista previa", 0));
        right.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xE3, 0xE7, 0xEC)),
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(4),
            Child = new Border
            {
                Background = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.25 },
                Child = _preview
            }
        });
        var nav = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        var prev = new Button { Content = "◀", Width = 30 };
        var next = new Button { Content = "▶", Width = 30 };
        prev.Click += (_, _) => { if (_previewIndex > 0) { _previewIndex--; ShowPreview(); } };
        next.Click += (_, _) => { if (_previewIndex < _pages.Count - 1) { _previewIndex++; ShowPreview(); } };
        nav.Children.Add(prev);
        nav.Children.Add(_previewInfo);
        _previewInfo.Margin = new Thickness(10, 0, 10, 0);
        _previewInfo.VerticalAlignment = VerticalAlignment.Center;
        nav.Children.Add(next);
        right.Children.Add(nav);

        Body.Children.Add(grid);
        _ok = AddButton("Imprimir", isDefault: true);
        _ok.IsEnabled = false;
        _ok.Click += (_, _) =>
        {
            if (_pages.Count == 0)
            {
                MessageBox.Show(this, "Escribe qué páginas quieres imprimir, por ejemplo 1-3, 5.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            DialogResult = true;
        };
        AddButton("Cancelar", isCancel: true);

        UpdatePages();
        Loaded += async (_, _) => await LoadPrintersAsync();
    }

    private static TextBlock Heading(string text, double top = 14) => new()
    {
        Text = text, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0x3A, 0x5C)),
        Margin = new Thickness(0, top, 0, 5)
    };

    private int Copies => int.TryParse(_copies.Text, out int n) ? Math.Clamp(n, 1, 999) : 1;

    /// <summary>Las impresoras se buscan en segundo plano para que la ventana no se quede congelada.</summary>
    private async Task LoadPrintersAsync()
    {
        List<(string Name, bool IsDefault)> printers;
        string? error = null;
        try
        {
            // System.Printing funciona mejor en un hilo STA: se usa uno aparte para no congelar la ventana
            var done = new TaskCompletionSource<List<(string, bool)>>();
            var thread = new Thread(() =>
            {
                try
                {
                    done.SetResult(ListPrinters());
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            printers = await done.Task;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "No se pudo obtener la lista de impresoras");
            printers = new List<(string, bool)>();
            error = ex.Message;
            // "El servidor RPC no está disponible": el servicio Cola de impresión está detenido o desactivado
            _spoolerStopped = ex is PrintServerException || ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 1722 } ||
                              ex.Message.Contains("RPC", StringComparison.OrdinalIgnoreCase);
        }

        _printer.Items.Clear();
        foreach (var (name, isDefault) in printers)
            _printer.Items.Add(new ComboBoxItem { Content = name + (isDefault ? "  (predeterminada)" : ""), Tag = name });
        _printer.IsEnabled = printers.Count > 0;
        bool onlyVirtual = printers.All(p => IsVirtual(p.Name));
        _noPrinter.Visibility = onlyVirtual ? Visibility.Visible : Visibility.Collapsed;
        _startSpooler.Visibility = _spoolerStopped ? Visibility.Visible : Visibility.Collapsed;
        if (_spoolerStopped)
        {
            _noPrinterText.Text = "El servicio de impresión de Windows («Cola de impresión») está detenido, así que Windows no ve " +
                                  "ninguna impresora (por eso la ventana de imprimir de Windows se quedaba en negro). " +
                                  "Puedes activarlo con el botón de abajo y después añadir tu impresora.";
            error = null;
        }
        if (printers.Count == 0)
        {
            _printer.Items.Add("(ninguna)");
            _printer.SelectedIndex = 0;
            _printerInfo.Text = error is null ? "" : "No se pudo leer la lista de impresoras: " + error;
            _ok.IsEnabled = false;
            return;
        }
        string? last = Settings.Get("impresora");
        int index = printers.FindIndex(p => p.Name == last);
        _printer.SelectionChanged -= PrinterChanged;
        _printer.SelectionChanged += PrinterChanged;
        _printer.SelectedIndex = index >= 0 ? index : 0;
        UpdatePrinterInfo();
        _ok.IsEnabled = true;
    }

    /// <summary>Arranca la Cola de impresión (con permiso de administrador) y vuelve a buscar impresoras.</summary>
    private async Task StartSpoolerAsync()
    {
        if (!await StartPrintServiceAsync()) return;
        _spoolerStopped = false;
        _printer.Items.Clear();
        _printer.Items.Add("Buscando impresoras…");
        _printer.SelectedIndex = 0;
        _noPrinterText.Text = "No hay ninguna impresora instalada en este equipo. Pulsa «Añadir…» para conectar una " +
                              "(Windows la busca en la red o por USB). Si solo quieres un archivo, usa Archivo → Guardar como.";
        await LoadPrintersAsync();
    }

    /// <summary>
    /// Pone en marcha el servicio «Cola de impresión» de Windows y lo deja en automático (pide permiso de administrador).
    /// Devuelve false si el usuario dice que no.
    /// </summary>
    public static async Task<bool> StartPrintServiceAsync()
    {
        try
        {
            var start = new ProcessStartInfo("cmd.exe", "/c sc config Spooler start= auto & net start Spooler")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var process = Process.Start(start);
            if (process is not null) await process.WaitForExitAsync();
            await Task.Delay(1500); // a Windows le cuesta un momento tener lista «Microsoft Print to PDF»
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // el usuario dijo que no al permiso de administrador
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "No se pudo arrancar la cola de impresión");
            return false;
        }
    }

    /// <summary>Impresoras instaladas (la predeterminada primero, las virtuales al final).</summary>
    public static List<(string Name, bool IsDefault)> ListPrinters()
    {
        using var server = new LocalPrintServer();
        string? defaultName = null;
        try
        {
            defaultName = LocalPrintServer.GetDefaultPrintQueue()?.FullName;
        }
        catch (Exception)
        {
            // sin impresora predeterminada
        }
        return server.GetPrintQueues(new[] { EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections })
            .Select(q => (q.FullName, string.Equals(q.FullName, defaultName, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(p => p.Item2).ThenBy(p => IsVirtual(p.FullName)).ThenBy(p => p.FullName)
            .ToList();
    }

    private void PrinterChanged(object sender, SelectionChangedEventArgs e) => UpdatePrinterInfo();

    private void UpdatePrinterInfo()
    {
        string? name = SelectedPrinter;
        _printerInfo.Text = name is null ? "" :
            IsVirtual(name) ? "No es una impresora de verdad: guarda un archivo (te preguntará dónde)." : "";
    }

    private string? SelectedPrinter => (_printer.SelectedItem as ComboBoxItem)?.Tag as string;

    /// <summary>Impresoras que no imprimen en papel (Microsoft Print to PDF, XPS, OneNote, fax…).</summary>
    public static bool IsVirtual(string name)
    {
        string n = name.ToLowerInvariant();
        return n.Contains("pdf") || n.Contains("xps") || n.Contains("onenote") || n.Contains("fax") || n.Contains("send to");
    }

    private void UpdatePages()
    {
        if (_all.IsChecked == true) _pages = Enumerable.Range(0, _pageCount).ToList();
        else if (_current.IsChecked == true) _pages = new List<int> { _currentPage };
        else _pages = ParseRanges(_rangeText.Text, _pageCount);
        _previewIndex = Math.Clamp(_previewIndex, 0, Math.Max(0, _pages.Count - 1));
        ShowPreview();
    }

    /// <summary>"1-3, 5, 8-" → índices 0,1,2,4,7… (sin repetir, en orden).</summary>
    public static List<int> ParseRanges(string text, int pageCount)
    {
        var result = new List<int>();
        foreach (string raw in text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string part = raw.Trim();
            int dash = part.IndexOfAny(new[] { '-', '–' });
            int from, to;
            if (dash < 0)
            {
                if (!int.TryParse(part, out from)) continue;
                to = from;
            }
            else
            {
                string a = part[..dash].Trim(), b = part[(dash + 1)..].Trim();
                from = a.Length == 0 ? 1 : int.TryParse(a, out int x) ? x : -1;
                to = b.Length == 0 ? pageCount : int.TryParse(b, out int y) ? y : -1;
                if (from < 0 || to < 0) continue;
            }
            if (from > to) (from, to) = (to, from);
            for (int p = Math.Max(1, from); p <= Math.Min(pageCount, to); p++)
                if (!result.Contains(p - 1)) result.Add(p - 1);
        }
        return result;
    }

    private void ShowPreview()
    {
        if (_pages.Count == 0)
        {
            _preview.Source = null;
            _previewInfo.Text = "Ninguna página";
            return;
        }
        int index = _pages[Math.Clamp(_previewIndex, 0, _pages.Count - 1)];
        var size = _doc.GetPageSize(index);
        double scale = Math.Min(210 / size.Width, 280 / size.Height);
        int w = Math.Max(1, (int)(size.Width * scale * 1.5)), h = Math.Max(1, (int)(size.Height * scale * 1.5));
        BitmapSource? bitmap = null;
        try
        {
            bitmap = _doc.RenderPage(index, w, h);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Vista previa de impresión");
        }
        if (bitmap is not null && _gray.IsChecked == true) bitmap = new FormatConvertedBitmap(bitmap, PixelFormats.Gray8, null, 0);
        _preview.Source = bitmap;
        _preview.Width = size.Width * scale;
        _preview.Height = size.Height * scale;
        _previewInfo.Text = $"Página {index + 1} ({_previewIndex + 1} de {_pages.Count})";
    }

    private static void OpenPrinterSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:printers") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "No se pudo abrir la configuración de impresoras");
        }
    }

    public static PrintChoice? Ask(Window owner, PdfDocument doc, int pageCount, int currentPage)
    {
        var window = new PrintWindow(doc, pageCount, currentPage) { Owner = owner };
        if (window.ShowDialog() != true || window.SelectedPrinter is not { } printer) return null;
        Settings.Set("impresora", printer);
        return new PrintChoice(printer, window._pages, window.Copies, window._gray.IsChecked == true, window._fit.IsChecked == true);
    }
}
