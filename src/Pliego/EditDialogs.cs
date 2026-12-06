using System.Security.Cryptography.X509Certificates;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Pliego.Pdf;

namespace Pliego;

/// <summary>Base común: ventana modal pequeña con botones abajo a la derecha.</summary>
public abstract class SmallDialog : Window
{
    protected readonly StackPanel Body = new() { Margin = new Thickness(16) };
    protected readonly StackPanel Buttons = new()
    {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = HorizontalAlignment.Right,
        Margin = new Thickness(0, 14, 0, 0)
    };

    protected SmallDialog(string title)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var root = new DockPanel();
        DockPanel.SetDock(Buttons, Dock.Bottom);
        Buttons.Margin = new Thickness(16, 0, 16, 16);
        root.Children.Add(Buttons);
        root.Children.Add(Body);
        Content = root;
    }

    protected Button AddButton(string text, bool isDefault = false, bool isCancel = false)
    {
        var button = new Button
        {
            Content = text,
            IsDefault = isDefault,
            IsCancel = isCancel,
            MinWidth = 90,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(8, 0, 0, 0)
        };
        Buttons.Children.Add(button);
        return button;
    }

    protected static TextBlock Label(string text, double top = 8) =>
        new()
        {
            Text = text,
            Margin = new Thickness(0, top, 0, 4),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 520,
            HorizontalAlignment = HorizontalAlignment.Left
        };
}

// =====================================================================
//  Firma manuscrita
// =====================================================================

public static class HandwritingStore
{
    public static string PathOnDisk { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pliego", "firma.png");

    public static bool Exists => File.Exists(PathOnDisk);

    public static void Save(BitmapSource bitmap)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathOnDisk)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(PathOnDisk);
        encoder.Save(stream);
    }
}

public sealed class HandwritingDialog : SmallDialog
{
    private static readonly Color InkBlue = Color.FromRgb(25, 40, 110);

    private readonly TabControl _tabs = new() { Width = 560 };
    private readonly InkCanvas _ink = new()
    {
        Width = 520,
        Height = 190,
        Background = Brushes.White,
        DefaultDrawingAttributes = new DrawingAttributes
        {
            Color = InkBlue,
            Width = 2.6,
            Height = 2.6,
            FitToCurve = true
        }
    };

    // Escribir el nombre con una letra de tipo manuscrito (como «Escribir» en Acrobat)
    private readonly TextBox _typedName = new() { Padding = new Thickness(4), FontSize = 14, Margin = new Thickness(0, 4, 0, 8) };
    private readonly StackPanel _styles = new();
    private string? _typedFont;

    // Imagen de una firma en papel (escaneada o foto con el móvil): se quita el fondo blanco
    private readonly Image _imagePreview = new() { Height = 120, MaxWidth = 500, Stretch = Stretch.Uniform, Margin = new Thickness(0, 8, 0, 0) };
    private BitmapSource? _cleanImage;

    /// <summary>Letras manuscritas que traen Windows u Office (solo se ofrecen las instaladas).</summary>
    private static readonly string[] ScriptFonts = { "Segoe Script", "Ink Free", "Lucida Handwriting", "Segoe Print", "Brush Script MT", "Mistral" };

