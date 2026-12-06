using System.IO.Compression;
using System.Text;

namespace Pliego.Pdf.Low;

public sealed class PdfFormatException : Exception
{
    public PdfFormatException(string message) : base(message) { }
}

/// <summary>
/// Lector de la estructura de un PDF: tablas xref clásicas y en stream, objetos comprimidos
/// en object streams y reconstrucción por escaneo si las tablas están dañadas.
/// No interpreta contenido de páginas (de eso se encarga PDFium).
/// </summary>
public sealed class PdfFileReader
{
    private readonly record struct XrefEntry(int Type, long Offset, int Generation, int StreamNumber, int IndexInStream);

    private readonly Dictionary<int, XrefEntry> _xref = new();
    private readonly Dictionary<int, PdfObj> _cache = new();
    private readonly Dictionary<int, (byte[] Data, int First, Dictionary<int, int> Offsets)> _objectStreams = new();
    private readonly HashSet<int> _resolving = new();
    private Dictionary<int, long>? _scanIndex;

    public PdfFileReader(byte[] data)
    {
        Data = data;
        try
        {
            StartXref = FindStartXref();
            ReadXrefChain(StartXref);
        }
        catch (Exception ex) when (ex is not PdfFormatException)
        {
            Trailer = null;
        }

        if (Trailer is null || Trailer.Get("Root") is null)
            RebuildFromScan();
    }

    public byte[] Data { get; }
    public long StartXref { get; private set; } = -1;
    public PdfDict? Trailer { get; private set; }

    /// <summary>Número de objeto más alto + 1 (para numerar objetos nuevos).</summary>
    public int Size
    {
        get
        {
            int fromTrailer = (Trailer?.Get("Size") as PdfNumber)?.AsInt ?? 0;
            int fromXref = _xref.Count == 0 ? 0 : _xref.Keys.Max() + 1;
            int fromScan = _scanIndex is { Count: > 0 } ? _scanIndex.Keys.Max() + 1 : 0;
            return Math.Max(fromTrailer, Math.Max(fromXref, fromScan));
        }
    }

    /// <summary>Todos los objetos del archivo (los que están en uso), en orden.</summary>
    public IEnumerable<int> ObjectNumbers =>
        _xref.Where(e => e.Value.Type is 1 or 2).Select(e => e.Key)
            .Concat(_scanIndex?.Keys ?? Enumerable.Empty<int>())
            .Where(n => n > 0).Distinct().OrderBy(n => n).ToList();

    public bool IsEncrypted => Trailer?.Get("Encrypt") is not null;

    public PdfDict Catalog =>
        Resolve(Trailer?.Get("Root")) as PdfDict ?? throw new PdfFormatException("No se encuentra el catálogo del PDF.");

    public PdfRef CatalogRef =>
        Trailer?.Get("Root") as PdfRef ?? throw new PdfFormatException("El catálogo del PDF no es un objeto indirecto.");

    public int GetGeneration(int number) => _xref.TryGetValue(number, out var e) && e.Type == 1 ? e.Generation : 0;

    public PdfObj? Resolve(PdfObj? obj, int depth = 0)
    {
        while (obj is PdfRef reference && depth++ < 32)
            obj = GetObject(reference.Number);
        return obj;
    }

    public PdfObj GetObject(int number)
    {
        if (_cache.TryGetValue(number, out var cached)) return cached;
        if (!_resolving.Add(number)) return PdfNull.Instance; // ciclo
        try
        {
            PdfObj result = PdfNull.Instance;
            if (_xref.TryGetValue(number, out var entry))
            {
                if (entry.Type == 1)
                    result = ParseIndirectAt(entry.Offset, number) ?? ParseFromScan(number) ?? PdfNull.Instance;
                else if (entry.Type == 2)
                    result = ReadFromObjectStream(entry.StreamNumber, number) ?? PdfNull.Instance;
            }
            else
            {
                result = ParseFromScan(number) ?? PdfNull.Instance;
            }
            _cache[number] = result;
            return result;
        }
        finally
        {
            _resolving.Remove(number);
        }
    }

