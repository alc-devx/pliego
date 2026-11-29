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
        // Al volver de la configuración de Windows se comprueba otra vez si ya es el predeterminado
        Activated += (_, _) =>
        {
            RefreshShellMenu();
            if (ShellIntegration.IsDefaultPdfApp()) DefaultBanner.Visibility = Visibility.Collapsed;
        };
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
        try
        {
            ShellIntegration.RegisterOpenWith();
            ShellIntegration.OpenDefaultAppsSettings();
            SetStatus("En la configuración de Windows, pulsa «Establecer como predeterminado» (o elige Pliego para «.pdf»).");
        }
        catch (Exception ex)
        {
            ShowError("No se pudo abrir la configuración.", ex);
        }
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
                      "sin ella el Explorador solo enseña una miniatura pequeña y borrosa.\n\n" +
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
        try
        {
            if (ShellIntegration.IsDefaultPdfApp())
            {
                MessageBox.Show(this, "Pliego ya es el programa predeterminado: los PDF se abren con Pliego al hacer doble clic.\n\n" +
                                      "Para cambiarlo, ve a Configuración → Aplicaciones → Aplicaciones predeterminadas.",
                    "Abrir los PDF con Pliego", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            ShellIntegration.RegisterOpenWith();
            MessageBox.Show(this,
                "Se abrirá la configuración de Windows con Pliego. Pulsa «Establecer como predeterminado» arriba " +
                "(en Windows 10: busca «.pdf» y elige Pliego).\n\n" +
                "Windows no permite que un programa se ponga solo como predeterminado: lo tienes que confirmar tú.",
                "Abrir los PDF con Pliego", MessageBoxButton.OK, MessageBoxImage.Information);
            ShellIntegration.OpenDefaultAppsSettings();
        }
        catch (Exception ex)
        {
            ShowError("No se pudo abrir la configuración.", ex);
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
