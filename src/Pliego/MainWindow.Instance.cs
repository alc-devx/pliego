using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;

namespace Pliego;

/// <summary>
/// Un mismo PDF abierto una sola vez: si ya está abierto en otra ventana de Pliego, se trae esa ventana al frente en
/// lugar de abrir otra copia (con dos copias, guardar en una borraría los cambios de la otra).
/// Cada ventana anuncia el archivo que tiene abierto con un evento de Windows con nombre; quien quiera abrirlo otra vez
/// lo activa y la ventana que lo tiene se pone delante.
/// </summary>
public partial class MainWindow
{
    private EventWaitHandle? _openSignal;
    private RegisteredWaitHandle? _openWait;
    private string? _openSignalPath;

    private static string SignalName(string path)
    {
        string key = Path.GetFullPath(path).TrimEnd('\\').ToUpperInvariant();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32];
        return @"Local\Pliego.Abierto." + hash;
    }

    /// <summary>
    /// Si otra ventana de Pliego tiene ya este archivo abierto, la trae al frente y devuelve true.
    /// </summary>
    public static bool ActivateIfOpenElsewhere(string path, string? ownPath = null)
    {
        try
        {
            if (ownPath is not null && string.Equals(Path.GetFullPath(ownPath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                return false;
            if (!EventWaitHandle.TryOpenExisting(SignalName(path), out var other)) return false;
            using (other)
            {
                AllowSetForegroundWindow(-1); // ASFW_ANY: la otra ventana puede ponerse delante
                other.Set();
            }
            return true;
        }
        catch (Exception ex)
        {
            Logger.Info($"No se pudo comprobar si el PDF ya está abierto: {ex.Message}");
            return false;
        }
    }

    /// <summary>Anuncia el archivo abierto en esta ventana (o deja de anunciarlo si se cierra o cambia).</summary>
    private void SyncOpenSignal()
    {
        string? path = _doc?.FilePath;
        if (string.Equals(path, _openSignalPath, StringComparison.OrdinalIgnoreCase)) return;
        ReleaseOpenSignal();
        if (path is null) return;
        try
        {
            _openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, SignalName(path), out bool createdNew);
            if (!createdNew)
            {
                // otra ventana ya lo anuncia (se abrió aquí de todos modos, por ejemplo con «Guardar como»): no se le quita
                _openSignal.Dispose();
                _openSignal = null;
                return;
            }
            _openSignalPath = path;
            _openWait = ThreadPool.RegisterWaitForSingleObject(_openSignal, (_, _) =>
                Dispatcher.BeginInvoke(BringToFront), null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch (Exception ex)
        {
            Logger.Info($"No se pudo anunciar el PDF abierto: {ex.Message}");
            ReleaseOpenSignal();
        }
    }

    private void ReleaseOpenSignal()
    {
        _openWait?.Unregister(null);
        _openWait = null;
        _openSignal?.Dispose();
        _openSignal = null;
        _openSignalPath = null;
    }

    private void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        Topmost = true;  // Windows a veces solo hace parpadear el botón de la barra de tareas
        Topmost = false;
        Focus();
        SetStatus($"«{_doc?.DisplayName}» ya estaba abierto en esta ventana.");
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
