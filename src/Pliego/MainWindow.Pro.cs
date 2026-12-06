using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Win32;
using Pliego.Pdf;

namespace Pliego;

/// <summary>
/// Herramientas como las de Acrobat Pro: reconocer texto (OCR), tachar datos de forma definitiva, proteger con
/// contraseña, comparar dos PDF y exportar a Word.
/// </summary>
public partial class MainWindow
{
    // ------------------------------------------------------------------ tachar de forma definitiva

    private void Redact_Click(object sender, RoutedEventArgs e) =>
        StartTool(ClickMode.Redact,
            "Tachar datos: arrastra sobre lo que quieras eliminar. Se borra de verdad (no se podrá copiar ni recuperar del PDF). Ctrl+Z para deshacer antes de guardar. Esc para terminar.");

    private void ApplyRedaction(PageItem page, Rect area)
    {
        if (_doc is null) return;
        PushUndo();
        Guard("No se pudo tachar la zona.", () =>
        {
            var result = _doc.Redact(page.Index, area);
            RefreshPage(page.Index);
            var parts = new List<string>();
            if (result.Characters > 0) parts.Add($"{result.Characters} letras");
            if (result.Images > 0) parts.Add($"{result.Images} imagen(es)");
            if (result.Drawings > 0) parts.Add($"{result.Drawings} dibujo(s)");
            if (result.Annotations > 0) parts.Add($"{result.Annotations} comentario(s) o campo(s)");
            SetStatus(parts.Count == 0
                ? "Zona tapada (no había texto debajo). Sigue arrastrando para tachar más, o Esc."
                : $"Eliminado del PDF: {string.Join(", ", parts)}. Guarda para que quede así. Ctrl+Z para deshacer.");
        });
    }

    // ------------------------------------------------------------------ OCR

