using System.Windows;
using Pliego.Diagnostics;

namespace Pliego;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Modo autoprueba: Pliego.exe --selftest <carpeta>
        if (e.Args.Length >= 2 && e.Args[0] == "--selftest")
        {
            int code = SelfTest.Run(e.Args[1]);
            Shutdown(code);
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Logger.Error(args.Exception, "Error no controlado");
            MessageBox.Show($"Se produjo un error inesperado:\n\n{args.Exception.Message}\n\nSe ha guardado en el registro:\n{Logger.LogPath}",
                "Pliego", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Logger.Error(args.ExceptionObject as Exception, "Error fatal");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Logger.Error(args.Exception, "Tarea no observada");
            args.SetObserved();
        };

        var window = new MainWindow(e.Args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)));
        MainWindow = window;
        window.Show();
    }
}