    private HandwritingDialog() : base("Firma manuscrita")
    {
        Body.Children.Add(Label("Se guarda en este equipo para ponerla en documentos o en el sello de la firma con certificado. " +
                                "Ojo: una firma dibujada o escrita no tiene validez legal por sí sola; la que vale ante la Administración es la firma con certificado.", 0));
        Body.Children[^1].SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        Body.Children[^1].SetValue(MaxWidthProperty, 560.0);

        // Dibujar
        var drawPanel = new StackPanel { Margin = new Thickness(8) };
        drawPanel.Children.Add(new TextBlock { Text = "Dibuja tu firma con el ratón, el dedo o un lápiz:", Margin = new Thickness(0, 0, 0, 4) });
        drawPanel.Children.Add(new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = _ink });
        var clear = new Button { Content = "Borrar", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        clear.Click += (_, _) => _ink.Strokes.Clear();
        drawPanel.Children.Add(clear);
        _tabs.Items.Add(new TabItem { Header = "Dibujar", Content = drawPanel });

        // Escribir
        var typePanel = new StackPanel { Margin = new Thickness(8) };
        typePanel.Children.Add(new TextBlock { Text = "Escribe tu nombre y elige un estilo:" });
        typePanel.Children.Add(_typedName);
        typePanel.Children.Add(_styles);
        _typedName.TextChanged += (_, _) => FillStyles();
        _tabs.Items.Add(new TabItem { Header = "Escribir", Content = typePanel });

        // Imagen
        var imagePanel = new StackPanel { Margin = new Thickness(8) };
        imagePanel.Children.Add(new TextBlock
        {
            Text = "Firma en un papel blanco con bolígrafo oscuro y escanéala o hazle una foto con el móvil. " +
                   "Pliego quita el fondo y recorta los bordes.",
            TextWrapping = TextWrapping.Wrap, MaxWidth = 520
        });
        var load = new Button { Content = "Elegir imagen…", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        load.Click += (_, _) => LoadImage();
        imagePanel.Children.Add(load);
        imagePanel.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Margin = new Thickness(0, 8, 0, 0), Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xF8)), Child = _imagePreview });
        _tabs.Items.Add(new TabItem { Header = "Imagen (escaneada o foto)", Content = imagePanel });

        Body.Children.Add(_tabs);
        FillStyles();

        var ok = AddButton("Usar esta firma", isDefault: true);
        ok.Click += (_, _) => Accept();
        AddButton("Cancelar", isCancel: true);
    }

    private void FillStyles()
    {
        _styles.Children.Clear();
        string text = string.IsNullOrWhiteSpace(_typedName.Text) ? "Tu nombre" : _typedName.Text.Trim();
        var installed = Fonts.SystemFontFamilies.Select(f => f.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string font in ScriptFonts.Where(installed.Contains).Take(4))
        {
            var option = new RadioButton
            {
                GroupName = "estilo", Tag = font, Margin = new Thickness(0, 2, 0, 2), VerticalContentAlignment = VerticalAlignment.Center,
                IsChecked = font == (_typedFont ??= font),
                Content = new TextBlock { Text = text, FontFamily = new FontFamily(font), FontSize = 30, Foreground = new SolidColorBrush(InkBlue), Margin = new Thickness(6, 0, 0, 0) }
            };
            option.Checked += (_, _) => _typedFont = font;
            _styles.Children.Add(option);
        }
        if (_styles.Children.Count == 0)
            _styles.Children.Add(new TextBlock { Text = "Este equipo no tiene letras de tipo manuscrito instaladas.", Foreground = Brushes.DimGray });
    }

    private void Accept()
    {
        BitmapSource? result = _tabs.SelectedIndex switch
        {
            0 => _ink.Strokes.Count == 0 ? null : RenderStrokes(),
            1 => string.IsNullOrWhiteSpace(_typedName.Text) || _typedFont is null ? null : RenderTyped(_typedName.Text.Trim(), _typedFont),
            _ => _cleanImage
        };
        if (result is null)
        {
            MessageBox.Show(this, _tabs.SelectedIndex switch
            {
                0 => "Dibuja primero la firma.",
                1 => "Escribe tu nombre y elige un estilo.",
                _ => "Elige primero la imagen de tu firma."
            }, "Pliego");
            return;
        }
        HandwritingStore.Save(result);
        DialogResult = true;
    }

    private BitmapSource RenderStrokes()
    {
        var bounds = _ink.Strokes.GetBounds();
        const double pad = 4;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-bounds.X + pad, -bounds.Y + pad));
            _ink.Strokes.Draw(dc);
            dc.Pop();
        }
        return Rasterize(visual, bounds.Width + 2 * pad, bounds.Height + 2 * pad);
    }

    private static BitmapSource RenderTyped(string text, string font)
    {
        var formatted = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily(font), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 64,
            new SolidColorBrush(InkBlue), 1.0);
        var ink = formatted.BuildGeometry(new Point(0, 0)).Bounds;
        const double pad = 6;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawText(formatted, new Point(-ink.X + pad, -ink.Y + pad));
        return Rasterize(visual, ink.Width + 2 * pad, ink.Height + 2 * pad);
    }

    private static BitmapSource Rasterize(Visual visual, double width, double height)
    {
        const double dpi = 96 * 3; // 3x para que se vea nítida al imprimir
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(width * 3)), Math.Max(1, (int)Math.Ceiling(height * 3)), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private void LoadImage()
    {
        var dialog = new OpenFileDialog { Filter = "Imágenes|*.png;*.jpg;*.jpeg;*.bmp;*.heic;*.webp", Title = "Imagen de tu firma" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(dialog.FileName);
            image.EndInit();
            _cleanImage = CleanScannedSignature(image);
            _imagePreview.Source = _cleanImage;
            if (_cleanImage is null)
                MessageBox.Show(this, "No se ha encontrado ninguna firma en la imagen (¿está muy clara o el papel no es blanco?).", "Pliego");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "No se pudo leer la imagen: " + ex.Message, "Pliego");
        }
    }

    /// <summary>
    /// Quita el fondo de una firma escaneada o fotografiada: lo claro pasa a transparente (con borde suave), el trazo
    /// se queda con su color y se recorta lo que sobra. Las fotos grandes se reducen a un tamaño razonable.
    /// </summary>
    public static BitmapSource? CleanScannedSignature(BitmapSource source)
    {
        BitmapSource input = source;
        double longest = Math.Max(source.PixelWidth, source.PixelHeight);
        if (longest > 2400)
            input = new TransformedBitmap(source, new ScaleTransform(2400 / longest, 2400 / longest));
        var bgra = new FormatConvertedBitmap(input, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        bgra.CopyPixels(px, stride, 0);

        // El fondo de una foto no es blanco puro: se toma como referencia el tono claro típico de la imagen
        var histogram = new int[256];
        for (int i = 0; i < px.Length; i += 4) histogram[(px[i] * 29 + px[i + 1] * 150 + px[i + 2] * 77) >> 8]++;
        int paper = 255, seen = 0;
        for (int v = 255; v >= 0; v--) { seen += histogram[v]; if (seen > px.Length / 4 / 2) { paper = v; break; } } // mediana
        double ink = paper - 60, soft = paper - 25; // por debajo de ink: trazo opaco; entre ink y soft: semitransparente

        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * stride + x * 4;
                int lum = (px[i] * 29 + px[i + 1] * 150 + px[i + 2] * 77) >> 8;
                byte alpha = lum <= ink ? (byte)255 : lum >= soft ? (byte)0 : (byte)(255 * (soft - lum) / (soft - ink));
                px[i + 3] = alpha;
                if (alpha > 40)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        if (maxX < 0) return null;
        int pad = 6;
        minX = Math.Max(0, minX - pad); minY = Math.Max(0, minY - pad);
        maxX = Math.Min(w - 1, maxX + pad); maxY = Math.Min(h - 1, maxY + pad);
        var full = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
        var cropped = new CroppedBitmap(full, new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1));
        cropped.Freeze();
        return cropped;
    }

    /// <summary>Devuelve true si se ha guardado una firma.</summary>
    public static bool Ask(Window owner) => new HandwritingDialog { Owner = owner }.ShowDialog() == true;
}

