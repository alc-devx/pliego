using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Pliego;

/// <summary>
/// Integración con el Explorador de Windows, solo para el usuario actual (HKCU, sin administrador):
/// vista previa de PDF en el panel de vista previa, miniaturas de la primera página y "Abrir con Pliego".
/// </summary>
public static class ShellIntegration
{
    private const string PreviewClsid = "{ec86a08a-62ac-4cfb-9c5b-4d9568b3846c}";
    private const string ThumbnailClsid = "{2871c3f5-4e93-4f9e-b1a7-b829dbbb1f53}";
    private const string PreviewHandlerKey = "{8895b1c6-b41f-4c1c-a562-0d564250836f}";
    private const string ThumbnailHandlerKey = "{e357fccd-a995-4576-b01f-234630154e96}";
    private const string PrevhostAppId = "{6d2b5079-2f0b-48dd-ab7f-97cec514d30b}";
    private const string ProgId = "Pliego.PDF";

    private static string OptOutFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pliego", "sin-vista-previa.txt");

    public static string ComHostPath => Path.Combine(AppContext.BaseDirectory, "preview", "Pliego.Preview.comhost.dll");

    public static bool PreviewAvailable => File.Exists(ComHostPath);

    /// <summary>True si la vista previa está registrada y apunta a esta copia de Pliego.</summary>
    public static bool IsPreviewRegistered()
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\CLSID\{PreviewClsid}\InprocServer32");
        return key?.GetValue(null) is string path && string.Equals(path, ComHostPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Al arrancar: registra (o actualiza la ruta) salvo que el usuario la haya desactivado.</summary>
    public static void EnsureRegistered()
    {
        try
        {
            RegisterOpenWith();
            if (!PreviewAvailable || File.Exists(OptOutFile) || IsPreviewRegistered()) return;
            RegisterPreview();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "No se pudo registrar la integración con el Explorador");
        }
    }

    public static void SetPreviewEnabled(bool enabled)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OptOutFile)!);
        if (enabled)
        {
            if (File.Exists(OptOutFile)) File.Delete(OptOutFile);
            RegisterPreview();
        }
        else
        {
            File.WriteAllText(OptOutFile, "El usuario desactivó la vista previa de PDF de Pliego en el Explorador.");
            UnregisterPreview();
        }
    }

    private static void RegisterPreview()
    {
        string host = ComHostPath;
        if (!File.Exists(host)) throw new FileNotFoundException("No se encuentra el componente de vista previa.", host);

        using (var clsid = Registry.CurrentUser.CreateSubKey($@"Software\Classes\CLSID\{PreviewClsid}"))
        {
            clsid.SetValue(null, "Pliego - vista previa de PDF");
            clsid.SetValue("DisplayName", "Pliego - vista previa de PDF");
            clsid.SetValue("AppID", PrevhostAppId);
            // .NET necesita algo más que el nivel de integridad "bajo" con el que prevhost arranca por defecto
            clsid.SetValue("DisableLowILProcessIsolation", 1, RegistryValueKind.DWord);
            using var server = clsid.CreateSubKey("InprocServer32");
            server.SetValue(null, host);
            server.SetValue("ThreadingModel", "Apartment");
        }
        using (var clsid = Registry.CurrentUser.CreateSubKey($@"Software\Classes\CLSID\{ThumbnailClsid}"))
        {
            clsid.SetValue(null, "Pliego - miniaturas de PDF");
            using var server = clsid.CreateSubKey("InprocServer32");
            server.SetValue(null, host);
            server.SetValue("ThreadingModel", "Apartment");
        }
        foreach (string root in new[] { @"Software\Classes\.pdf", @"Software\Classes\SystemFileAssociations\.pdf" })
        {
            using (var key = Registry.CurrentUser.CreateSubKey($@"{root}\ShellEx\{PreviewHandlerKey}")) key.SetValue(null, PreviewClsid);
            using (var key = Registry.CurrentUser.CreateSubKey($@"{root}\ShellEx\{ThumbnailHandlerKey}")) key.SetValue(null, ThumbnailClsid);
        }
        using (var list = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\PreviewHandlers"))
            list.SetValue(PreviewClsid, "Pliego - vista previa de PDF");
        NotifyShell();
    }

    private static void UnregisterPreview()
    {
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\CLSID\{PreviewClsid}", false);
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\CLSID\{ThumbnailClsid}", false);
        foreach (string root in new[] { @"Software\Classes\.pdf", @"Software\Classes\SystemFileAssociations\.pdf" })
        {
            DeleteIfOurs($@"{root}\ShellEx\{PreviewHandlerKey}", PreviewClsid);
            DeleteIfOurs($@"{root}\ShellEx\{ThumbnailHandlerKey}", ThumbnailClsid);
        }
        using (var list = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\PreviewHandlers", true))
            list?.DeleteValue(PreviewClsid, false);
        NotifyShell();
    }

    private static void DeleteIfOurs(string path, string clsid)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(path))
            if (key?.GetValue(null) is not string value || !string.Equals(value, clsid, StringComparison.OrdinalIgnoreCase))
                return;
        Registry.CurrentUser.DeleteSubKeyTree(path, false);
    }

    /// <summary>
    /// Pliego aparece en "Abrir con" y en Aplicaciones predeterminadas. Windows no deja que un programa
    /// se ponga solo como predeterminado: lo elige el usuario.
    /// </summary>
    public static void RegisterOpenWith()
    {
        string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Pliego.exe");
        using (var prog = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
        {
            prog.SetValue(null, "Documento PDF");
            prog.SetValue("FriendlyTypeName", "Documento PDF");
            using (var icon = prog.CreateSubKey("DefaultIcon")) icon.SetValue(null, $"\"{exe}\",0");
            using var command = prog.CreateSubKey(@"shell\open\command");
            command.SetValue(null, $"\"{exe}\" \"%1\"");
        }
        using (var open = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.pdf\OpenWithProgids"))
            open.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
        using (var caps = Registry.CurrentUser.CreateSubKey(@"Software\Pliego\Capabilities"))
        {
            caps.SetValue("ApplicationName", "Pliego");
            caps.SetValue("ApplicationDescription", "Ver, editar y firmar PDF");
            using var assoc = caps.CreateSubKey("FileAssociations");
            assoc.SetValue(".pdf", ProgId);
        }
        using (var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            registered.SetValue("Pliego", @"Software\Pliego\Capabilities");
        using (var app = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\Pliego.exe"))
        {
            app.SetValue("FriendlyAppName", "Pliego");
            using (var types = app.CreateSubKey("SupportedTypes")) types.SetValue(".pdf", "");
            using var command = app.CreateSubKey(@"shell\open\command");
            command.SetValue(null, $"\"{exe}\" \"%1\"");
        }
    }

    /// <summary>Abre la configuración de Windows para elegir Pliego como programa de los PDF.</summary>
    public static void OpenDefaultAppsSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=Pliego") { UseShellExecute = true });
        }
        catch
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
        }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    private static void NotifyShell() => SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
}