    private async void Ocr_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        var engine = OcrService.CreateEngine();
        if (engine is null)
        {
            MessageBox.Show(this, "Este Windows no tiene instalado el reconocimiento de texto.\n\n" +
                                  "Configuración → Hora e idioma → Idioma y región → Español → Opciones de idioma → instala «Reconocimiento óptico de caracteres».",
                "Reconocer texto (OCR)", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var pending = _pages.Where(p => _doc.GetPageText(p.Index).Trim().Length < 20).ToList();
        if (pending.Count == 0)
        {
            SetStatus("Todas las páginas tienen ya texto: no hace falta reconocerlo.");
            return;
        }
        PushUndo();
        int words = 0, done = 0;
        var unreadable = new List<int>();
        try
        {
            IsEnabled = false;
            foreach (var page in pending)
            {
                SetStatus($"Reconociendo texto… página {page.Index + 1} ({++done} de {pending.Count})");
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                var image = _doc.RenderPageAtDpi(page.Index, OcrService.DpiFor(new Size(page.WidthPt, page.HeightPt)));
                if (image is null) continue;
                var found = await OcrService.RecognizeAsync(engine, image);
                if (found.Count > 0 && OcrService.Quality(found) < 0.4)
                {
                    // casi todo es basura (página muy borrosa, dibujos…): mejor no guardar una capa de texto falsa
                    unreadable.Add(page.Index + 1);
                    continue;
                }
                words += _doc.AddInvisibleText(page.Index, found);
                RefreshPage(page.Index);
            }
            string skipped = unreadable.Count == 0 ? ""
                : $" No se pudo leer bien la página {string.Join(", ", unreadable)} (imagen poco nítida o sin texto): no se le ha añadido texto.";
            SetStatus((words > 0
                ? $"Texto reconocido: {words} palabras en {pending.Count - unreadable.Count} página(s). Ya se puede buscar (Ctrl+F), seleccionar y copiar. Guarda para conservarlo."
                : "No se ha encontrado texto legible en las páginas escaneadas.") + skipped);
            if (words == 0) DropLastUndo();
        }
        catch (Exception ex)
        {
            ShowError("No se pudo reconocer el texto.", ex);
        }
        finally
        {
            IsEnabled = true;
            Viewer.Focus(); // al desactivar la ventana se pierde el foco del teclado (Ctrl+F, atajos…)
        }
    }

    // ------------------------------------------------------------------ contraseña

    private void Protect_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null || !CheckAllowed(DocAction.Modify)) return;
        if (_doc.SignatureCount > 0 &&
            MessageBox.Show(this, "Este PDF está firmado. Al ponerle contraseña se reescribe y las firmas dejarán de ser válidas.\n\n¿Continuar con una copia protegida?",
                "Proteger con contraseña", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        var options = PasswordDialog.Ask(this);
        if (options is null) return;
        string baseName = Path.GetFileNameWithoutExtension(_doc.FilePath ?? "documento");
        var save = new SaveFileDialog
        {
            Filter = PdfFilter, Title = "Guardar la copia protegida", FileName = baseName + "_protegido.pdf",
            InitialDirectory = Path.GetDirectoryName(_doc.FilePath ?? "") ?? ""
        };
        if (save.ShowDialog(this) != true) return;
        Guard("No se pudo proteger el PDF.", () =>
        {
            byte[] encrypted = PdfEncryptor.Encrypt(_doc.SaveToBytesWithoutSecurity(), options.Value.Open, options.Value.Owner, options.Value.Permissions);
            File.WriteAllBytes(save.FileName, encrypted);
            SetStatus($"Copia protegida guardada: {save.FileName}. Pedirá la contraseña al abrirla (en Pliego, Acrobat, Edge…).");
        });
    }

    // ------------------------------------------------------------------ Word

    private async void ExportWord_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null || !CheckAllowed(DocAction.Copy)) return;
        string baseName = Path.GetFileNameWithoutExtension(_doc.FilePath ?? "documento");
        var save = new SaveFileDialog
        {
            Filter = "Documento de Word (*.docx)|*.docx", Title = "Exportar a Word", FileName = baseName + ".docx",
            InitialDirectory = Path.GetDirectoryName(_doc.FilePath ?? "") ?? ""
        };
        if (save.ShowDialog(this) != true) return;
        string temp = Path.Combine(Path.GetTempPath(), "pliego-word-" + Guid.NewGuid().ToString("N")[..8] + ".pdf");
        try
        {
            IsEnabled = false;
            SetStatus(WordExporter.WordInstalled ? "Convirtiendo a Word con Microsoft Word…" : "Creando el documento de Word…");
            File.WriteAllBytes(temp, _doc.SaveToBytesWithoutSecurity());
            var texts = _pages.Select(p => _doc.GetPageText(p.Index)).ToList();
            string how = await WordExporter.ExportAsync(temp, texts, save.FileName, TimeSpan.FromMinutes(3));
            SetStatus(how == "Word"
                ? $"Exportado a Word con Microsoft Word: {save.FileName}"
                : WordExporter.WordInstalled
                    ? $"Exportado a Word con el texto de cada página (Microsoft Word no pudo convertir este PDF): {save.FileName}"
                    : $"Exportado a Word (solo el texto, porque este equipo no tiene Microsoft Word): {save.FileName}");
        }
        catch (Exception ex)
        {
            ShowError("No se pudo exportar a Word.", ex);
        }
        finally
        {
            IsEnabled = true;
            Viewer.Focus(); // al desactivar la ventana se pierde el foco del teclado (Ctrl+F, atajos…)
            try { File.Delete(temp); } catch (Exception) { /* no importa */ }
        }
    }

    // ------------------------------------------------------------------ comparar

    private void Compare_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        var open = new OpenFileDialog { Filter = PdfFilter, Title = "PDF con el que comparar" };
        if (open.ShowDialog(this) != true) return;
        Guard("No se pudieron comparar los documentos.", () =>
        {
            using var other = PdfDocument.Open(open.FileName);
            int pages = Math.Max(_pages.Count, other.PageCount);
            var report = new List<(int Page, List<(TextDiff.Kind Kind, string Text)> Diff)>();
            for (int i = 0; i < pages; i++)
            {
                string a = i < _pages.Count ? _doc.GetPageText(i) : "";
                string b = i < other.PageCount ? other.GetPageText(i) : "";
                var diff = TextDiff.Words(a, b);
                if (diff.Any(d => d.Kind != TextDiff.Kind.Same)) report.Add((i + 1, diff));
            }
            CompareWindow.Show(this, Path.GetFileName(_doc.FilePath ?? "Actual"), Path.GetFileName(open.FileName), report, pages);
        });
    }
}