// =====================================================================
//  Firma digital con certificado
// =====================================================================

public sealed record SignOptions(X509Certificate2 Certificate, string? Reason, string? Location, bool Visible,
    bool IncludeHandwriting, string? TimestampUrl, bool LongTermValidation, bool ShowTaxId, StampStyle Style = StampStyle.Formal);

public sealed class SignDialog : SmallDialog
{
    private readonly ListBox _certificates = new() { Height = 170, MinWidth = 560 };
    private readonly TextBlock _certInfo = new() { Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap, MaxWidth = 600, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBox _reason = new() { Padding = new Thickness(3) };
    private readonly TextBox _location = new() { Padding = new Thickness(3) };
    private readonly CheckBox _visible = new() { Content = "Firma visible (después eliges dónde con un clic)", IsChecked = true, Margin = new Thickness(0, 10, 0, 0) };
    private readonly CheckBox _handwriting = new() { Content = "Incluir mi firma manuscrita (garabato) en el sello", Margin = new Thickness(0, 6, 0, 0) };
    private readonly CheckBox _showTaxId = new() { Content = "Mostrar mi NIF/DNI en el sello (no es necesario: va dentro del certificado)", Margin = new Thickness(0, 6, 0, 0) };
    private readonly ComboBox _style = new() { Margin = new Thickness(0, 4, 0, 0), MinWidth = 380, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Image _preview = new() { Height = 56, MaxWidth = 220, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _nameLine = new() { Margin = new Thickness(0, 4, 0, 0), Foreground = Brushes.DimGray };
    private readonly CheckBox _timestamp = new()
    {
        Content = "Añadir sello de tiempo (certifica la hora de la firma; necesita internet)",
        IsChecked = true,
        Margin = new Thickness(0, 10, 0, 0)
    };
    private readonly TextBox _timestampUrl = new() { Text = DefaultTimestampUrl, Padding = new Thickness(3), Margin = new Thickness(20, 4, 0, 0) };

    public const string DefaultTimestampUrl = "http://timestamp.digicert.com";

    private readonly CheckBox _ltv = new()
    {
        Content = "Validación a largo plazo (LTV): guardar en el PDF las listas de revocación (necesita internet)",
        IsChecked = true,
        Margin = new Thickness(0, 8, 0, 0)
    };
    private List<CertificateEntry> _items = new();
    private readonly CheckBox _showInvalid = new() { Content = "Ver también los caducados o sin clave privada (no se pueden usar)", Margin = new Thickness(0, 4, 0, 0), FontSize = 11 };

    /// <summary>
    /// Lo que se enseña en las listas: los certificados que sirven para firmar. Los de pruebas que crean
    /// otros programas (localhost, Docker, Visual Studio...) nunca; los caducados o sin clave, solo si se pide.
    /// </summary>
    public static List<CertificateEntry> Visible(List<CertificateEntry> all, bool includeInvalid) =>
        all.Where(e => e.Kind != CertificateKind.Test && (e.Usable || includeInvalid)).ToList();

    private SignDialog() : base("Firmar con certificado digital")
    {
        Body.Children.Add(Label("Elige el certificado (personal, de representante de empresa, sello de empresa, DNIe…). " +
                                "Si está en una tarjeta, Windows te pedirá el PIN.", 0));
        Body.Children.Add(_certificates);
        Body.Children.Add(_certInfo);
        Body.Children.Add(_showInvalid);
        _showInvalid.Checked += (_, _) => FillCertificates();
        _showInvalid.Unchecked += (_, _) => FillCertificates();
        var certButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        var refresh = new Button { Content = "Buscar de nuevo", Padding = new Thickness(8, 2, 8, 2) };
        refresh.Click += (_, _) => FillCertificates();
        var import = new Button { Content = "Importar certificado (.pfx / .p12)…", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(8, 0, 0, 0) };
        import.Click += (_, _) => ImportCertificate();
        certButtons.Children.Add(refresh);
        certButtons.Children.Add(import);
        Body.Children.Add(certButtons);
        FillCertificates();

        Body.Children.Add(Label("Motivo (opcional):"));
        Body.Children.Add(_reason);
        Body.Children.Add(Label("Lugar (opcional):"));
        Body.Children.Add(_location);
        Body.Children.Add(_visible);
        _style.Items.Add("Formal: recuadro con los datos (como los sellos de la Administración)");
        _style.Items.Add("Nombre destacado (como el de Adobe Acrobat)");
        _style.SelectedIndex = Settings.Get("estilo-sello") == "destacado" ? 1 : 0;
        var styleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 4, 0, 0) };
        styleRow.Children.Add(new TextBlock { Text = "Aspecto del sello:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 8, 0) });
        styleRow.Children.Add(_style);
        Body.Children.Add(styleRow);
        _visible.Checked += (_, _) => _style.IsEnabled = true;
        _visible.Unchecked += (_, _) => _style.IsEnabled = false;

        _handwriting.IsEnabled = HandwritingStore.Exists;
        _handwriting.IsChecked = HandwritingStore.Exists;
        Body.Children.Add(_handwriting);

        // Vista previa de la firma manuscrita guardada y botón para dibujarla aquí mismo
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 4, 0, 0) };
        var frame = new Border
        {
            BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Background = Brushes.White,
            Padding = new Thickness(4), MinWidth = 160, Child = _preview
        };
        row.Children.Add(frame);
        var draw = new Button { Content = "Crear mi firma (dibujar, escribir o imagen)…", Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(8, 3, 8, 3), VerticalAlignment = VerticalAlignment.Center };
        draw.Click += (_, _) =>
        {
            if (HandwritingDialog.Ask(this))
            {
                LoadPreview();
                _handwriting.IsEnabled = _visible.IsChecked == true;
                _handwriting.IsChecked = true;
            }
        };
        row.Children.Add(draw);
        Body.Children.Add(row);
        Body.Children.Add(_showTaxId);
        Body.Children.Add(_nameLine);
        LoadPreview();
        _certificates.SelectionChanged += (_, _) => UpdateNameLine();
        _showTaxId.Checked += (_, _) => UpdateNameLine();
        _showTaxId.Unchecked += (_, _) => UpdateNameLine();
        UpdateNameLine();
        Body.Children.Add(_timestamp);
        Body.Children.Add(_timestampUrl);
        Body.Children.Add(_ltv);
        _timestamp.Checked += (_, _) => _timestampUrl.IsEnabled = true;
        _timestamp.Unchecked += (_, _) => _timestampUrl.IsEnabled = false;
        _visible.Checked += (_, _) => _handwriting.IsEnabled = HandwritingStore.Exists;
        _visible.Unchecked += (_, _) => _handwriting.IsEnabled = false;

        var ok = AddButton("Firmar…", isDefault: true);
        ok.Click += (_, _) =>
        {
            if (SelectedEntry is null)
            {
                MessageBox.Show(this, "Elige un certificado válido de la lista.", "Firmar", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            DialogResult = true;
        };
        AddButton("Cancelar", isCancel: true);
    }

    private void LoadPreview()
    {
        if (!HandwritingStore.Exists)
        {
            _preview.Source = null;
            return;
        }
        try
        {
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(HandwritingStore.PathOnDisk);
            image.EndInit();
            _preview.Source = image;
        }
        catch
        {
            _preview.Source = null;
        }
    }

    private void UpdateNameLine()
    {
        if (SelectedEntry is not { } entry)
        {
            _nameLine.Text = "";
            return;
        }
        var cert = entry.Certificate;
        string? tax = _showTaxId.IsChecked == true ? PdfSigner.TaxId(cert) : null;
        string org = entry.Organization is null ? "" : $" en representación de {CertificateCatalog.ToTitle(entry.Organization)}";
        _nameLine.Text = $"En el sello aparecerá: «Firmado digitalmente por {PdfSigner.FriendlyName(cert)}{(tax is null ? "" : " - " + tax)}{org}»";
    }

    private CertificateEntry? SelectedEntry =>
        _certificates.SelectedItem is ListBoxItem { Tag: CertificateEntry entry } && entry.Usable ? entry : null;

    /// <summary>Rellena la lista con todos los certificados del equipo: los válidos y, en gris, los que no sirven y por qué.</summary>
    private void FillCertificates()
    {
        var previous = SelectedEntry?.Certificate.Thumbprint;
        var errors = new List<string>();
        var all = CertificateCatalog.LoadAll(errors);
        _items = Visible(all, _showInvalid.IsChecked == true);
        _certificates.Items.Clear();
        foreach (var entry in _items)
            _certificates.Items.Add(BuildItem(entry, selectableOnlyIfUsable: true));

        // Selección: el mismo de antes o el primero válido (en el DNIe, mejor el de firma que el de autenticación)
        var target = _certificates.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is CertificateEntry e && e.Usable && e.Certificate.Thumbprint == previous)
                     ?? _certificates.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is CertificateEntry e && e.Usable && e.KindLabel != "DNIe (autenticación)")
                     ?? _certificates.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is CertificateEntry e && e.Usable);
        _certificates.SelectedItem = target;

        int usable = _items.Count(e => e.Usable);
        int hidden = all.Count(e => e.Kind != CertificateKind.Test && !e.Usable);
        _showInvalid.Visibility = hidden > 0 || _showInvalid.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        _certInfo.Text = (usable == 0
                             ? "No hay ningún certificado válido para firmar. "
                             : usable == 1 ? "1 certificado válido para firmar. " : $"{usable} certificados válidos para firmar. ") +
                         "¿Falta alguno? Si es del DNIe o de una tarjeta, conecta el lector con la tarjeta y pulsa «Buscar de nuevo». " +
                         "Si solo lo tienes en Firefox o en un archivo de copia, impórtalo con su contraseña." +
                         (errors.Count > 0 ? "\n(Aviso: " + string.Join("; ", errors) + ")" : "");
        UpdateNameLine();
    }