    /// <summary>Referencias de todas las páginas en orden.</summary>
    public List<PdfRef> GetPageRefs()
    {
        var pages = new List<PdfRef>();
        var seen = new HashSet<int>();
        if (Catalog.Get("Pages") is PdfRef root) Walk(root, pages, seen);
        return pages;
    }

    private void Walk(PdfRef node, List<PdfRef> pages, HashSet<int> seen)
    {
        if (!seen.Add(node.Number) || seen.Count > 200_000) return;
        if (Resolve(node) is not PdfDict dict) return;
        string? type = dict.GetName("Type");
        if (type == "Pages" || (type is null && dict.Get("Kids") is not null))
        {
            if (Resolve(dict.Get("Kids")) is PdfArray kids)
                foreach (var kid in kids.Items)
                    if (kid is PdfRef kidRef) Walk(kidRef, pages, seen);
        }
        else
        {
            pages.Add(node);
        }
    }

    // ------------------------------------------------------------------ xref

    private long FindStartXref()
    {
        byte[] key = "startxref"u8.ToArray();
        int from = Math.Max(0, Data.Length - 4096);
        for (int i = Data.Length - key.Length; i >= from; i--)
        {
            if (Matches(i, key))
            {
                var lexer = new PdfLexer(Data, i + key.Length);
                if (lexer.ReadObject() is PdfNumber n) return n.AsLong;
            }
        }
        throw new PdfFormatException("No se encuentra 'startxref'.");
    }

    private bool Matches(int at, byte[] key)
    {
        if (at < 0 || at + key.Length > Data.Length) return false;
        for (int k = 0; k < key.Length; k++)
            if (Data[at + k] != key[k]) return false;
        return true;
    }

    private void ReadXrefChain(long offset)
    {
        var visited = new HashSet<long>();
        while (offset > 0 && offset < Data.Length && visited.Add(offset))
        {
            var trailer = ReadXrefSection(offset);
            if (trailer is null) break;
            Trailer ??= trailer;
            offset = (trailer.Get("Prev") as PdfNumber)?.AsLong ?? -1;
        }
    }

    private PdfDict? ReadXrefSection(long offset)
    {
        var lexer = new PdfLexer(Data, (int)offset);
        if (lexer.PeekWord("xref"))
        {
            lexer.Position += 4;
            var pending = new List<(int Number, XrefEntry Entry)>();
            while (true)
            {
                if (lexer.PeekWord("trailer"))
                {
                    lexer.Position += 7;
                    break;
                }
                if (lexer.ReadObject() is not PdfNumber start || lexer.ReadObject() is not PdfNumber count) return null;
                for (int i = 0; i < count.AsInt; i++)
                {
                    var off = lexer.ReadObject() as PdfNumber;
                    var gen = lexer.ReadObject() as PdfNumber;
                    var kind = lexer.ReadObject() as PdfKeyword;
                    if (off is null || gen is null || kind is null) return null;
                    int type = kind.Word == "n" ? 1 : 0;
                    pending.Add((start.AsInt + i, new XrefEntry(type, off.AsLong, gen.AsInt, 0, 0)));
                }
            }

            var trailer = lexer.ReadObject() as PdfDict;
            // Archivos híbridos: el stream de referencias complementa a la tabla clásica
            if (trailer?.Get("XRefStm") is PdfNumber xrefStm) ReadXrefStream(xrefStm.AsLong);
            foreach (var (number, entry) in pending) _xref.TryAdd(number, entry);
            return trailer;
        }

        return ReadXrefStream(offset);
    }

