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

    /// <summary>Componente nativo de vista previa y miniaturas (no carga .NET dentro del Explorador).</summary>
    public static string ComHostPath => Path.Combine(AppContext.BaseDirectory, "preview", "PliegoPreview.dll");

    public static bool PreviewAvailable => File.Exists(ComHostPath);

    /// <summary>True si la vista previa está registrada y apunta a esta copia de Pliego.</summary>
    public static bool IsPreviewRegistered()
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\CLSID\{PreviewClsid}\InprocServer32");
        using var clsid = Registry.CurrentUser.OpenSubKey($@"Software\Classes\CLSID\{PreviewClsid}");
        return key?.GetValue(null) is string path && string.Equals(path, ComHostPath, StringComparison.OrdinalIgnoreCase) &&
               clsid?.GetValue("EnablePreviewHandler") is int enabled && enabled == 1;
    }

    /// <summary>Al arrancar: registra (o actualiza la ruta) salvo que el usuario la haya desactivado.</summary>
    public static void EnsureRegistered()
    {
        try
        {
            RegisterOpenWith();
            NotifyShell();
            if (!PreviewAvailable || File.Exists(OptOutFile)) return;
            if (!IsPreviewRegistered()) RegisterPreview();
            else if (CurrentPdfProgIds().Select(EnsureHandlersFor).ToList().Any(changed => changed)) NotifyShell();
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
            EnableExplorerPreviewHandlers();
        }
        else
        {
            File.WriteAllText(OptOutFile, "El usuario desactivó la vista previa de PDF de Pliego en el Explorador.");
            UnregisterPreview();
            RestoreExplorerPreviewHandlers();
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
            // Así el Explorador también puede darle la ruta del archivo (no solo los bytes)
            clsid.SetValue("DisableLowILProcessIsolation", 1, RegistryValueKind.DWord);
            // Como la vista previa de PDF de Microsoft: habilitada y también para PDF descargados de internet
            // (PDFium solo dibuja: no abre enlaces ni conecta a la red)
            clsid.SetValue("EnablePreviewHandler", 1, RegistryValueKind.DWord);
            clsid.SetValue("AutomaticallyPreviewUntrustedFiles", 1, RegistryValueKind.DWord);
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
        foreach (string root in new[] { @"Software\Classes\.pdf", @"Software\Classes\SystemFileAssociations\.pdf", $@"Software\Classes\{ProgId}" })
        {
            using (var key = Registry.CurrentUser.CreateSubKey($@"{root}\ShellEx\{PreviewHandlerKey}")) key.SetValue(null, PreviewClsid);
            using (var key = Registry.CurrentUser.CreateSubKey($@"{root}\ShellEx\{ThumbnailHandlerKey}")) key.SetValue(null, ThumbnailClsid);
        }
        foreach (string id in CurrentPdfProgIds()) EnsureHandlersFor(id);
        using (var list = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\PreviewHandlers"))
            list.SetValue(PreviewClsid, "Pliego - vista previa de PDF");
        NotifyShell();
    }

    private static void UnregisterPreview()
    {
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\CLSID\{PreviewClsid}", false);
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\CLSID\{ThumbnailClsid}", false);
        var roots = new List<string> { @"Software\Classes\.pdf", @"Software\Classes\SystemFileAssociations\.pdf", $@"Software\Classes\{ProgId}" };
        roots.AddRange(OverriddenProgIds().Select(id => $@"Software\Classes\{id}"));
        foreach (string root in roots)
        {
            DeleteIfOurs($@"{root}\ShellEx\{PreviewHandlerKey}", PreviewClsid);
            DeleteIfOurs($@"{root}\ShellEx\{ThumbnailHandlerKey}", ThumbnailClsid);
        }
        foreach (string id in OverriddenProgIds()) DeleteIfEmpty($@"Software\Classes\{id}\ShellEx", $@"Software\Classes\{id}");
        Settings.Set("vista-previa-progids", "");
        using (var list = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\PreviewHandlers", true))
            list?.DeleteValue(PreviewClsid, false);
        NotifyShell();
    }

    /// <summary>
    /// ¿Está activada en el Explorador la opción «Mostrar controladores de vista previa en el panel de vista previa»?
    /// Si no, el panel solo enseña una miniatura (pequeña y borrosa) en vez de la vista previa de verdad.
    /// </summary>
    public static bool ExplorerPreviewHandlersEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            return key?.GetValue("ShowPreviewHandlers") is not int value || value != 0;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>Activa esa opción (lo mismo que marcarla en Opciones de carpeta → Ver).</summary>
    public static void EnableExplorerPreviewHandlers()
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        if (key.GetValue("ShowPreviewHandlers") is int value && value == 0)
        {
            key.SetValue("ShowPreviewHandlers", 1, RegistryValueKind.DWord);
            Settings.Set("vista-previa-general-activada-por-pliego", "si"); // para dejarla como estaba al desactivar
            NotifyShell();
        }
    }

    /// <summary>Si fue Pliego quien activó la vista previa de todos los tipos de archivo, se deja otra vez desactivada.</summary>
    private static void RestoreExplorerPreviewHandlers()
    {
        if (Settings.Get("vista-previa-general-activada-por-pliego") != "si") return;
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        key.SetValue("ShowPreviewHandlers", 0, RegistryValueKind.DWord);
        Settings.Set("vista-previa-general-activada-por-pliego", "");
        NotifyShell();
    }

    /// <summary>
    /// Programas con los que Windows dice que se abren los PDF. Windows 11 guarda la elección en dos sitios
    /// (UserChoice y UserChoiceLatest) y a veces uno se queda antiguo: se devuelven los dos.
    /// </summary>
    public static List<string> CurrentPdfProgIds()
    {
        const string exts = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.pdf";
        var ids = new List<string>();
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(exts + @"\UserChoice"))
                if (key?.GetValue("ProgId") is string id && id.Length > 0) ids.Add(id);
            using (var latest = Registry.CurrentUser.OpenSubKey(exts + @"\UserChoiceLatest\ProgId"))
                if (latest?.GetValue("ProgId") is string id && id.Length > 0 && !ids.Contains(id, StringComparer.OrdinalIgnoreCase)) ids.Add(id);
            // El que Windows usa de verdad (tiene en cuenta UserChoiceLatest, directivas, etc.)
            if (AssocQuery(AssocStrProgId) is { Length: > 0 } effective && !ids.Contains(effective, StringComparer.OrdinalIgnoreCase))
                ids.Add(effective);
        }
        catch (Exception)
        {
            // sin datos
        }
        return ids;
    }

    private static IEnumerable<string> OverriddenProgIds() =>
        (Settings.Get("vista-previa-progids") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// El Explorador usa primero la vista previa del programa predeterminado (Edge, Acrobat…): si ese programa trae
    /// la suya, la de Pliego no se vería. Se indica, solo para este usuario, que para ese tipo use la de Pliego.
    /// Al desactivar la vista previa (o desinstalar) se quita y vuelve la del otro programa.
    /// Devuelve true si ha cambiado algo.
    /// </summary>
    private static bool EnsureHandlersFor(string? progId)
    {
        if (string.IsNullOrWhiteSpace(progId) || progId.Equals(ProgId, StringComparison.OrdinalIgnoreCase) ||
            progId.IndexOfAny(new[] { '\\', '/' }) >= 0 && !progId.StartsWith("Applications\\", StringComparison.OrdinalIgnoreCase))
            return false;
        bool changed = false;
        foreach (var (handler, clsid) in new[] { (PreviewHandlerKey, PreviewClsid), (ThumbnailHandlerKey, ThumbnailClsid) })
        {
            string path = $@"Software\Classes\{progId}\ShellEx\{handler}";
            using var key = Registry.CurrentUser.CreateSubKey(path);
            if (key.GetValue(null) is string current && current.Equals(clsid, StringComparison.OrdinalIgnoreCase)) continue;
            key.SetValue(null, clsid);
            changed = true;
        }
        var list = OverriddenProgIds().ToList();
        if (!list.Contains(progId, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(progId);
            Settings.Set("vista-previa-progids", string.Join(";", list));
        }
        return changed;
    }

    /// <summary>Quita las claves vacías que se crearon solo para la vista previa (no toca nada con contenido).</summary>
    private static void DeleteIfEmpty(params string[] paths)
    {
        foreach (string path in paths)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(path))
                if (key is null || key.SubKeyCount > 0 || key.ValueCount > 0) return;
            Registry.CurrentUser.DeleteSubKey(path, false);
        }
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
        if (MachineRegistered)
        {
            // El instalador ya registró Pliego para todos los usuarios: no duplicarlo en Aplicaciones predeterminadas
            using (var registered = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", true))
                registered?.DeleteValue("Pliego", false);
        }
        else
        {
            using (var caps = Registry.CurrentUser.CreateSubKey(@"Software\Pliego\Capabilities"))
            {
                caps.SetValue("ApplicationName", "Pliego");
                caps.SetValue("ApplicationDescription", "Ver, editar y firmar PDF");
                using var assoc = caps.CreateSubKey("FileAssociations");
                assoc.SetValue(".pdf", ProgId);
            }
            using (var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
                registered.SetValue("Pliego", @"Software\Pliego\Capabilities");
        }
        using (var app = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\Pliego.exe"))
        {
            app.SetValue("FriendlyAppName", "Pliego");
            using (var types = app.CreateSubKey("SupportedTypes")) types.SetValue(".pdf", "");
            using var command = app.CreateSubKey(@"shell\open\command");
            command.SetValue(null, $"\"{exe}\" \"%1\"");
        }
    }

    /// <summary>¿Lo registró el instalador para todo el equipo?</summary>
    public static bool MachineRegistered
    {
        get
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\RegisteredApplications");
                return key?.GetValue("Pliego") is string;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    private const int AssocStrExecutable = 2, AssocStrProgId = 20;

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryStringW(int flags, int str, string assoc, string? extra, System.Text.StringBuilder? output, ref uint size);

    /// <summary>Lo que Windows usa de verdad para abrir un .pdf (el mismo cálculo que el doble clic).</summary>
    private static string? AssocQuery(int what)
    {
        try
        {
            uint size = 1024;
            var output = new System.Text.StringBuilder((int)size);
            return AssocQueryStringW(0, what, ".pdf", what == AssocStrExecutable ? "open" : null, output, ref size) == 0
                ? output.ToString()
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// ¿Se abren ya los PDF con Pliego al hacer doble clic? Se pregunta a Windows qué programa abriría un .pdf:
    /// en Windows 11 la elección guardada en «UserChoice» puede no ser la que vale (manda «UserChoiceLatest»).
    /// </summary>
    public static bool IsDefaultPdfApp()
    {
        try
        {
            string? exe = AssocQuery(AssocStrExecutable);
            if (exe is not null)
                return string.Equals(Path.GetFileName(exe), "Pliego.exe", StringComparison.OrdinalIgnoreCase);
            return AssocQuery(AssocStrProgId)?.Contains("Pliego", StringComparison.OrdinalIgnoreCase) == true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// ¿Ha pedido el instalador (en Windows 10) que se muestre la elección de programa predeterminado? Se responde
    /// una sola vez por instalación y usuario: el instalador deja un código y aquí se apunta que ya se atendió.
    /// </summary>
    public static bool TakeInstallerDefaultRequest()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Pliego");
            if (key?.GetValue("PedirPredeterminado") is not string request || request.Length == 0) return false;
            if (Settings.Get("predeterminado-pedido") == request) return false;
            Settings.Set("predeterminado-pedido", request);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Windows 11 empieza en la compilación 22000; antes es Windows 10.</summary>
    public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    /// <summary>Nombre corto del Windows en el que se ejecuta, para los mensajes.</summary>
    public static string WindowsName => IsWindows11 ? "Windows 11" : "Windows 10";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAsInfo
    {
        public string File;
        public string? Class;
        public int Flags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHOpenWithDialog(IntPtr owner, ref OpenAsInfo info);

    /// <summary>Resultado de pedir a Windows que Pliego sea el predeterminado.</summary>
    public enum DefaultAppResult { AlreadyDefault, NowDefault, Cancelled, OpenedSettings }

    /// <summary>
    /// Windows 10: abre la ventana «¿Cómo quieres abrir los archivos .pdf?» de Windows, donde un clic en Pliego
    /// y «Aceptar» lo deja como predeterminado (la página de Configuración de Windows 10 no sabe ir directa a Pliego).
    /// Windows 11: abre Configuración directamente en la ficha de Pliego, con su botón «Establecer como predeterminado».
    /// </summary>
    public static DefaultAppResult MakeDefault(IntPtr owner)
    {
        if (IsDefaultPdfApp()) return DefaultAppResult.AlreadyDefault;
        RegisterOpenWith();
        if (IsWindows11)
        {
            OpenDefaultAppsSettings();
            return DefaultAppResult.OpenedSettings;
        }
        try
        {
            string folder = Path.Combine(Path.GetTempPath(), "Pliego");
            Directory.CreateDirectory(folder);
            string sample = Path.Combine(folder, "documento.pdf");
            if (!File.Exists(sample)) File.WriteAllText(sample, "%PDF-1.4\n%%EOF\n");
            var info = new OpenAsInfo
            {
                File = sample,
                // OAIF_ALLOW_REGISTRATION | OAIF_REGISTER_EXT | OAIF_FORCE_REGISTRATION: lo elegido queda como predeterminado
                Flags = 0x1 | 0x2 | 0x8,
            };
            int hr = SHOpenWithDialog(owner, ref info);
            NotifyShell();
            if (IsDefaultPdfApp()) return DefaultAppResult.NowDefault;
            if (hr == unchecked((int)0x800704C7) /* cancelado */ || hr == 0) return DefaultAppResult.Cancelled;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "No se pudo abrir la ventana «Abrir con» de Windows");
        }
        OpenDefaultAppsSettings();
        return DefaultAppResult.OpenedSettings;
    }

    /// <summary>Abre la configuración de Windows para elegir Pliego como programa de los PDF.</summary>
    public static void OpenDefaultAppsSettings()
    {
        if (!IsWindows11)
        {
            // Windows 10 no entiende el enlace directo a una aplicación: se abre la página general
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
            return;
        }
        try
        {
            string scope = MachineRegistered ? "registeredAppMachine" : "registeredAppUser";
            Process.Start(new ProcessStartInfo($"ms-settings:defaultapps?{scope}=Pliego") { UseShellExecute = true });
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