    /// <summary>Elemento de lista de un certificado: resumen y, debajo, si vale para firmar o por qué no.</summary>
    public static ListBoxItem BuildItem(CertificateEntry entry, bool selectableOnlyIfUsable)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
        panel.Children.Add(new TextBlock { Text = CertificateCatalog.Summary(entry), FontWeight = entry.Usable ? FontWeights.SemiBold : FontWeights.Normal });
        string detail = entry.Usable
            ? $"Válido para firmar · almacén de {(entry.StoreLabel == "Usuario" ? "tu usuario" : "este equipo")}"
            : "No se puede usar: " + entry.Problem;
        panel.Children.Add(new TextBlock
        {
            Text = detail, FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxWidth = 560,
            Foreground = entry.Usable ? Brushes.SeaGreen : Brushes.Firebrick
        });
        var item = new ListBoxItem { Content = panel, Tag = entry, ToolTip = entry.Certificate.Subject };
        if (selectableOnlyIfUsable) item.IsEnabled = entry.Usable;
        if (!entry.Usable) item.Opacity = 0.75;
        return item;
    }

    private void ImportCertificate()
    {
        var cert = ImportInteractive(this);
        if (cert is null) return;
        FillCertificates();
        var item = _certificates.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is CertificateEntry e && e.Certificate.Thumbprint == cert.Thumbprint);
        if (item is not null && item.IsEnabled) _certificates.SelectedItem = item;
    }

    /// <summary>Pide un .pfx/.p12 y su contraseña y lo instala en el almacén personal del usuario.</summary>
    public static X509Certificate2? ImportInteractive(Window owner)
    {
        var open = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Copia de certificado (*.pfx;*.p12)|*.pfx;*.p12",
            Title = "Importar certificado con clave privada"
        };
        if (open.ShowDialog(owner) != true) return null;
        var password = InputDialog.Ask(owner, "Importar certificado", "Contraseña con la que se exportó el certificado:", isPassword: true);
        if (password is null) return null;
        try
        {
            var cert = CertificateCatalog.ImportPfx(open.FileName, password);
            MessageBox.Show(owner, $"Certificado importado en tu almacén personal de Windows:\n{PdfSigner.FriendlyName(cert)}",
                "Importar certificado", MessageBoxButton.OK, MessageBoxImage.Information);
            return cert;
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, "No se pudo importar: " + ex.Message +
                                  "\n\nComprueba la contraseña y que el archivo incluye la clave privada.",
                "Importar certificado", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    public static SignOptions? Ask(Window owner)
    {
        var dialog = new SignDialog { Owner = owner };
        if (dialog.ShowDialog() != true || dialog.SelectedEntry is not { } entry) return null;
        Settings.Set("estilo-sello", dialog._style.SelectedIndex == 1 ? "destacado" : "formal");
        var selected = entry.Certificate;
        return new SignOptions(selected, Empty(dialog._reason.Text), Empty(dialog._location.Text),
            dialog._visible.IsChecked == true, dialog._visible.IsChecked == true && dialog._handwriting.IsChecked == true,
            dialog._timestamp.IsChecked == true ? Empty(dialog._timestampUrl.Text) : null,
            dialog._ltv.IsChecked == true,
            dialog._showTaxId.IsChecked == true,
            dialog._style.SelectedIndex == 1 ? StampStyle.Destacado : StampStyle.Formal);
    }

    private static string? Empty(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

public sealed record ExportImagesOptions(int Dpi, bool Jpeg, bool OnlySelected);

public sealed class ExportImagesDialog : SmallDialog
{
    private readonly ComboBox _format = new() { Width = 160 };
    private readonly ComboBox _dpi = new() { Width = 160 };
    private readonly RadioButton _all = new() { Content = "Todas las páginas", IsChecked = true, Margin = new Thickness(0, 4, 0, 0) };
    private readonly RadioButton _selected = new() { Margin = new Thickness(0, 4, 0, 0) };

    private ExportImagesDialog(int pageCount, int selectedCount) : base("Exportar páginas como imágenes")
    {
        Body.Children.Add(Label("Formato:", 0));
        _format.Items.Add("PNG (sin pérdida)");
        _format.Items.Add("JPG (más ligero)");
        _format.SelectedIndex = 0;
        Body.Children.Add(_format);
        Body.Children.Add(Label("Resolución:"));
        foreach (var d in new[] { "96 ppp (pantalla)", "150 ppp (correo)", "200 ppp", "300 ppp (impresión)" }) _dpi.Items.Add(d);
        _dpi.SelectedIndex = 1;
        Body.Children.Add(_dpi);
        Body.Children.Add(Label("Páginas:"));
        _all.Content = $"Todas las páginas ({pageCount})";
        _selected.Content = $"Solo las seleccionadas en las miniaturas ({selectedCount})";
        _selected.IsEnabled = selectedCount > 0;
        _selected.IsChecked = selectedCount > 1;
        Body.Children.Add(_all);
        Body.Children.Add(_selected);
        AddButton("Exportar…", isDefault: true).Click += (_, _) => DialogResult = true;
        AddButton("Cancelar", isCancel: true);
    }

    public static ExportImagesOptions? Ask(Window owner, int pageCount, int selectedCount)
    {
        var dialog = new ExportImagesDialog(pageCount, selectedCount) { Owner = owner };
        if (dialog.ShowDialog() != true) return null;
        int dpi = dialog._dpi.SelectedIndex switch { 0 => 96, 2 => 200, 3 => 300, _ => 150 };
        return new ExportImagesOptions(dpi, dialog._format.SelectedIndex == 1, dialog._selected.IsChecked == true);
    }
}

/// <summary>Lista de firmas de un documento con su estado.</summary>
public sealed class SignaturesWindow : SmallDialog
{
    private SignaturesWindow(IReadOnlyList<SignatureCheck> checks, LtvSummary? ltv) : base("Firmas del documento")
    {
        if (checks.Count == 0)
            Body.Children.Add(Label("Este documento no tiene firmas digitales.", 0));
        else
            Body.Children.Add(Label(ltv is null
                ? "Sin información de validación a largo plazo (LTV)."
                : $"Validación a largo plazo (LTV) incluida: {ltv.Certificates} certificados y {ltv.Crls} listas de revocación.", 0));

        int index = 0;
        foreach (var check in checks)
        {
            index++;
            bool ok = check.IntegrityOk;
            // Como Acrobat: verde solo si el documento está intacto Y el certificado es de confianza en este equipo;
            // amarillo («validez desconocida») si está intacto pero falta la cadena del certificado; rojo si se modificó
            bool unknown = ok && !check.CertificateTrusted;
            var card = new Border
            {
                BorderBrush = !ok ? Brushes.Firebrick : unknown ? Brushes.DarkGoldenrod : Brushes.SeaGreen,
                BorderThickness = new Thickness(0, 0, 0, 0),
                Background = !ok ? new SolidColorBrush(Color.FromRgb(252, 235, 235))
                    : unknown ? new SolidColorBrush(Color.FromRgb(253, 246, 222)) : new SolidColorBrush(Color.FromRgb(234, 246, 238)),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 8),
                MinWidth = 460,
                MaxWidth = 600
            };
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = $"{(!ok ? "✖" : unknown ? "⚠" : "✔")}  Firma {index}: {check.Signer}" +
                       (!ok ? "  (no válida)" : unknown ? "  (íntegra, validez del certificado desconocida)" : "  (válida)"),
                FontWeight = FontWeights.SemiBold,
                FontSize = 14
            });
            void Line(string text) => panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            if (check.Issuer is not null) Line("Emisor del certificado: " + check.Issuer);
            if (check.SigningTime is { } time) Line("Fecha: " + time.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss"));
            if (!string.IsNullOrWhiteSpace(check.Reason)) Line("Motivo: " + check.Reason);
            if (check.TimestampTime is { } ts)
                Line((check.TimestampValid == true ? "Sello de tiempo válido: " : "Sello de tiempo NO válido: ") +
                     ts.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss") +
                     (check.TimestampAuthority is { } tsa ? $" ({tsa})" : ""));
            else
                Line("Sin sello de tiempo (la fecha la indica el propio firmante).");
            Line(ok ? "El contenido firmado no se ha modificado." : "La firma NO es válida.");
            if (ok && !check.CoversWholeDocument)
                Line("Después de esta firma se añadió algo al archivo: otra firma, datos de validación (LTV) o cambios. " +
                     "Las firmas posteriores y el LTV son normales.");
            Line(check.CertificateTrusted
                ? "Certificado de confianza en este equipo."
                : "El certificado no es de confianza en este equipo (o falta su cadena). No se ha comprobado la revocación.");
            if (!string.IsNullOrWhiteSpace(check.Problem)) Line("Detalle: " + check.Problem);
            card.Child = panel;
            Body.Children.Add(card);
        }

        AddButton("Cerrar", isDefault: true, isCancel: true).Click += (_, _) => Close();
    }

    public static void Show(Window owner, IReadOnlyList<SignatureCheck> checks, LtvSummary? ltv = null) =>
        new SignaturesWindow(checks, ltv) { Owner = owner }.ShowDialog();
}

