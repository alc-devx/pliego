using System.Windows;
using Pliego.Pdf;

namespace Pliego;

/// <summary>Opciones del menú Archivo: integración con Windows, atajos, acerca de; y botones de la cinta.</summary>
public partial class MainWindow
{
    private void InitShellIntegration()
    {
        ApplyUiScale(Settings.GetDouble("escala", 1));
        ShellIntegration.EnsureRegistered();
        MenuPreview.IsEnabled = ShellIntegration.PreviewAvailable;
        RefreshShellMenu();
        DefaultBanner.Visibility = !ShellIntegration.IsDefaultPdfApp() && Settings.Get("aviso-predeterminado") != "no"
            ? Visibility.Visible
            : Visibility.Collapsed;
        DefaultBannerHint.Text = ShellIntegration.IsWindows11
            ? "Windows te pedirá confirmarlo: pulsa «Establecer como predeterminado»."
            : "Se abrirá la Configuración de Windows y Pliego te dirá qué pulsar.";
        // El instalador (Windows 10) pide que Pliego abra la Configuración de Windows para elegirlo como predeterminado
        if (ShellIntegration.TakeInstallerDefaultRequest() && !ShellIntegration.IsDefaultPdfApp())
        {
            DefaultBanner.Visibility = Visibility.Collapsed;
            ContentRendered += AskDefaultFromInstaller;
        }
        // Al volver de la configuración de Windows se comprueba otra vez si ya es el predeterminado
        Activated += (_, _) =>
        {
            RefreshShellMenu();
            if (ShellIntegration.IsDefaultPdfApp())
            {
                DefaultBanner.Visibility = Visibility.Collapsed;
                if (StatusText.Text.StartsWith("No se cambió el programa", StringComparison.Ordinal) ||
                    StatusText.Text.StartsWith("En la Configuración de Windows", StringComparison.Ordinal))
                    SetStatus("Listo: los PDF ya se abren con Pliego al hacer doble clic.");
            }
        };
    }

    private async void AskDefaultFromInstaller(object? sender, EventArgs e)
    {
        ContentRendered -= AskDefaultFromInstaller;
        await Task.Delay(600); // que la ventana termine de dibujarse antes de la de Windows
        SetStatus("Elige «Pliego» en la ventana de Windows y pulsa «Aceptar» para que los PDF se abran con Pliego.");
        MakeDefaultPdfApp(explainFirst: true);
    }

    /// <summary>Las marcas del menú Integración con Windows reflejan cómo está Windows ahora mismo.</summary>
    private void RefreshShellMenu()
    {
        MenuPreview.IsChecked = ShellIntegration.IsPreviewRegistered();
        bool isDefault = ShellIntegration.IsDefaultPdfApp();
        MenuDefault.IsChecked = isDefault;
        MenuDefault.Header = isDefault
            ? "Pliego abre los PDF (es el predeterminado)"
            : "Abrir los PDF con Pliego (predeterminado)…";
    }

    private void ShellMenu_Opened(object sender, RoutedEventArgs e) => RefreshShellMenu();

    private void DefaultBannerYes_Click(object sender, RoutedEventArgs e)
    {
        DefaultBanner.Visibility = Visibility.Collapsed;
        MakeDefaultPdfApp(explainFirst: true);
    }

    private void DefaultBannerNo_Click(object sender, RoutedEventArgs e)
    {
        DefaultBanner.Visibility = Visibility.Collapsed;
        Settings.Set("aviso-predeterminado", "no");
        SetStatus("Vale. Si cambias de idea: Archivo → Integración con Windows → Abrir los PDF con Pliego.");
    }

