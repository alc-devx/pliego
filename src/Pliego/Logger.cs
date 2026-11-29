namespace Pliego;

/// <summary>Registro sencillo en %LOCALAPPDATA%\Pliego\pliego.log (y junto al .exe en Debug).</summary>
internal static class Logger
{
    private static readonly object Gate = new();

    public static string LogPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pliego", "pliego.log");

    public static void Info(string message) => Write("INFO", message);

    public static void Error(Exception? exception, string context) =>
        Write("ERROR", exception is null ? context : $"{context}: {exception}");

    private static void Write(string level, string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}";
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                File.AppendAllText(LogPath, line);
#if DEBUG
                File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "pliego.log"), line);
#endif
            }
        }
        catch
        {
            // El registro nunca debe tumbar la aplicación
        }
    }
}