/// <summary>Ventana para elegir las contraseñas y qué se permite.</summary>
internal static class PasswordDialog
{
    public static (string Open, string? Owner, PdfPermissions Permissions)? Ask(Window owner)
    {
        var open1 = new PasswordBox { Margin = new Thickness(0, 2, 0, 8) };
        var open2 = new PasswordBox { Margin = new Thickness(0, 2, 0, 8) };
        var ownerBox = new PasswordBox { Margin = new Thickness(0, 2, 0, 8) };
        var print = new CheckBox { Content = "Permitir imprimir", IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
        var copy = new CheckBox { Content = "Permitir copiar el texto", IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
        var edit = new CheckBox { Content = "Permitir modificar el documento", IsChecked = false, Margin = new Thickness(0, 2, 0, 2) };
        var fill = new CheckBox { Content = "Permitir rellenar formularios y añadir comentarios", IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
        var error = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        var ok = new Button { Content = "Proteger", Width = 100, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancelar", Width = 100, IsCancel = true };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "Contraseña para abrir el PDF (mínimo 6 caracteres):" });
        panel.Children.Add(open1);
        panel.Children.Add(new TextBlock { Text = "Repítela:" });
        panel.Children.Add(open2);
        panel.Children.Add(new TextBlock { Text = "Contraseña de propietario (opcional, para cambiar los permisos):" });
        panel.Children.Add(ownerBox);
        panel.Children.Add(print);
        panel.Children.Add(copy);
        panel.Children.Add(edit);
        panel.Children.Add(fill);
        panel.Children.Add(new TextBlock
        {
            Text = "Cifrado AES de 256 bits. Si olvidas la contraseña no hay forma de recuperar el contenido. Se guarda como copia: el original no cambia.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, FontSize = 11.5, Margin = new Thickness(0, 10, 0, 0)
        });
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        var window = new Window
        {
            Title = "Proteger con contraseña", Content = panel, Owner = owner, Width = 430, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false
        };
        ok.Click += (_, _) =>
        {
            if (open1.Password.Length < 6) error.Text = "La contraseña debe tener al menos 6 caracteres.";
            else if (open1.Password != open2.Password) error.Text = "Las dos contraseñas no coinciden.";
            else if (ownerBox.Password.Length > 0 && ownerBox.Password == open1.Password) error.Text = "La de propietario debe ser distinta de la de apertura.";
            else window.DialogResult = true;
        };
        window.Loaded += (_, _) => open1.Focus();
        if (window.ShowDialog() != true) return null;
        return (open1.Password, ownerBox.Password.Length > 0 ? ownerBox.Password : null,
            new PdfPermissions(Print: print.IsChecked == true, Copy: copy.IsChecked == true, Edit: edit.IsChecked == true,
                Comment: fill.IsChecked == true, FillForms: fill.IsChecked == true));
    }
}

/// <summary>Resultado de comparar dos PDF: por página, lo quitado en rojo tachado y lo añadido en verde.</summary>
internal static class CompareWindow
{
    public static void Show(Window owner, string first, string second, List<(int Page, List<(TextDiff.Kind Kind, string Text)> Diff)> report, int pages)
    {
        var document = new FlowDocument { FontFamily = new FontFamily("Segoe UI"), FontSize = 13, PagePadding = new Thickness(18) };
        document.Blocks.Add(new Paragraph(new Run(report.Count == 0
            ? $"No hay diferencias de texto entre «{first}» y «{second}» ({pages} páginas)."
            : $"Diferencias de texto entre «{first}» (antes) y «{second}» (después): {report.Count} de {pages} páginas cambian."))
        { FontWeight = FontWeights.SemiBold });
        if (report.Count > 0)
        {
            var legend = new Paragraph { Foreground = Brushes.DimGray };
            legend.Inlines.Add(new Run("Leyenda: "));
            legend.Inlines.Add(new Run("quitado") { Foreground = Brushes.Firebrick, TextDecorations = TextDecorations.Strikethrough });
            legend.Inlines.Add(new Run("  ·  "));
            legend.Inlines.Add(new Run("añadido") { Foreground = Brushes.ForestGreen, Background = new SolidColorBrush(Color.FromRgb(0xE3, 0xF6, 0xE3)) });
            document.Blocks.Add(legend);
        }
        foreach (var (page, diff) in report)
        {
            document.Blocks.Add(new Paragraph(new Run($"Página {page}")) { FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 14, 0, 4) });
            var paragraph = new Paragraph();
            // Se enseñan los cambios con un poco de contexto alrededor
            for (int i = 0; i < diff.Count; i++)
            {
                var (kind, text) = diff[i];
                bool near = kind != TextDiff.Kind.Same ||
                            Enumerable.Range(Math.Max(0, i - 6), Math.Min(diff.Count, i + 7) - Math.Max(0, i - 6)).Any(j => diff[j].Kind != TextDiff.Kind.Same);
                if (!near)
                {
                    if (paragraph.Inlines.LastInline is not Run { Text: " … " }) paragraph.Inlines.Add(new Run(" … ") { Foreground = Brushes.Gray });
                    continue;
                }
                var run = new Run(text + " ");
                if (kind == TextDiff.Kind.Removed)
                {
                    run.Foreground = Brushes.Firebrick;
                    run.TextDecorations = TextDecorations.Strikethrough;
                }
                else if (kind == TextDiff.Kind.Added)
                {
                    run.Foreground = Brushes.ForestGreen;
                    run.Background = new SolidColorBrush(Color.FromRgb(0xE3, 0xF6, 0xE3));
                }
                paragraph.Inlines.Add(run);
            }
            document.Blocks.Add(paragraph);
        }
        new Window
        {
            Title = "Comparar documentos", Owner = owner, Width = 820, Height = 640, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new FlowDocumentScrollViewer { Document = document }
        }.Show();
    }
}