    private void ExplorerPreview_Click(object sender, RoutedEventArgs e)
    {
        bool enable = MenuPreview.IsChecked;
        try
        {
            ShellIntegration.SetPreviewEnabled(enable);
            MenuPreview.IsChecked = ShellIntegration.IsPreviewRegistered();
            MessageBox.Show(this, enable
                    ? "Listo. En el Explorador de archivos, activa el panel de vista previa (pestaña Vista → Panel de vista previa, o Alt+P) " +
                      "y selecciona un PDF. Las miniaturas aparecen en las vistas de iconos medianos o grandes.\n\n" +
                      "También se ha activado «Mostrar controladores de vista previa en el panel de vista previa» (Opciones de carpeta → Ver); " +
                      "sin ella el Explorador solo enseña una miniatura pequeña y borrosa. Esa opción es de Windows y también enseña " +
                      "la vista previa de otros archivos (Word, Excel, texto…) con los visores de Windows y Office; si la desactivas aquí, " +
                      "se deja como estaba.\n\n" +
                      "Si el Explorador estaba abierto, ciérralo y ábrelo de nuevo."
                    : "Vista previa desactivada. El Explorador volverá a usar lo que tuviera antes (por ejemplo, Edge o Acrobat).",
                "Vista previa en el Explorador", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MenuPreview.IsChecked = ShellIntegration.IsPreviewRegistered();
            ShowError("No se pudo cambiar la vista previa del Explorador.", ex);
        }
    }

    private void DefaultApp_Click(object sender, RoutedEventArgs e)
    {
        RefreshShellMenu();
        MakeDefaultPdfApp(explainFirst: true);
    }

    /// <summary>
    /// Deja Pliego como programa de los PDF guiando según la versión de Windows:
    /// en Windows 10, Configuración y los pasos que hay que dar allí; en Windows 11, la ficha de Pliego en Configuración.
    /// </summary>
    private void MakeDefaultPdfApp(bool explainFirst)
    {
        const string title = "Abrir los PDF con Pliego";
        try
        {
            if (ShellIntegration.IsDefaultPdfApp())
            {
                MessageBox.Show(this, "Pliego ya es el programa predeterminado: los PDF se abren con Pliego al hacer doble clic.\n\n" +
                                      "Para cambiarlo, ve a Configuración → Aplicaciones → Aplicaciones predeterminadas.",
                    title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (explainFirst && ShellIntegration.IsWindows11)
            {
                // (en Windows 10 los pasos se explican al abrir Configuración)
                string how = "Se abrirá la Configuración de Windows 11 en la ficha de Pliego.\n\n" +
                             "Pulsa el botón «Establecer como predeterminado» de arriba y vuelve aquí.";
                if (MessageBox.Show(this, how + "\n\nWindows no deja que un programa se ponga solo como predeterminado: lo confirmas tú.",
                        title, MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
            }
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var result = ShellIntegration.MakeDefault(hwnd);
            RefreshShellMenu();
            switch (result)
            {
                case ShellIntegration.DefaultAppResult.NowDefault:
                    DefaultBanner.Visibility = Visibility.Collapsed;
                    SetStatus("Listo: los PDF ya se abren con Pliego al hacer doble clic.");
                    MessageBox.Show(this, "Listo. A partir de ahora los PDF se abren con Pliego al hacer doble clic.",
                        title, MessageBoxButton.OK, MessageBoxImage.Information);
                    break;
                case ShellIntegration.DefaultAppResult.Cancelled:
                    SetStatus("No se cambió el programa de los PDF. Puedes repetirlo en Archivo → Integración con Windows.");
                    break;
                case ShellIntegration.DefaultAppResult.OpenedSettings when !ShellIntegration.IsWindows11:
                    MessageBox.Show(this,
                        "Se ha abierto la Configuración de Windows 10. Para terminar:\n\n" +
                        "1. Baja hasta el final y pulsa «Elegir aplicaciones predeterminadas por tipo de archivo».\n" +
                        "2. Busca «.pdf» en la lista (están por orden alfabético).\n" +
                        "3. Pulsa el programa que tiene al lado y elige «Pliego».\n" +
                        "4. Si Windows dice «Antes de cambiar, prueba Microsoft Edge», pulsa «Cambiar de todas formas».",
                        title, MessageBoxButton.OK, MessageBoxImage.Information);
                    break;
                default:
                    SetStatus("En la Configuración de Windows, pulsa «Establecer como predeterminado» y vuelve aquí.");
                    break;
            }
        }
        catch (Exception ex)
        {
            ShowError("No se pudo cambiar el programa de los PDF.", ex);
        }
    }

    private void Shortcuts_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(this,
            "Archivo\n" +
            "  Ctrl+O  Abrir      Ctrl+S  Guardar      Ctrl+Mayús+S  Guardar como\n" +
            "  Ctrl+P  Imprimir   Ctrl+W  Cerrar\n\n" +
            "Edición\n" +
            "  Ctrl+Z / Ctrl+Y  Deshacer / Rehacer\n" +
            "  Doble clic en un texto  Editarlo\n" +
            "  Ctrl+A  Seleccionar todo en la página     Ctrl+clic  Añadir a la selección\n" +
            "  Ctrl+C  Copiar     Ctrl+V  Pegar imagen     Ctrl+D  Duplicar imagen\n" +
            "  Supr  Borrar lo seleccionado     Flechas  Mover (Mayús: más)\n" +
            "  + / −  Agrandar o reducir lo seleccionado\n" +
            "  Esc  Cancelar\n\n" +
            "Ver\n" +
            "  Ctrl++ / Ctrl+-  Zoom     Ctrl+0  Ajustar al ancho     Ctrl+1  Tamaño real\n" +
            "  Ctrl+rueda  Zoom     Ctrl+F  Buscar     F3  Siguiente resultado",
            "Atajos de teclado", MessageBoxButton.OK, MessageBoxImage.None);
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        string version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
        MessageBox.Show(this,
            $"Pliego {version}\n\nVer, editar, organizar y firmar documentos PDF.\n\n" +
            "Usa PDFium (el motor PDF de Chrome, licencia BSD/Apache) y la criptografía de .NET (MIT).",
            "Acerca de Pliego", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void PasteImage_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null || _pages.Count == 0) return;
        if (!Clipboard.ContainsImage())
        {
            SetStatus("No hay ninguna imagen copiada. Copia una (por ejemplo, una captura con Win+Mayús+S) y vuelve a intentarlo.");
            return;
        }
        PasteImage(_pages[_currentPage], 0.5, 0.4);
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        var element = _selection?.Element ?? _lastPageElement;
        if (element is { DataContext: PageItem page }) SelectAllOnPage(page, element);
        else SetStatus("Haz clic primero en la página donde quieras seleccionar.");
    }
}
