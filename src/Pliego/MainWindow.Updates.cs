using System.Diagnostics;
using System.Windows;

namespace Pliego;

/// <summary>Aviso de versión nueva (botón verde arriba a la derecha) y Archivo → Buscar actualizaciones.</summary>
public partial class MainWindow
{
    private UpdateChecker.Release? _update;

    private async void CheckUpdatesOnStartup()
    {
        MenuUpdateNotify.IsChecked = UpdateChecker.Enabled;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4)); // que no retrase la apertura
            ShowUpdate(await UpdateChecker.CheckIfDueAsync());
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Comprobar versión nueva");
        }
    }

    private void ShowUpdate(UpdateChecker.Release? release)
    {
        _update = release;
        UpdateButton.Visibility = release is null ? Visibility.Collapsed : Visibility.Visible;
        if (release is not null)
        {
            UpdateButton.Content = $"Nueva versión {release.Version}";
            UpdateButton.ToolTip = $"Hay una versión nueva de Pliego ({release.Version}). Tienes la {UpdateChecker.Current}. Clic para verla.";
        }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        SetStatus("Buscando versiones nuevas…");
        var release = await UpdateChecker.CheckNowAsync();
        ShowUpdate(release);
        if (release is null && UpdateChecker.LastCheckFailed)
        {
            SetStatus("No se pudo comprobar si hay versiones nuevas (sin conexión con GitHub).");
            MessageBox.Show(this, "No se ha podido comprobar si hay una versión nueva: no hay conexión con GitHub " +
                                  "(sin internet, o un proxy o cortafuegos lo impide).\n\n" +
                                  $"Tienes la {UpdateChecker.Current}. Las versiones están en {UpdateChecker.ReleasesPage}",
                "Buscar actualizaciones", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (release is null)
        {
            SetStatus($"Tienes la última versión de Pliego ({UpdateChecker.Current}).");
            MessageBox.Show(this, $"Tienes la última versión de Pliego ({UpdateChecker.Current}).",
                "Buscar actualizaciones", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Update_Click(sender, e);
    }

    private bool _closingForUpdate;

    /// <summary>
    /// Actualizar sin salir de Pliego: descarga el instalador nuevo de GitHub, cierra Pliego y lo instala solo
    /// (Windows pide permiso de administrador una vez). Al terminar, Pliego se vuelve a abrir.
    /// </summary>
    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_update is null) return;
        string notes = UpdateChecker.ShortNotes(_update.Notes);
        var answer = MessageBox.Show(this,
            $"Hay una versión nueva de Pliego: {_update.Version} (tienes la {UpdateChecker.Current}).\n\n" +
            (notes.Length > 0 ? notes + "\n\n" : "") +
            "¿Actualizar ahora? Pliego descargará la versión nueva, se cerrará y se instalará sola " +
            "(Windows pedirá permiso para hacer cambios: pulsa «Sí»). Al terminar se abrirá de nuevo.",
            "Actualizar Pliego", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (answer != MessageBoxResult.Yes) return;
        if (!ConfirmDiscard()) return;

        string? installer = null;
        try
        {
            UpdateButton.IsEnabled = false;
            var progress = new Progress<int>(p => SetStatus($"Descargando la versión nueva de Pliego… {p} %"));
            installer = await UpdateChecker.DownloadInstallerAsync(progress);
        }
        catch (Exception ex)
        {
            ShowError("No se pudo descargar la versión nueva. Puedes descargarla a mano desde " + UpdateChecker.ReleasesPage, ex);
            return;
        }
        finally
        {
            UpdateButton.IsEnabled = true;
        }

        var downloaded = UpdateChecker.InstallerVersion(installer);
        if (downloaded is not null && downloaded <= UpdateChecker.Current)
        {
            ShowUpdate(null);
            Settings.Set("version-nueva", "");
            SetStatus($"Ya tienes la última versión de Pliego ({UpdateChecker.Current}).");
            MessageBox.Show(this, $"Ya tienes la última versión de Pliego ({UpdateChecker.Current}).", "Actualizar Pliego",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(installer, "/actualizar") { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            SetStatus("Actualización cancelada (no se dio permiso en Windows). Puedes repetirla con el botón verde.");
            return;
        }
        catch (Exception ex)
        {
            ShowError("No se pudo iniciar la actualización.", ex);
            return;
        }
        _closingForUpdate = true;
        Close();
    }

    private void UpdateNotify_Click(object sender, RoutedEventArgs e)
    {
        UpdateChecker.Enabled = MenuUpdateNotify.IsChecked;
        if (!UpdateChecker.Enabled) ShowUpdate(null);
        SetStatus(UpdateChecker.Enabled
            ? "Pliego avisará cuando haya una versión nueva (lo mira como mucho una vez al día)."
            : "Pliego no buscará versiones nuevas. Puedes hacerlo a mano en Archivo → Buscar actualizaciones.");
    }
}
