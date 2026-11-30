using System.Net.Http;
using System.Text.Json;

namespace Pliego;

/// <summary>
/// Comprueba si hay una versión nueva de Pliego publicada en GitHub. Solo hace una consulta a la página pública de
/// versiones (sin enviar datos del equipo ni de los documentos), como mucho una vez al día y se puede desactivar.
/// </summary>
public static class UpdateChecker
{
    public const string Repository = "alc-devx/pliego";
    public const string ReleasesPage = "https://github.com/" + Repository + "/releases/latest";
    public const string DirectDownload = "https://github.com/" + Repository + "/releases/latest/download/PliegoSetup.exe";

    public sealed record Release(Version Version, string Tag, string Notes);

    public static Version Current =>
        typeof(UpdateChecker).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);

    /// <summary>¿Avisar de versiones nuevas? (Archivo → Avisar de versiones nuevas)</summary>
    public static bool Enabled
    {
        get => Settings.Get("buscar-actualizaciones") != "no";
        set => Settings.Set("buscar-actualizaciones", value ? "si" : "no");
    }

    /// <summary>"v0.9.6" o "0.9.6" → 0.9.6. Null si no es un número de versión.</summary>
    public static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        string text = tag.Trim().TrimStart('v', 'V');
        int cut = text.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut > 0) text = text[..cut];
        if (!Version.TryParse(text.Contains('.') ? text : text + ".0", out var version)) return null;
        return new Version(version.Major, version.Minor, Math.Max(0, version.Build));
    }

    /// <summary>La última consulta no pudo llegar a GitHub (sin internet, proxy, cortafuegos…).</summary>
    public static bool LastCheckFailed { get; private set; }

    public static bool IsNewer(Version? remote, Version current) => remote is not null && remote > current;

    /// <summary>Al abrir Pliego: solo si toca (una vez al día). Nunca lanza excepciones.</summary>
    public static async Task<Release?> CheckIfDueAsync()
    {
        if (!Enabled) return null;
        string last = Settings.Get("ultima-comprobacion-version") ?? "";
        if (DateTime.TryParse(last, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var when) && DateTime.UtcNow - when < TimeSpan.FromHours(20))
        {
            // Si ya se encontró una versión nueva, se sigue avisando sin volver a preguntar a internet
            var known = ParseTag(Settings.Get("version-nueva"));
            return IsNewer(known, Current) ? new Release(known!, "v" + known, "") : null;
        }
        return await CheckNowAsync();
    }

    /// <summary>Consulta la última versión publicada. Null si no hay una más nueva o no hay conexión. Llamar desde la ventana (guarda ajustes).</summary>
    public static async Task<Release?> CheckNowAsync()
    {
        LastCheckFailed = false;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Pliego/" + Current);
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            string json = await http.GetStringAsync($"https://api.github.com/repos/{Repository}/releases/latest");
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            bool draft = root.TryGetProperty("draft", out var d) && d.GetBoolean();
            bool pre = root.TryGetProperty("prerelease", out var p) && p.GetBoolean();
            Settings.Set("ultima-comprobacion-version", DateTime.UtcNow.ToString("o"));
            var remote = ParseTag(tag);
            if (draft || pre || !IsNewer(remote, Current))
            {
                Settings.Set("version-nueva", "");
                return null;
            }
            Settings.Set("version-nueva", remote!.ToString());
            return new Release(remote, tag, notes);
        }
        catch (Exception ex)
        {
            LastCheckFailed = true;
            Logger.Info("No se pudo comprobar si hay versión nueva: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Descarga el instalador de la última versión publicada a una carpeta temporal. Comprueba que es un programa
    /// de Windows completo (no una página de error) antes de devolverlo.
    /// </summary>
    public static async Task<string> DownloadInstallerAsync(IProgress<int> progress)
    {
        string folder = Path.Combine(Path.GetTempPath(), "Pliego", "actualizacion");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "PliegoSetup.exe");
        string partial = path + ".descargando";
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Pliego/" + Current);
        using var response = await http.GetAsync(DirectDownload, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        long? total = response.Content.Headers.ContentLength;
        await using (var input = await response.Content.ReadAsStreamAsync())
        await using (var output = File.Create(partial))
        {
            var buffer = new byte[81920];
            long done = 0;
            int read, lastPercent = -1;
            while ((read = await input.ReadAsync(buffer)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read));
                done += read;
                int percent = total is > 0 ? (int)(done * 100 / total.Value) : 0;
                if (percent != lastPercent) progress.Report(lastPercent = percent);
            }
        }
        var info = new FileInfo(partial);
        byte[] head = new byte[2];
        using (var check = File.OpenRead(partial)) check.ReadExactly(head);
        if (info.Length < 1_000_000 || head[0] != (byte)'M' || head[1] != (byte)'Z' || (total is > 0 && info.Length != total))
            throw new InvalidDataException("La descarga no es un instalador válido (está incompleta o no es un programa).");
        File.Move(partial, path, overwrite: true);
        return path;
    }

    /// <summary>Versión que trae un instalador descargado (la de su archivo), o null si no se puede leer.</summary>
    public static Version? InstallerVersion(string path)
    {
        try
        {
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            return ParseTag(info.ProductVersion) ?? (info.FileMajorPart > 0 || info.FileMinorPart > 0
                ? new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) : null);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Resumen corto de las novedades (primeras líneas, sin formato).</summary>
    public static string ShortNotes(string notes, int maxLines = 8)
    {
        var lines = notes.Replace("\r", "").Split('\n')
            .Select(l => l.Replace("**", "").Replace("`", "").Trim())
            .Where(l => l.Length > 0 && !l.StartsWith("Instalar:", StringComparison.OrdinalIgnoreCase))
            .Take(maxLines);
        return string.Join("\n", lines);
    }
}
