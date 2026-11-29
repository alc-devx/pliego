using System.Globalization;
using System.Text;

namespace Pliego.Pdf.Low;

/// <summary>
/// Modelo mínimo de objetos PDF (ISO 32000) para leer la estructura de un archivo
/// y escribir actualizaciones incrementales (necesarias para firmar sin romper firmas previas).
/// </summary>
public abstract class PdfObj
{
    public abstract void WriteTo(PdfWriter writer);
}

public sealed class PdfNull : PdfObj
{
    public static readonly PdfNull Instance = new();
    public override void WriteTo(PdfWriter w) => w.Raw("null");
}

public sealed class PdfBool : PdfObj
{
    public PdfBool(bool value) => Value = value;
    public bool Value { get; }
    public override void WriteTo(PdfWriter w) => w.Raw(Value ? "true" : "false");
}

public sealed class PdfNumber : PdfObj
{
    public PdfNumber(string raw) => Raw = raw;
    public PdfNumber(long value) => Raw = value.ToString(CultureInfo.InvariantCulture);
    public PdfNumber(double value) => Raw = value.ToString("0.####", CultureInfo.InvariantCulture);

    public string Raw { get; }

    public double Value =>
        double.TryParse(Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;

    public long AsLong => (long)Math.Round(Value);
    public int AsInt => (int)Math.Round(Value);

    public override void WriteTo(PdfWriter w) => w.Raw(Raw);
}

public sealed class PdfName : PdfObj
{
    public PdfName(string raw) => Raw = raw;

    /// <summary>Nombre sin la barra inicial, tal como está escrito (con escapes #xx si los hay).</summary>
    public string Raw { get; }

    public override void WriteTo(PdfWriter w) => w.Raw("/" + Raw);
    public override string ToString() => "/" + Raw;
}

public sealed class PdfString : PdfObj
{
    public PdfString(byte[] bytes) => Bytes = bytes;
    public byte[] Bytes { get; }

    /// <summary>Texto UTF-16BE con BOM (para cualquier carácter).</summary>
    public static PdfString FromText(string text)
    {
        var bytes = new List<byte> { 0xFE, 0xFF };
        bytes.AddRange(Encoding.BigEndianUnicode.GetBytes(text));
        return new PdfString(bytes.ToArray());
    }

    public static PdfString FromAscii(string text) => new(Encoding.Latin1.GetBytes(text));

    /// <summary>Decodifica como texto PDF (UTF-16BE con BOM, UTF-8 con BOM o PDFDocEncoding≈Latin-1).</summary>
    public string Text
    {
        get
        {
            if (Bytes.Length >= 2 && Bytes[0] == 0xFE && Bytes[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(Bytes, 2, Bytes.Length - 2);
            if (Bytes.Length >= 3 && Bytes[0] == 0xEF && Bytes[1] == 0xBB && Bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(Bytes, 3, Bytes.Length - 3);
            return Encoding.Latin1.GetString(Bytes);
        }
    }

    public override void WriteTo(PdfWriter w) => w.Raw("<" + Convert.ToHexString(Bytes) + ">");
}

public sealed class PdfArray : PdfObj
{
    public PdfArray() { }
    public PdfArray(IEnumerable<PdfObj> items) => Items.AddRange(items);

    public List<PdfObj> Items { get; } = new();

    public override void WriteTo(PdfWriter w)
    {
        w.Raw("[");
        for (int i = 0; i < Items.Count; i++)
        {
            if (i > 0) w.Raw(" ");
            Items[i].WriteTo(w);
        }
        w.Raw("]");
    }
}

public sealed class PdfDict : PdfObj
{
    private readonly List<KeyValuePair<string, PdfObj>> _entries = new();

    public IReadOnlyList<KeyValuePair<string, PdfObj>> Entries => _entries;

    public PdfObj? Get(string key)
    {
        foreach (var entry in _entries)
            if (entry.Key == key) return entry.Value;
        return null;
    }

    public void Set(string key, PdfObj value)
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].Key == key)
            {
                _entries[i] = new KeyValuePair<string, PdfObj>(key, value);
                return;
            }
        }
        _entries.Add(new KeyValuePair<string, PdfObj>(key, value));
    }

    public void Remove(string key) => _entries.RemoveAll(e => e.Key == key);

    /// <summary>Copia superficial (los valores se comparten).</summary>
    public PdfDict Clone()
    {
        var copy = new PdfDict();
        foreach (var entry in _entries) copy._entries.Add(entry);
        return copy;
    }

    public string? GetName(string key) => (Get(key) as PdfName)?.Raw;

    public override void WriteTo(PdfWriter w)
    {
        w.Raw("<<");
        foreach (var (key, value) in _entries)
        {
            w.Raw("/" + key + " ");
            value.WriteTo(w);
            w.Raw("\n");
        }
        w.Raw(">>");
    }
}

public sealed class PdfRef : PdfObj
{
    public PdfRef(int number, int generation)
    {
        Number = number;
        Generation = generation;
    }

    public int Number { get; }
    public int Generation { get; }

    public override void WriteTo(PdfWriter w) =>
        w.Raw($"{Number.ToString(CultureInfo.InvariantCulture)} {Generation.ToString(CultureInfo.InvariantCulture)} R");
}

public sealed class PdfStream : PdfObj
{
    public PdfStream(PdfDict dict, byte[] data)
    {
        Dict = dict;
        Data = data;
    }

    public PdfDict Dict { get; }

    /// <summary>Datos tal cual están en el archivo (sin decodificar).</summary>
    public byte[] Data { get; }

    public override void WriteTo(PdfWriter w)
    {
        var dict = Dict.Clone();
        dict.Set("Length", new PdfNumber(Data.Length));
        dict.WriteTo(w);
        w.Raw("\nstream\n");
        w.Bytes(Data);
        w.Raw("\nendstream");
    }
}

/// <summary>Palabra clave suelta (obj, endobj, stream, R, xref, trailer...). Solo la usa el lector.</summary>
public sealed class PdfKeyword : PdfObj
{
    public PdfKeyword(string word) => Word = word;
    public string Word { get; }
    public override void WriteTo(PdfWriter w) => w.Raw(Word);
}

/// <summary>Escritor de bytes con posición, para calcular desplazamientos del xref.</summary>
public sealed class PdfWriter
{
    private readonly MemoryStream _stream = new();

    public long Position => _stream.Position;

    public void Raw(string text)
    {
        var bytes = Encoding.Latin1.GetBytes(text);
        _stream.Write(bytes, 0, bytes.Length);
    }

    public void Bytes(byte[] data) => _stream.Write(data, 0, data.Length);

    public byte[] ToArray() => _stream.ToArray();
}
