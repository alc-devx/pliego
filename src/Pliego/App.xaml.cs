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

        if (e.Args.Length >= 3 && e.Args[0] == "--probar-combinar")
        {
            Shutdown(MergeProbe.Run(e.Args[1], e.Args.Skip(2).ToList()));
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            if (args.Exception is ActionNotAllowedException)
            {
                args.Handled = true; // un PDF protegido que no permite esto: ya se dijo en la barra de estado
                return;
            }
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

        string? file = e.Args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        // Ese PDF ya está abierto en otra ventana: se trae al frente y no se abre otra copia
        if (file is not null && File.Exists(file) && Pliego.MainWindow.ActivateIfOpenElsewhere(file))
        {
            Shutdown(0);
            return;
        }
        var window = new MainWindow(file);
        MainWindow = window;
        window.Show();
    }
}