    private PdfDict? ReadXrefStream(long offset)
    {
        if (ParseIndirectAt(offset, -1) is not PdfStream stream) return null;
        var dict = stream.Dict;
        if (dict.GetName("Type") != "XRef") return null;

        byte[] data = Decode(stream);
        if (Resolve(dict.Get("W")) is not PdfArray wArray || wArray.Items.Count < 3) return null;
        int[] w = wArray.Items.Select(i => (i as PdfNumber)?.AsInt ?? 0).ToArray();
        int size = (dict.Get("Size") as PdfNumber)?.AsInt ?? 0;
        var index = Resolve(dict.Get("Index")) as PdfArray;
        var ranges = new List<(int Start, int Count)>();
        if (index is null) ranges.Add((0, size));
        else
            for (int i = 0; i + 1 < index.Items.Count; i += 2)
                ranges.Add(((index.Items[i] as PdfNumber)?.AsInt ?? 0, (index.Items[i + 1] as PdfNumber)?.AsInt ?? 0));

        int rowLength = w[0] + w[1] + w[2];
        int pos = 0;
        foreach (var (start, count) in ranges)
        {
            for (int i = 0; i < count && pos + rowLength <= data.Length; i++)
            {
                long f1 = w[0] == 0 ? 1 : ReadBigEndian(data, pos, w[0]);
                long f2 = ReadBigEndian(data, pos + w[0], w[1]);
                long f3 = ReadBigEndian(data, pos + w[0] + w[1], w[2]);
                pos += rowLength;
                var entry = f1 switch
                {
                    1 => new XrefEntry(1, f2, (int)f3, 0, 0),
                    2 => new XrefEntry(2, 0, 0, (int)f2, (int)f3),
                    _ => new XrefEntry(0, 0, 0, 0, 0)
                };
                _xref.TryAdd(start + i, entry);
            }
        }
        return dict;
    }

    private static long ReadBigEndian(byte[] data, int pos, int length)
    {
        long value = 0;
        for (int i = 0; i < length; i++) value = (value << 8) | data[pos + i];
        return value;
    }

    // ------------------------------------------------------------------ objetos

    /// <summary>Lee "n g obj ... endobj" en un desplazamiento. Devuelve null si no hay un objeto ahí.</summary>
    private PdfObj? ParseIndirectAt(long offset, int expectedNumber)
    {
        if (offset < 0 || offset >= Data.Length) return null;
        var lexer = new PdfLexer(Data, (int)offset);
        if (lexer.ReadObject() is not PdfNumber number || lexer.ReadObject() is not PdfNumber) return null;
        if (lexer.ReadObject() is not PdfKeyword { Word: "obj" }) return null;
        if (expectedNumber >= 0 && number.AsInt != expectedNumber) return null;

        var obj = lexer.ReadObject() ?? PdfNull.Instance;
        if (obj is PdfDict dict && lexer.PeekWord("stream"))
        {
            lexer.Position += 6;
            int start = lexer.Position;
            if (start < Data.Length && Data[start] == 13) start++;
            if (start < Data.Length && Data[start] == 10) start++;
            return new PdfStream(dict, ReadStreamData(dict, start));
        }
        return obj;
    }

    private byte[] ReadStreamData(PdfDict dict, int start)
    {
        long length = -1;
        var lengthObj = dict.Get("Length");
        if (lengthObj is PdfNumber n) length = n.AsLong;
        else if (lengthObj is PdfRef r && !_resolving.Contains(r.Number) && GetObject(r.Number) is PdfNumber rn) length = rn.AsLong;

        if (length >= 0 && start + length <= Data.Length)
        {
            var check = new PdfLexer(Data, (int)(start + length));
            if (check.PeekWord("endstream")) return Data.AsSpan(start, (int)length).ToArray();
        }

        // Longitud incorrecta: buscamos "endstream"
        int end = IndexOf("endstream"u8, start);
        if (end < 0) end = Data.Length;
        int stop = end;
        if (stop > start && Data[stop - 1] == 10) stop--;
        if (stop > start && Data[stop - 1] == 13) stop--;
        return Data.AsSpan(start, stop - start).ToArray();
    }

    private int IndexOf(ReadOnlySpan<byte> pattern, int from)
    {
        int found = Data.AsSpan(from).IndexOf(pattern);
        return found < 0 ? -1 : from + found;
    }

    private PdfObj? ReadFromObjectStream(int streamNumber, int number)
    {
        if (!_objectStreams.TryGetValue(streamNumber, out var objStm))
        {
            if (GetObject(streamNumber) is not PdfStream stream) return null;
            byte[] data = Decode(stream);
            int n = (stream.Dict.Get("N") as PdfNumber)?.AsInt ?? 0;
            int first = (stream.Dict.Get("First") as PdfNumber)?.AsInt ?? 0;
            var offsets = new Dictionary<int, int>();
            var header = new PdfLexer(data, 0, first);
            for (int i = 0; i < n; i++)
            {
                if (header.ReadObject() is not PdfNumber objNum || header.ReadObject() is not PdfNumber objOff) break;
                offsets.TryAdd(objNum.AsInt, objOff.AsInt);
            }
            objStm = (data, first, offsets);
            _objectStreams[streamNumber] = objStm;
        }

        if (!objStm.Offsets.TryGetValue(number, out int offset)) return null;
        return new PdfLexer(objStm.Data, objStm.First + offset).ReadObject();
    }