/// <summary>Firmar → Certificados del equipo: todos los certificados encontrados, de qué tipo son y si sirven para firmar.</summary>
public sealed class CertificatesWindow : SmallDialog
{
    private readonly ListBox _list = new() { Height = 320, MinWidth = 640 };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 640, Margin = new Thickness(0, 0, 0, 6) };
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 640, Foreground = Brushes.DimGray, Margin = new Thickness(0, 6, 0, 0) };
    private readonly CheckBox _showInvalid = new() { Content = "Ver también los caducados o sin clave privada", Margin = new Thickness(0, 4, 0, 0) };

    private CertificatesWindow() : base("Certificados digitales del equipo")
    {
        Body.Children.Add(_summary);
        Body.Children.Add(_list);
        Body.Children.Add(_showInvalid);
        _showInvalid.Checked += (_, _) => Fill();
        _showInvalid.Unchecked += (_, _) => Fill();
        Body.Children.Add(_details);
        _list.SelectionChanged += (_, _) => ShowDetails();
        var import = AddButton("Importar .pfx / .p12…");
        import.Click += (_, _) =>
        {
            if (SignDialog.ImportInteractive(this) is not null) Fill();
        };
        var refresh = AddButton("Buscar de nuevo");
        refresh.Click += (_, _) => Fill();
        AddButton("Cerrar", isDefault: true, isCancel: true);
        Fill();
    }

    private void Fill()
    {
        var errors = new List<string>();
        var all = CertificateCatalog.LoadAll(errors);
        var entries = SignDialog.Visible(all, _showInvalid.IsChecked == true);
        _list.Items.Clear();
        foreach (var entry in entries) _list.Items.Add(SignDialog.BuildItem(entry, selectableOnlyIfUsable: false));
        int usable = entries.Count(e => e.Usable);
        int hidden = all.Count(e => e.Kind != CertificateKind.Test && !e.Usable);
        _showInvalid.Visibility = hidden > 0 || _showInvalid.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        var byKind = entries.Where(e => e.Usable).GroupBy(e => e.KindLabel).Select(g => $"{g.Count()} {g.Key.ToLowerInvariant()}");
        _summary.Text = usable == 0
            ? "No hay ningún certificado válido para firmar en Windows."
            : $"{usable} {(usable == 1 ? "certificado sirve" : "certificados sirven")} para firmar" +
              $" ({string.Join(", ", byKind)})." +
              " Los del DNIe o de una tarjeta solo aparecen con la tarjeta metida en el lector." +
              (errors.Count > 0 ? "\nAviso: " + string.Join("; ", errors) : "");
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
    }

    private void ShowDetails()
    {
        if (_list.SelectedItem is not ListBoxItem { Tag: CertificateEntry e }) return;
        var c = e.Certificate;
        _details.Text =
            $"Titular: {e.Holder}" + (e.Organization is null ? "" : $"\nEmpresa: {CertificateCatalog.ToTitle(e.Organization)}") +
            $"\nTipo: {e.KindLabel}{(e.Qualified ? " (certificado cualificado)" : "")}" +
            $"\nEmitido por: {e.Issuer}" +
            $"\nVálido del {c.NotBefore:dd/MM/yyyy} al {c.NotAfter:dd/MM/yyyy}" +
            $"\nAlmacén: {(e.StoreLabel == "Usuario" ? "personal de tu usuario" : "del equipo (puede pedir permisos)")}" +
            $"\nClave privada: {(c.HasPrivateKey ? "sí" : "no")}" +
            (e.Usable ? "\nEstado: válido para firmar" : "\nEstado: " + e.Problem);
    }

    public static void ShowFor(Window owner) => new CertificatesWindow { Owner = owner }.ShowDialog();
}

