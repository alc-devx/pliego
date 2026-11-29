namespace Pliego;

/// <summary>Ajustes sencillos del usuario (%LOCALAPPDATA%\Pliego\ajustes.txt, una línea "clave=valor" por ajuste).</summary>
public static class Settings
{
    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pliego", "ajustes.txt");

    private static Dictionary<string, string>? _values;

    private static Dictionary<string, string> Values
    {
        get
        {
            if (_values is not null) return _values;
            _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(FilePath))
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 0) _values[line[..eq].Trim()] = line[(eq + 1)..].Trim();
                    }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "No se pudieron leer los ajustes");
            }
            return _values;
        }
    }

    public static string? Get(string key) => Values.TryGetValue(key, out var v) ? v : null;

    public static double GetDouble(string key, double fallback) =>
        double.TryParse(Get(key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : fallback;

    public static void Set(string key, string value)
    {
        Values[key] = value;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllLines(FilePath, Values.Select(kv => $"{kv.Key}={kv.Value}"));
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "No se pudieron guardar los ajustes");
        }
    }
}
