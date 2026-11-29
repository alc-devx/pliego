namespace Pliego.Preview;

/// <summary>
/// Registro mínimo de la vista previa (%LOCALAPPDATA%\Pliego\vista-previa.log) para saber qué hace el Explorador
/// con ella si algo va mal. Se recorta solo para no crecer sin fin.
/// </summary>
internal static class PreviewLog
{
    private static readonly object Lock = new();
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pliego", "vista-previa.log");

    public static void Write(string message)
    {
        try
        {
            lock (Lock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 256 * 1024) info.Delete();
                File.AppendAllText(FilePath,
                    $"{DateTime.Now:HH:mm:ss.fff} [{Environment.ProcessId}:{Environment.CurrentManagedThreadId}] {message}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // el registro nunca debe molestar
        }
    }
}