// =====================================================================
//  Orden de los PDF al combinar
// =====================================================================

public sealed class MergeOrderDialog : SmallDialog
{
    private readonly ListBox _list = new() { Height = 220, MinWidth = 460 };

    private MergeOrderDialog(IEnumerable<string> files, string? warning) : base("Combinar PDF")
    {
        Body.Children.Add(Label("Orden en el que se unirán (el de arriba va primero). Elige uno y muévelo con las flechas.", 0));
        foreach (string file in files) _list.Items.Add(new ListBoxItem { Content = System.IO.Path.GetFileName(file), Tag = file, ToolTip = file });
        _list.SelectedIndex = 0;
        var row = new DockPanel();
        var arrows = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
        var up = new Button { Content = "▲ Subir", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 0, 6) };
        var down = new Button { Content = "▼ Bajar", Padding = new Thickness(8, 2, 8, 2) };
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        arrows.Children.Add(up);
        arrows.Children.Add(down);
        DockPanel.SetDock(arrows, Dock.Right);
        row.Children.Add(arrows);
        row.Children.Add(_list);
        Body.Children.Add(row);
        if (warning is not null)
            Body.Children.Add(new TextBlock
            {
                Text = warning, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, Margin = new Thickness(0, 10, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x5A, 0x00))
            });
        var ok = AddButton("Combinar", isDefault: true);
        ok.Click += (_, _) => DialogResult = true;
        AddButton("Cancelar", isCancel: true);
    }

    private void Move(int delta)
    {
        int i = _list.SelectedIndex, j = i + delta;
        if (i < 0 || j < 0 || j >= _list.Items.Count) return;
        var item = _list.Items[i];
        _list.Items.RemoveAt(i);
        _list.Items.Insert(j, item);
        _list.SelectedIndex = j;
    }

    /// <summary>Los archivos en el orden elegido, o null si se cancela.</summary>
    public static List<string>? Ask(Window owner, IEnumerable<string> files, string? warning)
    {
        var dialog = new MergeOrderDialog(files, warning) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog._list.Items.Cast<ListBoxItem>().Select(i => (string)i.Tag).ToList() : null;
    }
}

