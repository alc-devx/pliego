using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Pliego.Preview;

/// <summary>
/// Vista previa de PDF para el panel de vista previa del Explorador (Alt+P).
/// El Explorador la crea en prevhost.exe y le pasa el archivo como IStream.
///
/// El Explorador espera a cada llamada: todo aquí es rápido y ningún error sale de aquí.
/// La ventana es nativa de Windows (sin WinForms, sin GDI+ y sin hilos de fondo).
/// </summary>
[ComVisible(true)]
[Guid(Clsid)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class PdfPreviewHandler : IPreviewHandler, IInitializeWithStream, IInitializeWithFile, IObjectWithSite, IOleWindow
{
    public const string Clsid = "ec86a08a-62ac-4cfb-9c5b-4d9568b3846c";

    private byte[]? _data;
    private string? _error;
    private IntPtr _parent;
    private RECT _rect;
    private PreviewWindow? _window;
    private object? _site;

    public void Initialize(IStream stream, uint grfMode)
    {
        try
        {
            _data = ComStreams.ReadAll(stream);
        }
        catch (Exception ex)
        {
            _error = ex.Message;
            PreviewLog.Write("Initialize: error " + ex.Message);
        }
        finally
        {
            try
            {
                Marshal.ReleaseComObject(stream);
            }
            catch (Exception)
            {
                // nada
            }
        }
    }

    public void Initialize(string filePath, uint grfMode)
    {
        try
        {
            _data = File.ReadAllBytes(filePath);
        }
        catch (Exception ex)
        {
            _error = ex.Message;
        }
    }

    public void SetWindow(IntPtr hwnd, ref RECT rect)
    {
        _parent = hwnd;
        _rect = rect;
        var r = rect;
        Safe(() =>
        {
            _window?.SetParentWindow(hwnd);
            _window?.SetBounds(r);
        });
    }

    public void SetRect(ref RECT rect)
    {
        _rect = rect;
        var r = rect;
        Safe(() => _window?.SetBounds(r));
    }

    public void DoPreview()
    {
        Safe(() =>
        {
            if (_window is null)
            {
                _window = new PreviewWindow();
                _window.Create(_parent, _rect);
            }
            if (_error is not null || _data is null || _data.Length == 0)
                _window.ShowMessage("Pliego no puede mostrar la vista previa.\n" + (_error ?? "El archivo está vacío."));
            else
                _window.Load(_data);
        });
    }

    public void Unload()
    {
        Safe(() =>
        {
            _window?.Destroy();
            _window = null;
        });
        _data = null;
    }

    public void SetFocus()
    {
        Safe(() => _window?.Focus());
    }

    public void QueryFocus(out IntPtr phwnd)
    {
        phwnd = Native.GetFocus();
    }

    public int TranslateAccelerator(ref MSG pmsg)
    {
        return 1; // S_FALSE: que lo trate el Explorador
    }

    public void SetSite(object? site)
    {
        _site = site;
    }

    public void GetSite(ref Guid riid, out object? site) => site = _site;

    public void GetWindow(out IntPtr phwnd)
    {
        phwnd = _window?.Handle ?? IntPtr.Zero;
    }

    public void ContextSensitiveHelp(bool enterMode)
    {
    }

    private static void Safe(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            PreviewLog.Write("Error: " + ex);
        }
    }
}
