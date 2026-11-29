using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Pliego.Preview;

/// <summary>
/// Vista previa de PDF para el panel de vista previa del Explorador (Alt+P).
/// El Explorador la crea en prevhost.exe y le pasa el archivo como IStream.
/// </summary>
[ComVisible(true)]
[Guid(Clsid)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class PdfPreviewHandler : IPreviewHandler, IInitializeWithStream, IInitializeWithFile, IObjectWithSite, IOleWindow
{
    public const string Clsid = "ec86a08a-62ac-4cfb-9c5b-4d9568b3846c";

    private byte[]? _data;
    private IntPtr _parent;
    private RECT _rect;
    private PreviewControl? _control;
    private Pdfium.Document? _document;
    private object? _site;

    [DllImport("user32.dll")] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] private static extern IntPtr GetFocus();

    public void Initialize(IStream stream, uint grfMode)
    {
        try
        {
            _data = ComStreams.ReadAll(stream);
        }
        finally
        {
            Marshal.ReleaseComObject(stream);
        }
    }

    public void Initialize(string filePath, uint grfMode) => _data = File.ReadAllBytes(filePath);

    public void SetWindow(IntPtr hwnd, ref RECT rect)
    {
        _parent = hwnd;
        _rect = rect;
        if (_control is not null)
        {
            SetParent(_control.Handle, _parent);
            ApplyBounds();
        }
    }

    public void SetRect(ref RECT rect)
    {
        _rect = rect;
        ApplyBounds();
    }

    private void ApplyBounds()
    {
        if (_control is null) return;
        _control.SetBounds(_rect.Left, _rect.Top, Math.Max(1, _rect.Width), Math.Max(1, _rect.Height));
    }

    public void DoPreview()
    {
        _control ??= new PreviewControl();
        _ = _control.Handle; // crea la ventana
        SetParent(_control.Handle, _parent);
        ApplyBounds();
        try
        {
            if (_data is null || _data.Length == 0) throw new InvalidDataException("El archivo está vacío.");
            _document = new Pdfium.Document(_data);
            _control.ShowDocument(_document);
        }
        catch (Exception ex)
        {
            _control.ShowMessage("Pliego no puede mostrar la vista previa.\n" + ex.Message);
        }
        _control.Visible = true;
    }

    public void Unload()
    {
        _control?.Dispose();
        _control = null;
        _document?.Dispose();
        _document = null;
        _data = null;
    }

    public void SetFocus() => _control?.Focus();

    public void QueryFocus(out IntPtr phwnd) => phwnd = GetFocus();

    public int TranslateAccelerator(ref MSG pmsg) => 1; // S_FALSE: que lo trate el Explorador

    public void SetSite(object? site) => _site = site;

    public void GetSite(ref Guid riid, out object? site) => site = _site;

    public void GetWindow(out IntPtr phwnd) => phwnd = _control?.Handle ?? IntPtr.Zero;

    public void ContextSensitiveHelp(bool enterMode) => throw new NotImplementedException();
}