    /// <summary>Decodifica un stream (FlateDecode con predictores PNG, o sin filtro).</summary>
    public byte[] Decode(PdfStream stream)
    {
        var filterObj = Resolve(stream.Dict.Get("Filter"));
        var filters = filterObj switch
        {
            PdfName name => new List<string> { name.Raw },
            PdfArray array => array.Items.OfType<PdfName>().Select(n => n.Raw).ToList(),
            _ => new List<string>()
        };
        var parmsObj = Resolve(stream.Dict.Get("DecodeParms"));
        byte[] data = stream.Data;

        for (int i = 0; i < filters.Count; i++)
        {
            var parms = parmsObj switch
            {
                PdfDict d => d,
                PdfArray a when i < a.Items.Count => Resolve(a.Items[i]) as PdfDict,
                _ => null
            };
            data = filters[i] switch
            {
                "FlateDecode" or "Fl" => ApplyPredictor(Inflate(data), parms),
                "ASCII85Decode" or "A85" => Ascii85(data),
                "ASCIIHexDecode" or "AHx" => AsciiHex(data),
                _ => throw new PdfFormatException($"Filtro no soportado en la estructura del PDF: {filters[i]}")
            };
        }
        return data;
    }

    private static byte[] Ascii85(byte[] data)
    {
        var output = new List<byte>(data.Length);
        uint tuple = 0;
        int count = 0;
        foreach (byte b in data)
        {
            if (b == (byte)'~') break;
            if (b <= 32) continue;
            if (b == (byte)'z' && count == 0)
            {
                output.AddRange(new byte[4]);
                continue;
            }
            if (b < (byte)'!' || b > (byte)'u') continue;
            tuple = tuple * 85 + (uint)(b - '!');
            if (++count == 5)
            {
                output.Add((byte)(tuple >> 24)); output.Add((byte)(tuple >> 16)); output.Add((byte)(tuple >> 8)); output.Add((byte)tuple);
                tuple = 0;
                count = 0;
            }
        }
        if (count > 1)
        {
            for (int i = count; i < 5; i++) tuple = tuple * 85 + 84;
            for (int i = 0; i < count - 1; i++) output.Add((byte)(tuple >> (24 - 8 * i)));
        }
        return output.ToArray();
    }

    private static byte[] AsciiHex(byte[] data)
    {
        var output = new List<byte>(data.Length / 2);
        int high = -1;
        foreach (byte b in data)
        {
            if (b == (byte)'>') break;
            int v = b >= '0' && b <= '9' ? b - '0' : b >= 'a' && b <= 'f' ? b - 'a' + 10 : b >= 'A' && b <= 'F' ? b - 'A' + 10 : -1;
            if (v < 0) continue;
            if (high < 0) high = v;
            else { output.Add((byte)(high * 16 + v)); high = -1; }
        }
        if (high >= 0) output.Add((byte)(high * 16));
        return output.ToArray();
    }

    private static byte[] Inflate(byte[] data)
    {
        try
        {
            using var input = new MemoryStream(data);
            using var z = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            z.CopyTo(output);
            return output.ToArray();
        }
        catch (InvalidDataException) when (data.Length > 2)
        {
            using var input = new MemoryStream(data, 2, data.Length - 2);
            using var z = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            try { z.CopyTo(output); } catch (InvalidDataException) { }
            return output.ToArray();
        }
    }

