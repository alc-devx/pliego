using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;

namespace Pliego;

/// <summary>Crear un PDF desde Word, Excel o PowerPoint (botón, menú Archivo o arrastrando el archivo).</summary>
public partial class MainWindow
{
    private bool _converting;

    private void OfficeToPdf_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = OfficeConverter.FileFilter,
            Title = "Elige un documento de Word, Excel o PowerPoint para convertirlo a PDF"
        };
        if (dialog.ShowDialog(this) == true) _ = ConvertOfficeAsync(dialog.FileName);
    }

    /// <summary>Convierte y abre el PDF resultante (se guarda junto al original con el mismo nombre).</summary>
    private async Task ConvertOfficeAsync(string input, bool retried = false)
    {
        if (_converting) return;
        if (OfficeConverter.AvailableEngine() is not { } engine)
        {
            MessageBox.Show(this,
                "Para convertir documentos de Word, Excel o PowerPoint a PDF hace falta tener instalado Microsoft Office " +
                "o LibreOffice (gratuito, libreoffice.org).",
                "Crear PDF", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!retried && !ConfirmDiscard()) return;
        string output = OfficeConverter.OutputPathFor(input);
        _converting = true;
        try
        {
            SetStatus($"Convirtiendo «{Path.GetFileName(input)}» a PDF con {engine}… (puede tardar unos segundos)");
            Mouse.OverrideCursor = Cursors.AppStarting;
            await OfficeConverter.ConvertAsync(input, output, TimeSpan.FromMinutes(3));
            Mouse.OverrideCursor = null;
            OpenFile(output);
            bool excel = OfficeConverter.ExcelExtensions.Contains(Path.GetExtension(input).ToLowerInvariant());
            SetStatus($"PDF creado: {output}" + (excel ? " — cada hoja de Excel se ha ajustado al ancho de la página para que no se corten las columnas." : ""));
        }
        catch (Exception ex)
        {
            Mouse.OverrideCursor = null;
            var error = ex is AggregateException { InnerException: { } inner } ? inner : ex;
            bool printer = error.Message.Contains("impresora", StringComparison.OrdinalIgnoreCase);
            if (printer && !retried && MessageBox.Show(this,
                    "Office necesita el servicio de impresión de Windows para calcular las páginas, y está desactivado en este equipo.\n\n" +
                    "¿Lo activo ahora? Windows te pedirá permiso de administrador. Después se vuelve a intentar.",
                    "Crear PDF", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes &&
                await PrintWindow.StartPrintServiceAsync())
            {
                _converting = false;
                await ConvertOfficeAsync(input, retried: true);
                return;
            }
            ShowError("No se pudo crear el PDF.", error);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _converting = false;
        }
    }
}
