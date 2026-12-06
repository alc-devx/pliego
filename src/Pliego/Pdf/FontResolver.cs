using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace Pliego.Pdf;

/// <summary>
/// Relaciona los nombres de fuente de un PDF ("ABCDEF+Calibri-Bold", "ArialMT", "TimesNewRomanPSMT")
/// con las fuentes instaladas en Windows, para editar texto con la misma fuente (como hace Acrobat).
/// </summary>
public static class FontResolver
{
    private static readonly Lazy<Dictionary<string, string>> Installed = new(() =>
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var family in Fonts.SystemFontFamilies)
        {
            foreach (var name in family.FamilyNames.Values)
            {
                map.TryAdd(name, name);
                map.TryAdd(name.Replace(" ", ""), name);
            }
            map.TryAdd(family.Source, family.Source);
            map.TryAdd(family.Source.Replace(" ", ""), family.Source);
        }
        return map;
    });

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Helvetica"] = "Arial",
        ["Helv"] = "Arial",
        ["Times"] = "Times New Roman",
        ["TimesRoman"] = "Times New Roman",
        ["Courier"] = "Courier New",
        ["Symbol"] = "Symbol",
        ["ZapfDingbats"] = "Wingdings",
        // Fuentes libres con las mismas medidas que las de Office (PDF hechos con LibreOffice, Google Docs…)
        ["Carlito"] = "Calibri",
        ["Caladea"] = "Cambria",
        ["LiberationSans"] = "Arial",
        ["Liberation Sans"] = "Arial",
        ["Arimo"] = "Arial",
        ["LiberationSerif"] = "Times New Roman",
        ["Liberation Serif"] = "Times New Roman",
        ["Tinos"] = "Times New Roman",
        ["LiberationMono"] = "Courier New",
        ["Liberation Mono"] = "Courier New",
        ["Cousine"] = "Courier New"
    };

    /// <summary>Familias comunes que se ofrecen en el editor (solo las instaladas).</summary>
    public static IReadOnlyList<string> CommonFamilies { get; } = new[]
        {
            "Arial", "Calibri", "Times New Roman", "Courier New", "Verdana", "Georgia", "Tahoma",
            "Trebuchet MS", "Segoe UI", "Century Gothic", "Garamond", "Book Antiqua"
        }
        .Where(f => Installed.Value.ContainsKey(f))
        .ToArray();

    /// <summary>Separa familia, negrita y cursiva del nombre de fuente del PDF.</summary>
    public static (string Family, bool Bold, bool Italic) Parse(string pdfFontName)
    {
        string name = pdfFontName;
        int plus = name.IndexOf('+');
        if (plus is > 0 and <= 7) name = name[(plus + 1)..];

        string stylePart = "";
        int sep = name.IndexOfAny(new[] { '-', ',' });
        if (sep > 0)
        {
            stylePart = name[(sep + 1)..];
            name = name[..sep];
        }
        string lowerAll = (name + " " + stylePart).ToLowerInvariant();
        bool bold = lowerAll.Contains("bold") || lowerAll.Contains("black") || lowerAll.Contains("heavy") ||
                    lowerAll.Contains("semibold") || lowerAll.Contains("demi");
        bool italic = lowerAll.Contains("italic") || lowerAll.Contains("oblique");

        // Quitar sufijos PostScript habituales y palabras de estilo pegadas al nombre
        name = Regex.Replace(name, "(PSMT|PS|MT)$", "");
        name = Regex.Replace(name, "(Bold|Italic|Oblique|Regular|Roman)+$", "", RegexOptions.IgnoreCase);
        return (name, bold, italic);
    }

    /// <summary>Nombre de la familia instalada en Windows que corresponde a la fuente del PDF (o null).</summary>
    public static string? FindInstalledFamily(string pdfFontName)
    {
        if (string.IsNullOrWhiteSpace(pdfFontName)) return null;
        var (family, _, _) = Parse(pdfFontName);
        if (family.Length == 0) return null;
        if (Aliases.TryGetValue(family, out var alias)) family = alias;
        if (Installed.Value.TryGetValue(family, out var found)) return found;
        // "TimesNewRoman" → "Times New Roman"
        string spaced = Regex.Replace(family, "(?<=[a-z])(?=[A-Z])", " ");
        return Installed.Value.TryGetValue(spaced, out found) ? found : null;
    }

    public static bool IsInstalled(string family) => Installed.Value.ContainsKey(family);

    /// <summary>
    /// Datos del archivo TrueType de una familia instalada y, si es una colección (.ttc), qué fuente de dentro es.
    /// Null si no existe, es OpenType con contornos CFF (.otf) o la licencia de la fuente no permite incrustarla.
    /// </summary>
    public static (byte[] Data, int FaceIndex)? LoadFontFace(string family, bool bold, bool italic)
    {
        try
        {
            if (Glyphs(family, bold, italic) is not { } glyphs) return null;
            if (glyphs.EmbeddingRights is FontEmbeddingRight.RestrictedLicense) return null;
            string path = glyphs.FontUri.LocalPath;
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension != ".ttf" && extension != ".ttc") return null;
            // En una colección, WPF indica qué fuente es con «#n» al final de la dirección del archivo
            int face = 0;
            if (extension == ".ttc" && glyphs.FontUri.Fragment is { Length: > 1 } fragment) int.TryParse(fragment[1..], out face);
            return (File.ReadAllBytes(path), face);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, $"No se pudo cargar la fuente {family}");
            return null;
        }
    }

    public static byte[]? LoadFontFile(string family, bool bold, bool italic) =>
        LoadFontFace(family, bold, italic) is { FaceIndex: 0 } face ? face.Data : null;

    private static readonly Dictionary<string, GlyphTypeface?> GlyphCache = new(StringComparer.OrdinalIgnoreCase);

    private static GlyphTypeface? Glyphs(string family, bool bold, bool italic)
    {
        string key = $"{family}|{bold}|{italic}";
        lock (GlyphCache)
        {
            if (GlyphCache.TryGetValue(key, out var cached)) return cached;
            GlyphTypeface? result = null;
            try
            {
                var typeface = new Typeface(new FontFamily(family), italic ? FontStyles.Italic : FontStyles.Normal,
                    bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
                if (typeface.TryGetGlyphTypeface(out var glyphs)) result = glyphs;
            }
            catch (Exception)
            {
                // familia no disponible
            }
            GlyphCache[key] = result;
            return result;
        }
    }

    /// <summary>¿Tiene esa fuente de Windows un dibujo para esta letra?</summary>
    public static bool Covers(string family, bool bold, bool italic, char c) =>
        c is ' ' or '\n' or '\r' || Glyphs(family, bold, italic)?.CharacterToGlyphMap.ContainsKey(c) == true;

    /// <summary>
    /// Fuentes de Windows de respaldo para letras que la fuente elegida no tiene: símbolos (✓ ✗ → ★), chino,
    /// japonés, coreano, alfabetos de la India, etc. Están en Windows 10 y 11.
    /// </summary>
    private static readonly string[] FallbackFamilies =
    {
        "Segoe UI", "Segoe UI Symbol", "Arial", "Microsoft YaHei", "SimSun", "Yu Gothic", "Malgun Gothic",
        "Nirmala UI", "Ebrima", "Gadugi", "Segoe UI Historic", "Segoe UI Emoji"
    };

    private static readonly Dictionary<char, string?> FallbackCache = new();

    /// <summary>Primera fuente de respaldo instalada que tiene esa letra (null si ninguna).</summary>
    public static string? FallbackFor(char c)
    {
        lock (FallbackCache)
        {
            if (FallbackCache.TryGetValue(c, out var cached)) return cached;
            string? found = FallbackFamilies.FirstOrDefault(f => Installed.Value.ContainsKey(f) && Covers(f, false, false, c));
            FallbackCache[c] = found;
            return found;
        }
    }

    /// <summary>Familia de Windows equivalente a cada una de las fuentes estándar del PDF.</summary>
    public static string WindowsFamilyFor(FontChoice choice) => choice switch
    {
        FontChoice.Serif => "Times New Roman",
        FontChoice.Mono => "Courier New",
        _ => "Arial"
    };

    /// <summary>¿Se puede escribir esta letra con las fuentes estándar del PDF (codificación WinAnsi)?</summary>
    public static bool IsWinAnsi(char c) =>
        c is '\n' or '\r' || (c >= ' ' && c <= '~') || (c >= '\u00A0' && c <= '\u00FF') || WinAnsiExtras.Contains(c);

    private static readonly HashSet<char> WinAnsiExtras = new("€‚ƒ„…†‡ˆ‰Š‹ŒŽ‘’“”•–—˜™š›œžŸ");
}