    private static byte[] ApplyPredictor(byte[] data, PdfDict? parms)
    {
        int predictor = (parms?.Get("Predictor") as PdfNumber)?.AsInt ?? 1;
        if (predictor < 10) return data;
        int colors = (parms?.Get("Colors") as PdfNumber)?.AsInt ?? 1;
        int bits = (parms?.Get("BitsPerComponent") as PdfNumber)?.AsInt ?? 8;
        int columns = (parms?.Get("Columns") as PdfNumber)?.AsInt ?? 1;
        int bpp = Math.Max(1, colors * bits / 8);
        int rowLength = (colors * bits * columns + 7) / 8;

        var output = new MemoryStream();
        var previous = new byte[rowLength];
        var row = new byte[rowLength];
        int pos = 0;
        while (pos + 1 + rowLength <= data.Length)
        {
            int type = data[pos++];
            Array.Copy(data, pos, row, 0, rowLength);
            pos += rowLength;
            for (int i = 0; i < rowLength; i++)
            {
                int left = i >= bpp ? row[i - bpp] : 0;
                int up = previous[i];
                int upLeft = i >= bpp ? previous[i - bpp] : 0;
                row[i] = type switch
                {
                    1 => (byte)(row[i] + left),
                    2 => (byte)(row[i] + up),
                    3 => (byte)(row[i] + ((left + up) >> 1)),
                    4 => (byte)(row[i] + Paeth(left, up, upLeft)),
                    _ => row[i]
                };
            }
            output.Write(row, 0, rowLength);
            (previous, row) = (row, previous);
        }
        return output.ToArray();
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    // ------------------------------------------------------------------ reconstrucción

    private PdfObj? ParseFromScan(int number)
    {
        _scanIndex ??= BuildScanIndex();
        return _scanIndex.TryGetValue(number, out long offset) ? ParseIndirectAt(offset, number) : null;
    }

    /// <summary>Busca todos los "n g obj" del archivo (el último gana, como en una actualización).</summary>
    private Dictionary<int, long> BuildScanIndex()
    {
        var index = new Dictionary<int, long>();
        var span = Data.AsSpan();
        int pos = 0;
        while (true)
        {
            int found = span[pos..].IndexOf("obj"u8);
            if (found < 0) break;
            int at = pos + found;
            pos = at + 3;
            if (pos < Data.Length && !PdfLexer.IsWhite(Data[pos]) && !PdfLexer.IsDelimiter(Data[pos])) continue;

            int i = at - 1;
            while (i >= 0 && PdfLexer.IsWhite(Data[i])) i--;
            int genEnd = i;
            while (i >= 0 && Data[i] is >= (byte)'0' and <= (byte)'9') i--;
            if (i == genEnd) continue;
            int sep = i;
            while (i >= 0 && PdfLexer.IsWhite(Data[i])) i--;
            if (i == sep) continue;
            int numEnd = i;
            while (i >= 0 && Data[i] is >= (byte)'0' and <= (byte)'9') i--;
            if (i == numEnd) continue;
            if (i >= 0 && !PdfLexer.IsWhite(Data[i]) && !PdfLexer.IsDelimiter(Data[i])) continue;

            string numText = Encoding.ASCII.GetString(Data, i + 1, numEnd - i);
            if (int.TryParse(numText, out int number)) index[number] = i + 1;
        }
        return index;
    }

    private void RebuildFromScan()
    {
        _scanIndex = BuildScanIndex();
        _cache.Clear();
        foreach (var (number, offset) in _scanIndex)
            _xref[number] = new XrefEntry(1, offset, 0, 0, 0);

        // Buscamos un trailer o un xref stream con /Root
        PdfDict? trailer = null;
        int t = Data.AsSpan().LastIndexOf("trailer"u8);
        if (t >= 0) trailer = new PdfLexer(Data, t + 7).ReadObject() as PdfDict;
        if (trailer?.Get("Root") is null)
        {
            foreach (var number in _scanIndex.Keys)
            {
                if (GetObject(number) is PdfStream { } s && s.Dict.GetName("Type") == "XRef" && s.Dict.Get("Root") is not null)
                {
                    trailer = s.Dict;
                    break;
                }
                if (GetObject(number) is PdfDict d && d.GetName("Type") == "Catalog")
                {
                    trailer = new PdfDict();
                    trailer.Set("Root", new PdfRef(number, 0));
                }
            }
        }
        Trailer = trailer ?? throw new PdfFormatException("No se pudo leer la estructura del PDF.");
        StartXref = -1;
    }
}
