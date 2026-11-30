using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using Microsoft.Win32;

namespace Pliego.Setup;

/// <summary>Lo que hace el instalador, paso a paso. La ventana solo muestra el progreso.</summary>
internal static class Installer
{
    public const string AppName = "Pliego";
    public const string UninstallerName = "Desinstalar Pliego.exe";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Pliego";
    private const string RuntimeUrl = "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe";

    public static string Version =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "0.0.0";

    public static string InstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppName);

    public static string AppExe => Path.Combine(InstallDir, "Pliego.exe");

    private static string StartMenuShortcut => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Pliego.lnk");

    private static string DesktopShortcut => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "Pliego.lnk");

    // ------------------------------------------------------------------ comprobaciones

    public static string CheckSystem()
    {
        if (!Environment.Is64BitOperatingSystem) return "Pliego necesita Windows de 64 bits.";
        if (Environment.OSVersion.Version.Major < 10) return "Pliego necesita Windows 10 o Windows 11.";
        return null;
    }

    /// <summary>¿Está instalado el entorno de escritorio de .NET 10 (64 bits)?</summary>
    public static bool HasDesktopRuntime()
    {
        string shared = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "dotnet", "shared", "Microsoft.WindowsDesktop.App");
        try
        {
            return Directory.Exists(shared) &&
                   Directory.GetDirectories(shared).Any(d => Path.GetFileName(d).StartsWith("10.", StringComparison.Ordinal));
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool IsPliegoRunning() => Process.GetProcessesByName("Pliego").Length > 0;

    /// <summary>¿Había acceso directo en el escritorio? (al actualizar se deja como estaba)</summary>
    public static bool HasDesktopShortcut => File.Exists(DesktopShortcut);

    // ------------------------------------------------------------------ instalar

    public static void Install(bool desktopShortcut, Action<int, string> progress, CancellationToken cancel)
    {
        Install(desktopShortcut, progress, cancel, registerShell: true);
    }

    public static void Install(bool desktopShortcut, Action<int, string> progress, CancellationToken cancel, bool registerShell)
    {
        progress(2, "Comprobando el sistema…");
        string problem = CheckSystem();
        if (problem != null) throw new InvalidOperationException(problem);

        if (!HasDesktopRuntime())
        {
            InstallRuntime(progress, cancel);
            if (!HasDesktopRuntime())
                throw new InvalidOperationException("No se pudo instalar .NET 10 (Escritorio). Instálalo desde https://dotnet.microsoft.com y vuelve a ejecutar el instalador.");
        }

        progress(55, "Cerrando la vista previa del Explorador…");
        StopPreviewHosts();
        CleanSetAside();

        // Copia de la versión instalada: si algo falla al copiar o al comprobar, se deja como estaba
        string previous = File.Exists(AppExe) ? BackupInstalled(progress) : null;
        string previousVersion = InstalledVersion();
        try
        {
            progress(60, "Copiando los archivos de Pliego…");
            Directory.CreateDirectory(InstallDir);
            CopyPayload(progress, cancel);
            progress(86, "Comprobando la instalación…");
            VerifyPayload();
        }
        catch (Exception ex)
        {
            if (previous == null) throw;
            progress(60, "Algo falló: volviendo a la versión anterior…");
            RestoreBackup(previous);
            if (ex is OperationCanceledException) throw;
            throw new InvalidOperationException(
                $"No se pudo instalar la versión {Version}: {ex.Message}\n\nSe ha dejado la versión que tenías ({previousVersion ?? "anterior"}), que sigue funcionando.", ex);
        }
        if (previous != null) TryDeleteDirectory(previous);

        progress(88, "Creando el desinstalador y los accesos directos…");
        string self = Assembly.GetExecutingAssembly().Location;
        string uninstaller = Path.Combine(InstallDir, UninstallerName);
        if (!string.Equals(self, uninstaller, StringComparison.OrdinalIgnoreCase))
            CopyWithRetry(uninstaller, () => File.Copy(self, uninstaller, true));

        CreateShortcut(StartMenuShortcut, AppExe, "Ver, editar y firmar PDF");
        if (desktopShortcut) CreateShortcut(DesktopShortcut, AppExe, "Ver, editar y firmar PDF");
        else if (File.Exists(DesktopShortcut)) File.Delete(DesktopShortcut);

        progress(94, "Registrando Pliego en Windows…");
        using (var key = Registry.LocalMachine.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "Pliego");
            key.SetValue("DisplayVersion", Version);
            key.SetValue("Publisher", "Pliego");
            key.SetValue("DisplayIcon", AppExe + ",0");
            key.SetValue("InstallLocation", InstallDir);
            key.SetValue("UninstallString", $"\"{uninstaller}\" /uninstall");
            key.SetValue("QuietUninstallString", $"\"{uninstaller}\" /uninstall /quiet");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("EstimatedSize", (int)(DirectorySize(InstallDir) / 1024), RegistryValueKind.DWord);
            key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        }
        if (registerShell)
        {
            progress(97, "Añadiendo Pliego a «Abrir con» y a la vista previa del Explorador…");
            try
            {
                RegisterMachine();
            }
            catch (Exception)
            {
                // Pliego lo vuelve a registrar para el usuario al abrirse
            }
        }
        progress(100, "Pliego está instalado.");
    }

    // ------------------------------------------------------------------ copiar, comprobar y volver atrás

    private static void CopyPayload(Action<int, string> progress, CancellationToken cancel)
    {
        // La vista previa antigua (hecha con .NET) se sustituye por la nativa
        string previewDir = Path.Combine(InstallDir, "preview");
        if (Directory.Exists(previewDir))
            foreach (string old in Directory.GetFiles(previewDir))
                if (!Path.GetFileName(old).Equals("PliegoPreview.dll", StringComparison.OrdinalIgnoreCase)) TryDelete(old);
        using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
        {
            if (payload == null) throw new InvalidOperationException("Este instalador está incompleto (no lleva los archivos de Pliego).");
            using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
            int total = zip.Entries.Count, done = 0;
            foreach (var entry in zip.Entries)
            {
                cancel.ThrowIfCancellationRequested();
                string target = Path.GetFullPath(Path.Combine(InstallDir, entry.FullName));
                if (!target.StartsWith(InstallDir, StringComparison.OrdinalIgnoreCase)) continue; // nada fuera de la carpeta
                if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                CopyWithRetry(target, () => entry.ExtractToFile(target, true));
                done++;
                progress(60 + 25 * done / Math.Max(1, total), "Copiando " + entry.Name);
            }
        }
    }

    /// <summary>Cada archivo del paquete está en la carpeta con su tamaño exacto, y Pliego es la versión esperada.</summary>
    private static void VerifyPayload()
    {
        using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
        using (var zip = new ZipArchive(payload, ZipArchiveMode.Read))
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal)) continue;
                var file = new FileInfo(Path.Combine(InstallDir, entry.FullName));
                if (!file.Exists || file.Length != entry.Length)
                    throw new IOException($"El archivo {entry.FullName} no se copió bien.");
            }
        string installed = InstalledVersion();
        if (installed != null && !installed.StartsWith(Version, StringComparison.Ordinal))
            throw new IOException($"Tras copiar, Pliego sigue siendo la versión {installed}.");
    }

    /// <summary>Versión de Pliego instalada ahora mismo (null si no hay).</summary>
    public static string InstalledVersion()
    {
        try
        {
            string dll = Path.Combine(InstallDir, "Pliego.dll");
            if (!File.Exists(dll)) return null;
            string v = FileVersionInfo.GetVersionInfo(dll).ProductVersion ?? "";
            int plus = v.IndexOf('+');
            return plus > 0 ? v.Substring(0, plus) : v;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string BackupFolder => InstallDir + ".copia-anterior";

    private static string BackupInstalled(Action<int, string> progress)
    {
        progress(57, "Guardando una copia de la versión instalada…");
        string backup = BackupFolder;
        TryDeleteDirectory(backup);
        foreach (string file in Directory.GetFiles(InstallDir, "*", SearchOption.AllDirectories))
        {
            if (Path.GetExtension(file).StartsWith(".antiguo", StringComparison.OrdinalIgnoreCase)) continue;
            string target = Path.Combine(backup, file.Substring(InstallDir.Length).TrimStart('\\'));
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(file, target, true);
        }
        return backup;
    }

    private static void RestoreBackup(string backup)
    {
        foreach (string file in Directory.GetFiles(backup, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(InstallDir, file.Substring(backup.Length).TrimStart('\\'));
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            try
            {
                CopyWithRetry(target, () => File.Copy(file, target, true));
            }
            catch (Exception)
            {
                // se sigue con el resto: es mejor dejar lo máximo posible como estaba
            }
        }
        TryDeleteDirectory(backup);
    }

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (Exception)
        {
            // se borrará en la próxima instalación
        }
    }

    // ------------------------------------------------------------------ integración con Windows (todos los usuarios)

    private const string ProgId = "Pliego.PDF";
    private const string PreviewClsid = "{ec86a08a-62ac-4cfb-9c5b-4d9568b3846c}";
    private const string ThumbnailClsid = "{2871c3f5-4e93-4f9e-b1a7-b829dbbb1f53}";
    private const string PreviewHandlerKey = "{8895b1c6-b41f-4c1c-a562-0d564250836f}";
    private const string ThumbnailHandlerKey = "{e357fccd-a995-4576-b01f-234630154e96}";
    private const string PrevhostAppId = "{6d2b5079-2f0b-48dd-ab7f-97cec514d30b}";
    private const string ContextVerb = @"SOFTWARE\Classes\SystemFileAssociations\.pdf\shell\Pliego";

    private static string ComHost => Path.Combine(InstallDir, "preview", "PliegoPreview.dll");

    /// <summary>
    /// Registra Pliego para todos los usuarios: «Abrir con», Aplicaciones predeterminadas, la opción
    /// «Abrir con Pliego» del clic derecho, Ejecutar (Win+R → pliego) y la vista previa / miniaturas.
    /// </summary>
    private static void RegisterMachine()
    {
        string exe = AppExe;
        string open = $"\"{exe}\" \"%1\"";
        var lm = Registry.LocalMachine;
        using (var prog = lm.CreateSubKey($@"SOFTWARE\Classes\{ProgId}"))
        {
            prog.SetValue(null, "Documento PDF");
            prog.SetValue("FriendlyTypeName", "Documento PDF");
            using (var icon = prog.CreateSubKey("DefaultIcon")) icon.SetValue(null, $"\"{exe}\",0");
            using (var command = prog.CreateSubKey(@"shell\open\command")) command.SetValue(null, open);
        }
        using (var list = lm.CreateSubKey(@"SOFTWARE\Classes\.pdf\OpenWithProgids"))
            list.SetValue(ProgId, new byte[0], RegistryValueKind.None);
        using (var app = lm.CreateSubKey(@"SOFTWARE\Classes\Applications\Pliego.exe"))
        {
            app.SetValue("FriendlyAppName", "Pliego");
            using (var icon = app.CreateSubKey("DefaultIcon")) icon.SetValue(null, $"\"{exe}\",0");
            using (var types = app.CreateSubKey("SupportedTypes")) types.SetValue(".pdf", "");
            using (var command = app.CreateSubKey(@"shell\open\command")) command.SetValue(null, open);
        }
        using (var caps = lm.CreateSubKey(@"SOFTWARE\Pliego\Capabilities"))
        {
            caps.SetValue("ApplicationName", "Pliego");
            caps.SetValue("ApplicationDescription", "Ver, editar y firmar PDF");
            caps.SetValue("ApplicationIcon", $"\"{exe}\",0");
            using (var assoc = caps.CreateSubKey("FileAssociations")) assoc.SetValue(".pdf", ProgId);
        }
        using (var registered = lm.CreateSubKey(@"SOFTWARE\RegisteredApplications"))
            registered.SetValue("Pliego", @"SOFTWARE\Pliego\Capabilities");
        using (var path = lm.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Pliego.exe"))
        {
            path.SetValue(null, exe);
            path.SetValue("Path", InstallDir);
        }
        using (var verb = lm.CreateSubKey(ContextVerb))
        {
            verb.SetValue(null, "Abrir con Pliego");
            verb.SetValue("Icon", $"\"{exe}\",0");
            using (var command = verb.CreateSubKey("command")) command.SetValue(null, open);
        }

        if (File.Exists(ComHost))
        {
            using (var clsid = lm.CreateSubKey($@"SOFTWARE\Classes\CLSID\{PreviewClsid}"))
            {
                clsid.SetValue(null, "Pliego - vista previa de PDF");
                clsid.SetValue("DisplayName", "Pliego - vista previa de PDF");
                clsid.SetValue("AppID", PrevhostAppId);
                clsid.SetValue("DisableLowILProcessIsolation", 1, RegistryValueKind.DWord);
                clsid.SetValue("EnablePreviewHandler", 1, RegistryValueKind.DWord);
                clsid.SetValue("AutomaticallyPreviewUntrustedFiles", 1, RegistryValueKind.DWord);
                using var server = clsid.CreateSubKey("InprocServer32");
                server.SetValue(null, ComHost);
                server.SetValue("ThreadingModel", "Apartment");
            }
            using (var clsid = lm.CreateSubKey($@"SOFTWARE\Classes\CLSID\{ThumbnailClsid}"))
            {
                clsid.SetValue(null, "Pliego - miniaturas de PDF");
                using var server = clsid.CreateSubKey("InprocServer32");
                server.SetValue(null, ComHost);
                server.SetValue("ThreadingModel", "Apartment");
            }
            foreach (string root in new[] { @"SOFTWARE\Classes\.pdf", @"SOFTWARE\Classes\SystemFileAssociations\.pdf", $@"SOFTWARE\Classes\{ProgId}" })
            {
                foreach (var (handler, clsid, backup) in new[]
                         {
                             (PreviewHandlerKey, PreviewClsid, "PreviewHandlerAnterior"),
                             (ThumbnailHandlerKey, ThumbnailClsid, "ThumbnailAnterior")
                         })
                {
                    using var key = lm.CreateSubKey($@"{root}\ShellEx\{handler}");
                    // Se guarda la vista previa que hubiera (p. ej. la de Edge) para devolverla al desinstalar
                    if (root.EndsWith(@"\.pdf", StringComparison.Ordinal) && root.Contains("SystemFileAssociations") == false &&
                        key.GetValue(null) is string previous && !string.Equals(previous, clsid, StringComparison.OrdinalIgnoreCase))
                        using (var store = lm.CreateSubKey(@"SOFTWARE\Pliego")) store.SetValue(backup, previous);
                    key.SetValue(null, clsid);
                }
            }
            using (var handlers = lm.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\PreviewHandlers"))
                handlers.SetValue(PreviewClsid, "Pliego - vista previa de PDF");
        }
        NotifyShell();
    }

    private static void UnregisterMachine()
    {
        var lm = Registry.LocalMachine;
        foreach (string clsid in new[] { PreviewClsid, ThumbnailClsid })
            lm.DeleteSubKeyTree($@"SOFTWARE\Classes\CLSID\{clsid}", false);
        string previousPreview = null, previousThumbnail = null;
        using (var store = lm.OpenSubKey(@"SOFTWARE\Pliego"))
        {
            previousPreview = store?.GetValue("PreviewHandlerAnterior") as string;
            previousThumbnail = store?.GetValue("ThumbnailAnterior") as string;
        }
        foreach (string root in new[] { @"SOFTWARE\Classes\.pdf", @"SOFTWARE\Classes\SystemFileAssociations\.pdf", $@"SOFTWARE\Classes\{ProgId}" })
            foreach (var (handler, clsid, previous) in new[]
                     {
                         (PreviewHandlerKey, PreviewClsid, previousPreview),
                         (ThumbnailHandlerKey, ThumbnailClsid, previousThumbnail)
                     })
            {
                string path = $@"{root}\ShellEx\{handler}";
                using (var key = lm.OpenSubKey(path, true))
                {
                    if (!(key?.GetValue(null) is string value) || !string.Equals(value, clsid, StringComparison.OrdinalIgnoreCase))
                        continue;
                    // En .pdf se devuelve la vista previa que había antes (la de Edge, Acrobat…)
                    if (root == @"SOFTWARE\Classes\.pdf" && previous != null)
                    {
                        key.SetValue(null, previous);
                        continue;
                    }
                }
                lm.DeleteSubKeyTree(path, false);
            }
        using (var handlers = lm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\PreviewHandlers", true))
            handlers?.DeleteValue(PreviewClsid, false);
        using (var list = lm.OpenSubKey(@"SOFTWARE\Classes\.pdf\OpenWithProgids", true))
            list?.DeleteValue(ProgId, false);
        using (var registered = lm.OpenSubKey(@"SOFTWARE\RegisteredApplications", true))
            registered?.DeleteValue("Pliego", false);
        lm.DeleteSubKeyTree($@"SOFTWARE\Classes\{ProgId}", false);
        lm.DeleteSubKeyTree(@"SOFTWARE\Classes\Applications\Pliego.exe", false);
        lm.DeleteSubKeyTree(@"SOFTWARE\Pliego", false);
        lm.DeleteSubKeyTree(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Pliego.exe", false);
        lm.DeleteSubKeyTree(ContextVerb, false);
        NotifyShell();
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    private static void NotifyShell() => SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);

    /// <summary>
    /// Windows no deja que un programa se ponga solo como predeterminado: se abre la página de Pliego en
    /// Configuración → Aplicaciones predeterminadas, donde basta con pulsar «Establecer como predeterminado».
    /// Se abre como el usuario normal (a través del Explorador), no como administrador.
    /// </summary>
    public static void OpenDefaultAppsAsUser()
    {
        Process.Start(new ProcessStartInfo("explorer.exe", "\"ms-settings:defaultapps?registeredAppMachine=Pliego\"") { UseShellExecute = false });
    }

    /// <summary>Windows 11 empieza en la compilación 22000.</summary>
    public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    /// <summary>
    /// Windows 10: su Configuración no sabe ir directa a Pliego (abre la lista general y hay que buscar «.pdf»).
    /// En su lugar se deja apuntado que hay que pedirlo y se abre Pliego (como el usuario, sin administrador):
    /// al arrancar enseña la ventana de Windows «¿Cómo quieres abrir los archivos .pdf?» con Pliego en la lista.
    /// </summary>
    public static void RequestDefaultThroughPliego()
    {
        using (var store = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Pliego"))
            store.SetValue("PedirPredeterminado", Guid.NewGuid().ToString("N"));
        LaunchAsUser();
    }

    private static void InstallRuntime(Action<int, string> progress, CancellationToken cancel)
    {
        // Si junto al instalador está el instalador oficial de .NET (sin internet), se usa ese
        string here = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".";
        string local = Directory.GetFiles(here, "windowsdesktop-runtime-10*-win-x64.exe").FirstOrDefault();
        string file = local;
        if (file == null)
        {
            progress(5, "Descargando .NET 10 de Microsoft (unos 60 MB)…");
            // TLS 1.2 y, si el sistema lo admite, 1.3. Windows 10 no tiene TLS 1.3: pedirlo da
            // «El protocolo de seguridad solicitado no es compatible», así que ahí se usa solo TLS 1.2.
            try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; }
            catch (NotSupportedException) { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; }
            file = Path.Combine(Path.GetTempPath(), "windowsdesktop-runtime-10-win-x64.exe");
            using var client = new WebClient();
            var done = new ManualResetEventSlim();
            Exception error = null;
            client.DownloadProgressChanged += (_, e) =>
                progress(5 + e.ProgressPercentage * 35 / 100, $"Descargando .NET 10 de Microsoft… {e.BytesReceived / 1048576} MB");
            client.DownloadFileCompleted += (_, e) =>
            {
                error = e.Error ?? (e.Cancelled ? new OperationCanceledException() : null);
                done.Set();
            };
            client.DownloadFileAsync(new Uri(RuntimeUrl), file);
            while (!done.Wait(200))
                if (cancel.IsCancellationRequested) client.CancelAsync();
            if (error != null)
                throw new InvalidOperationException("No se pudo descargar .NET 10. Comprueba la conexión a internet.\n" + error.Message);
        }

        progress(42, "Instalando .NET 10 (puede tardar un par de minutos)…");
        using var process = Process.Start(new ProcessStartInfo(file, "/install /quiet /norestart") { UseShellExecute = false });
        process.WaitForExit();
        // 0 = bien, 3010 = bien pero pide reiniciar, 1638 = ya había una versión igual o mayor
        if (process.ExitCode != 0 && process.ExitCode != 3010 && process.ExitCode != 1638)
            throw new InvalidOperationException($"El instalador de .NET 10 terminó con el código {process.ExitCode}.");
        if (local == null) TryDelete(file);
        progress(52, ".NET 10 instalado.");
    }

    // ------------------------------------------------------------------ desinstalar

    public static void Uninstall(Action<int, string> progress)
    {
        progress(10, "Cerrando la vista previa del Explorador…");
        StopPreviewHosts();
        progress(25, "Quitando la integración con el Explorador…");
        RemoveUserIntegration();
        try
        {
            UnregisterMachine();
        }
        catch (Exception)
        {
            // lo que quede no molesta: apunta a archivos que ya no existen
        }
        progress(45, "Quitando los accesos directos…");
        TryDelete(StartMenuShortcut);
        TryDelete(DesktopShortcut);
        progress(60, "Borrando los archivos…");
        if (Directory.Exists(InstallDir))
        {
            foreach (string file in Directory.GetFiles(InstallDir, "*", SearchOption.AllDirectories))
                if (!string.Equals(Path.GetFileName(file), UninstallerName, StringComparison.OrdinalIgnoreCase))
                    TryDelete(file);
        }
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false);
        progress(90, "Terminando…");
        // El desinstalador no se puede borrar a sí mismo mientras se ejecuta: se borra la carpeta al cerrarse
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"{InstallDir}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath()
        });
        progress(100, "Pliego se ha desinstalado.");
    }

    /// <summary>Lo que Pliego registra para el usuario (vista previa, miniaturas, "Abrir con").</summary>
    private static void RemoveUserIntegration()
    {
        string[] clsids = { "{ec86a08a-62ac-4cfb-9c5b-4d9568b3846c}", "{2871c3f5-4e93-4f9e-b1a7-b829dbbb1f53}" };
        var cu = Registry.CurrentUser;
        foreach (string clsid in clsids) cu.DeleteSubKeyTree($@"Software\Classes\CLSID\{clsid}", false);
        foreach (string root in new[] { @"Software\Classes\.pdf", @"Software\Classes\SystemFileAssociations\.pdf" })
            foreach (string handler in new[] { "{8895b1c6-b41f-4c1c-a562-0d564250836f}", "{e357fccd-a995-4576-b01f-234630154e96}" })
            {
                string path = $@"{root}\ShellEx\{handler}";
                using (var key = cu.OpenSubKey(path))
                    if (key?.GetValue(null) is not string value || !clsids.Contains(value, StringComparer.OrdinalIgnoreCase))
                        continue;
                cu.DeleteSubKeyTree(path, false);
            }
        using (var list = cu.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\PreviewHandlers", true))
            list?.DeleteValue(clsids[0], false);
        // Pliego también se pone como vista previa del programa predeterminado (Edge, Acrobat…): se devuelve la suya
        try
        {
            using var classes = cu.OpenSubKey(@"Software\Classes");
            foreach (string name in classes?.GetSubKeyNames() ?? new string[0])
            {
                string shellEx = $@"Software\Classes\{name}\ShellEx";
                bool touched = false;
                foreach (string handler in new[] { "{8895b1c6-b41f-4c1c-a562-0d564250836f}", "{e357fccd-a995-4576-b01f-234630154e96}" })
                {
                    using (var key = cu.OpenSubKey($@"{shellEx}\{handler}"))
                        if (!(key?.GetValue(null) is string value) || !clsids.Contains(value, StringComparer.OrdinalIgnoreCase))
                            continue;
                    cu.DeleteSubKeyTree($@"{shellEx}\{handler}", false);
                    touched = true;
                }
                if (!touched) continue;
                foreach (string path in new[] { shellEx, $@"Software\Classes\{name}" })
                {
                    using (var key = cu.OpenSubKey(path))
                        if (key == null || key.SubKeyCount > 0 || key.ValueCount > 0) break;
                    cu.DeleteSubKey(path, false);
                }
            }
        }
        catch (Exception)
        {
            // no es grave: apunta a una DLL que ya no existe y el Explorador lo ignora
        }
        using (var open = cu.OpenSubKey(@"Software\Classes\.pdf\OpenWithProgids", true))
            open?.DeleteValue("Pliego.PDF", false);
        using (var registered = cu.OpenSubKey(@"Software\RegisteredApplications", true))
            registered?.DeleteValue("Pliego", false);
        cu.DeleteSubKeyTree(@"Software\Classes\Pliego.PDF", false);
        cu.DeleteSubKeyTree(@"Software\Classes\Applications\Pliego.exe", false);
        cu.DeleteSubKeyTree(@"Software\Pliego", false);
    }

    // ------------------------------------------------------------------ utilidades

    /// <summary>
    /// La vista previa (prevhost.exe) y las miniaturas (dllhost.exe, «COM Surrogate») del Explorador tienen abiertas
    /// la DLL de Pliego y pdfium.dll mientras se usan. Se cierran esos procesos (Windows los vuelve a abrir solo).
    /// </summary>
    private static void StopPreviewHosts()
    {
        foreach (var process in Process.GetProcessesByName("prevhost").Concat(Process.GetProcessesByName("dllhost")))
        {
            try
            {
                bool ours = process.ProcessName.Equals("prevhost", StringComparison.OrdinalIgnoreCase) ||
                            process.Modules.Cast<ProcessModule>().Any(m =>
                                m.FileName.StartsWith(InstallDir, StringComparison.OrdinalIgnoreCase));
                if (!ours) continue;
                process.Kill();
                process.WaitForExit(3000);
            }
            catch (Exception)
            {
                // si no se puede, al copiar se aparta el archivo en uso
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existing, string newName, int flags);

    private const int MoveFileDelayUntilReboot = 0x4;

    /// <summary>
    /// Copia un archivo aunque esté en uso: si sigue bloqueado tras cerrar la vista previa, el antiguo se renombra
    /// (Windows lo permite aunque esté cargado), se escribe el nuevo y el antiguo se borra al reiniciar.
    /// </summary>
    private static void CopyWithRetry(string target, Action copy)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                copy();
                return;
            }
            catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 3)
            {
                StopPreviewHosts();
                Thread.Sleep(500);
                if (attempt == 2 && File.Exists(target)) SetAside(target);
            }
        }
    }

    private static void SetAside(string file)
    {
        try
        {
            string old = file + ".antiguo-" + DateTime.Now.Ticks;
            File.Move(file, old);
            if (!TryDeleteNow(old)) MoveFileEx(old, null, MoveFileDelayUntilReboot);
        }
        catch (Exception)
        {
            // el último intento de copia dará el error
        }
    }

    private static bool TryDeleteNow(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Restos de una actualización anterior que no se pudieron borrar en su momento.</summary>
    private static void CleanSetAside()
    {
        try
        {
            if (!Directory.Exists(InstallDir)) return;
            foreach (string old in Directory.GetFiles(InstallDir, "*.antiguo-*", SearchOption.AllDirectories)) TryDeleteNow(old);
        }
        catch (Exception)
        {
            // no importa
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            if (File.Exists(file)) File.Delete(file);
        }
        catch (Exception)
        {
            // se borrará con la carpeta
        }
    }

    private static long DirectorySize(string dir) =>
        Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

    /// <summary>Acceso directo .lnk mediante WScript.Shell (viene con Windows).</summary>
    private static void CreateShortcut(string path, string target, string description)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell no disponible");
        object shell = Activator.CreateInstance(shellType);
        object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
        var linkType = link.GetType();
        linkType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { target });
        linkType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(target) });
        linkType.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { description });
        linkType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { target + ",0" });
        linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
    }

    /// <summary>Abre Pliego como el usuario normal (no como administrador), a través del Explorador.</summary>
    public static void LaunchAsUser()
    {
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppExe}\"") { UseShellExecute = false });
    }
}
