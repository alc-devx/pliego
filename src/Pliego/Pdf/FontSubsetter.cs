using System.Buffers.Binary;

namespace Pliego.Pdf;

/// <summary>
/// Reduce una fuente TrueType a las letras que se van a usar (como hacen Word o Acrobat al incrustar): se quedan
/// solo esos glifos, numerados seguidos, y se quitan las tablas que un PDF no usa (sustituciones, posicionamiento,
/// firmas digitales de la fuente…). Calibri pasa de ~1,5 MB a unas decenas de KB. Si la fuente no es TrueType con tabla «glyf», se devuelve tal cual.
/// </summary>
public static class FontSubsetter
{
    private static readonly HashSet<string> KeepTables = new(StringComparer.Ordinal)
    {
        "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "glyf", "loca", "cvt ", "fpgm", "prep", "gasp"
    };

    /// <summary>Letras habituales en documentos en español y otros idiomas de Europa occidental.</summary>
    public static IEnumerable<char> CommonLatin()
    {
        for (char c = ' '; c <= '~'; c++) yield return c;
        for (char c = ' '; c <= 'ſ'; c++) yield return c;
        foreach (char c in "€‚„…–—‘’“”•™‹›†‡‰ˆ˜·") yield return c;
    }

    private static int _counter;

    /// <summary>
    /// Etiqueta de 6 letras para el nombre del subconjunto («ABCDEF+Arial», como Word o Acrobat). Cada trozo
    /// incrustado tiene un nombre distinto: si dos trozos de la misma fuente se llamaran igual, PDFium los confunde
    /// y algunas letras salen cambiadas por otras.
    /// </summary>
    private static string NextTag()
    {
        int n = Interlocked.Increment(ref _counter) + Environment.TickCount % 10000 * 37;
        var tag = new char[6];
        for (int i = 0; i < 6; i++) { tag[i] = (char)('A' + Math.Abs(n % 26)); n /= 26; n += i * 7; }
        return new string(tag);
    }

    public static byte[] Subset(byte[] font, IEnumerable<char> characters, int faceIndex = 0, string? familyName = null)
    {
        try
        {
            return SubsetCore(font, characters, faceIndex, familyName) ?? font;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "No se pudo reducir la fuente (se incrusta entera)");
            return font;
        }
    }

    private static byte[]? SubsetCore(byte[] font, IEnumerable<char> characters, int faceIndex, string? familyName)
    {
        var span = font.AsSpan();
        // Colección (.ttc, como las fuentes chinas o japonesas de Windows): se toma la fuente pedida.
        // Las tablas de una colección usan posiciones absolutas dentro del archivo, así que el resto vale igual.
        int directory = 0;
        if (BinaryPrimitives.ReadUInt32BigEndian(span) == 0x74746366 /* 'ttcf' */)
        {
            int fonts = (int)BinaryPrimitives.ReadUInt32BigEndian(span[8..]);
            if (faceIndex < 0 || faceIndex >= fonts) return null;
            directory = (int)BinaryPrimitives.ReadUInt32BigEndian(span[(12 + faceIndex * 4)..]);
        }
        uint version = BinaryPrimitives.ReadUInt32BigEndian(span[directory..]);
        if (version != 0x00010000 && version != 0x74727565 /* 'true' */) return null; // OpenType CFF
        int numTables = BinaryPrimitives.ReadUInt16BigEndian(span[(directory + 4)..]);
        var tables = new Dictionary<string, (int Offset, int Length)>(StringComparer.Ordinal);
        for (int i = 0; i < numTables; i++)
        {
            int record = directory + 12 + i * 16;
            string tag = System.Text.Encoding.ASCII.GetString(font, record, 4);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(span[(record + 8)..]);
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(span[(record + 12)..]);
            if (offset < 0 || length < 0 || offset + length > font.Length) return null;
            tables[tag] = (offset, length);
        }
        foreach (string needed in new[] { "head", "maxp", "loca", "glyf", "cmap", "hmtx", "hhea" })
            if (!tables.ContainsKey(needed)) return null;

        var head = tables["head"];
        int indexToLocFormat = BinaryPrimitives.ReadInt16BigEndian(span[(head.Offset + 50)..]);
        int numGlyphs = BinaryPrimitives.ReadUInt16BigEndian(span[(tables["maxp"].Offset + 4)..]);
        int numHMetrics = BinaryPrimitives.ReadUInt16BigEndian(span[(tables["hhea"].Offset + 34)..]);
        var loca = tables["loca"];
        var glyf = tables["glyf"];
        var hmtx = tables["hmtx"];
        int[] offsets = new int[numGlyphs + 1];
        for (int i = 0; i <= numGlyphs; i++)
            offsets[i] = indexToLocFormat == 0
                ? BinaryPrimitives.ReadUInt16BigEndian(span[(loca.Offset + i * 2)..]) * 2
                : (int)BinaryPrimitives.ReadUInt32BigEndian(span[(loca.Offset + i * 4)..]);

        // Letras pedidas que la fuente tiene → su glifo
        var map = ReadCmap(font, tables["cmap"]);
        var charToOld = new SortedDictionary<int, int>();
        foreach (char c in characters)
            if (map.TryGetValue(c, out int g) && g > 0 && g < numGlyphs) charToOld[c] = g;

        // Numeración nueva: 0 = .notdef, luego los glifos de las letras SEGUIDOS (sin huecos) y al final las piezas
        // de los glifos compuestos. PDFium escribe mal la tabla de anchos /W si hay huecos entre los glifos
        // que corresponden a letras (deja algunas con ancho 1000 y el texto sale con espacios raros).
        var order = new List<int> { 0 };
        var newId = new Dictionary<int, int> { [0] = 0 };
        foreach (int g in charToOld.Values.Distinct().OrderBy(g => g))
        {
            newId[g] = order.Count;
            order.Add(g);
        }
        for (int k = 0; k < order.Count; k++) // las piezas se añaden al final de la lista mientras se recorre
            foreach (int component in Components(span, glyf.Offset + offsets[order[k]], glyf.Offset + offsets[order[k] + 1], numGlyphs))
                if (!newId.ContainsKey(component))
                {
                    newId[component] = order.Count;
                    order.Add(component);
                }
        int count = order.Count;

        // glyf + loca (formato largo) + hmtx con los glifos en el orden nuevo
        using var newGlyf = new MemoryStream();
        var newLoca = new byte[(count + 1) * 4];
        var newHmtx = new byte[count * 4];
        for (int k = 0; k < count; k++)
        {
            int old = order[k];
            BinaryPrimitives.WriteUInt32BigEndian(newLoca.AsSpan(k * 4), (uint)newGlyf.Length);
            int metric = Math.Min(old, numHMetrics - 1);
            ushort advance = BinaryPrimitives.ReadUInt16BigEndian(span[(hmtx.Offset + metric * 4)..]);
            short lsb = old < numHMetrics
                ? BinaryPrimitives.ReadInt16BigEndian(span[(hmtx.Offset + old * 4 + 2)..])
                : BinaryPrimitives.ReadInt16BigEndian(span[(hmtx.Offset + numHMetrics * 4 + (old - numHMetrics) * 2)..]);
            BinaryPrimitives.WriteUInt16BigEndian(newHmtx.AsSpan(k * 4), advance);
            BinaryPrimitives.WriteInt16BigEndian(newHmtx.AsSpan(k * 4 + 2), lsb);
            int length = offsets[old + 1] - offsets[old];
            if (length <= 0) continue;
            byte[] data = font.AsSpan(glyf.Offset + offsets[old], length).ToArray();
            RenumberComponents(data, newId);
            newGlyf.Write(data);
            while (newGlyf.Length % 4 != 0) newGlyf.WriteByte(0);
        }
        BinaryPrimitives.WriteUInt32BigEndian(newLoca.AsSpan(count * 4), (uint)newGlyf.Length);

        var output = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (tag, (offset, length)) in tables)
        {
            if (!KeepTables.Contains(tag)) continue;
            output[tag] = tag switch
            {
                "glyf" => newGlyf.ToArray(),
                "loca" => newLoca,
                "hmtx" => newHmtx,
                "cmap" => BuildCmap(charToOld.ToDictionary(p => p.Key, p => newId[p.Value])),
                "post" => ShortPost(font, offset, length),
                "name" when familyName is not null => BuildName(NextTag() + "+" + new string(familyName.Where(char.IsLetterOrDigit).ToArray()), familyName),
                _ => font.AsSpan(offset, length).ToArray()
            };
        }
        BinaryPrimitives.WriteInt16BigEndian(output["head"].AsSpan(50), 1);           // loca en formato largo
        BinaryPrimitives.WriteUInt32BigEndian(output["head"].AsSpan(8), 0);            // se calcula al final
        BinaryPrimitives.WriteUInt16BigEndian(output["maxp"].AsSpan(4), (ushort)count);
        BinaryPrimitives.WriteUInt16BigEndian(output["hhea"].AsSpan(34), (ushort)count);
        return Assemble(output);
    }

    /// <summary>Glifos que usa un glifo compuesto (por ejemplo «á» = «a» + tilde).</summary>
    private static List<int> Components(ReadOnlySpan<byte> span, int start, int end, int numGlyphs)
    {
        var result = new List<int>();
        if (end - start < 10 || BinaryPrimitives.ReadInt16BigEndian(span[start..]) >= 0) return result;
        int p = start + 10;
        while (p + 4 <= end)
        {
            int flags = BinaryPrimitives.ReadUInt16BigEndian(span[p..]);
            int component = BinaryPrimitives.ReadUInt16BigEndian(span[(p + 2)..]);
            if (component < numGlyphs) result.Add(component);
            p += 4 + ((flags & 0x0001) != 0 ? 4 : 2);
            if ((flags & 0x0008) != 0) p += 2;
            else if ((flags & 0x0040) != 0) p += 4;
            else if ((flags & 0x0080) != 0) p += 8;
            if ((flags & 0x0020) == 0) break;
        }
        return result;
    }

    private static void RenumberComponents(byte[] data, Dictionary<int, int> newId)
    {
        if (data.Length < 10 || BinaryPrimitives.ReadInt16BigEndian(data) >= 0) return;
        int p = 10;
        while (p + 4 <= data.Length)
        {
            int flags = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(p));
            int component = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(p + 2));
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(p + 2), (ushort)newId.GetValueOrDefault(component, 0));
            p += 4 + ((flags & 0x0001) != 0 ? 4 : 2);
            if ((flags & 0x0008) != 0) p += 2;
            else if ((flags & 0x0040) != 0) p += 4;
            else if ((flags & 0x0080) != 0) p += 8;
            if ((flags & 0x0020) == 0) break;
        }
    }

    /// <summary>Tabla cmap nueva (Windows Unicode, formato 4): un tramo por letra.</summary>
    private static byte[] BuildCmap(Dictionary<int, int> charToGlyph)
    {
        var chars = charToGlyph.Keys.Where(c => c < 0xFFFF).OrderBy(c => c).ToList();
        int segments = chars.Count + 1;
        int subLength = 16 + segments * 8;
        var table = new byte[4 + 8 + subLength];
        var t = table.AsSpan();
        BinaryPrimitives.WriteUInt16BigEndian(t, 0);            // versión
        BinaryPrimitives.WriteUInt16BigEndian(t[2..], 1);       // una subtabla
        BinaryPrimitives.WriteUInt16BigEndian(t[4..], 3);       // Windows
        BinaryPrimitives.WriteUInt16BigEndian(t[6..], 1);       // Unicode BMP
        BinaryPrimitives.WriteUInt32BigEndian(t[8..], 12);
        var sub = t[12..];
        int entrySelector = (int)Math.Floor(Math.Log2(segments));
        int searchRange = 2 * (1 << entrySelector);
        BinaryPrimitives.WriteUInt16BigEndian(sub, 4);
        BinaryPrimitives.WriteUInt16BigEndian(sub[2..], (ushort)subLength);
        BinaryPrimitives.WriteUInt16BigEndian(sub[4..], 0);
        BinaryPrimitives.WriteUInt16BigEndian(sub[6..], (ushort)(segments * 2));
        BinaryPrimitives.WriteUInt16BigEndian(sub[8..], (ushort)searchRange);
        BinaryPrimitives.WriteUInt16BigEndian(sub[10..], (ushort)entrySelector);
        BinaryPrimitives.WriteUInt16BigEndian(sub[12..], (ushort)(segments * 2 - searchRange));
        int ends = 14, starts = ends + segments * 2 + 2, deltas = starts + segments * 2, ranges = deltas + segments * 2;
        for (int i = 0; i < segments; i++)
        {
            int c = i < chars.Count ? chars[i] : 0xFFFF;
            int glyph = i < chars.Count ? charToGlyph[c] : 0;
            int delta = i < chars.Count ? (glyph - c) & 0xFFFF : 1;
            BinaryPrimitives.WriteUInt16BigEndian(sub[(ends + i * 2)..], (ushort)c);
            BinaryPrimitives.WriteUInt16BigEndian(sub[(starts + i * 2)..], (ushort)c);
            BinaryPrimitives.WriteUInt16BigEndian(sub[(deltas + i * 2)..], (ushort)delta);
            BinaryPrimitives.WriteUInt16BigEndian(sub[(ranges + i * 2)..], 0);
        }
        return table;
    }

    /// <summary>Tabla «name» mínima: familia, estilo, nombre completo y nombre PostScript (el que usa el PDF).</summary>
    private static byte[] BuildName(string postScript, string family)
    {
        var names = new (int Id, string Text)[] { (1, family), (2, "Regular"), (3, postScript), (4, family), (6, postScript) };
        var strings = names.Select(n => System.Text.Encoding.BigEndianUnicode.GetBytes(n.Text)).ToArray();
        int count = names.Length, stringOffset = 6 + 12 * count;
        var table = new byte[stringOffset + strings.Sum(b => b.Length)];
        var t = table.AsSpan();
        BinaryPrimitives.WriteUInt16BigEndian(t, 0);
        BinaryPrimitives.WriteUInt16BigEndian(t[2..], (ushort)count);
        BinaryPrimitives.WriteUInt16BigEndian(t[4..], (ushort)stringOffset);
        int offset = 0;
        for (int i = 0; i < count; i++)
        {
            var r = t[(6 + i * 12)..];
            BinaryPrimitives.WriteUInt16BigEndian(r, 3);           // Windows
            BinaryPrimitives.WriteUInt16BigEndian(r[2..], 1);      // Unicode BMP
            BinaryPrimitives.WriteUInt16BigEndian(r[4..], 0x0409);
            BinaryPrimitives.WriteUInt16BigEndian(r[6..], (ushort)names[i].Id);
            BinaryPrimitives.WriteUInt16BigEndian(r[8..], (ushort)strings[i].Length);
            BinaryPrimitives.WriteUInt16BigEndian(r[10..], (ushort)offset);
            strings[i].CopyTo(table, stringOffset + offset);
            offset += strings[i].Length;
        }
        return table;
    }

    /// <summary>La tabla «post» con los nombres de todos los glifos ocupa mucho y el PDF no la necesita: versión 3.</summary>
    private static byte[] ShortPost(byte[] font, int offset, int length)
    {
        var post = new byte[32];
        Array.Copy(font, offset, post, 0, Math.Min(32, length));
        BinaryPrimitives.WriteUInt32BigEndian(post, 0x00030000);
        return post;
    }

    private static byte[] Assemble(SortedDictionary<string, byte[]> tables)
    {
        int count = tables.Count;
        int entrySelector = (int)Math.Floor(Math.Log2(count));
        int searchRange = (1 << entrySelector) * 16;
        using var stream = new MemoryStream();
        var header = new byte[12 + count * 16];
        BinaryPrimitives.WriteUInt32BigEndian(header, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), (ushort)count);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(6), (ushort)searchRange);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8), (ushort)entrySelector);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(10), (ushort)(count * 16 - searchRange));
        stream.Write(header);
        int index = 0, headOffset = 0;
        foreach (var (tag, data) in tables)
        {
            int offset = (int)stream.Length;
            if (tag == "head") headOffset = offset;
            var record = header.AsSpan(12 + index * 16);
            System.Text.Encoding.ASCII.GetBytes(tag).CopyTo(record);
            BinaryPrimitives.WriteUInt32BigEndian(record[4..], Checksum(data));
            BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)data.Length);
            stream.Write(data);
            while (stream.Length % 4 != 0) stream.WriteByte(0);
            index++;
        }
        byte[] result = stream.ToArray();
        header.CopyTo(result, 0);
        uint adjustment = unchecked(0xB1B0AFBA - Checksum(result));
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(headOffset + 8), adjustment);
        return result;
    }

    private static uint Checksum(byte[] data)
    {
        uint sum = 0;
        for (int i = 0; i < data.Length; i += 4)
        {
            uint word = 0;
            for (int j = 0; j < 4; j++) word = (word << 8) | (i + j < data.Length ? data[i + j] : 0u);
            sum = unchecked(sum + word);
        }
        return sum;
    }

    /// <summary>Letra → glifo, de la tabla cmap Unicode de Windows (formato 4, o 12 si existe).</summary>
    private static Dictionary<int, int> ReadCmap(byte[] font, (int Offset, int Length) cmap)
    {
        var span = font.AsSpan();
        int count = BinaryPrimitives.ReadUInt16BigEndian(span[(cmap.Offset + 2)..]);
        int best = -1, bestFormat = 0;
        for (int i = 0; i < count; i++)
        {
            int record = cmap.Offset + 4 + i * 8;
            int platform = BinaryPrimitives.ReadUInt16BigEndian(span[record..]);
            int encoding = BinaryPrimitives.ReadUInt16BigEndian(span[(record + 2)..]);
            int sub = cmap.Offset + (int)BinaryPrimitives.ReadUInt32BigEndian(span[(record + 4)..]);
            int format = BinaryPrimitives.ReadUInt16BigEndian(span[sub..]);
            bool unicode = platform == 0 || (platform == 3 && (encoding == 1 || encoding == 10));
            if (!unicode || (format != 4 && format != 12)) continue;
            if (format > bestFormat) { best = sub; bestFormat = format; }
        }
        var map = new Dictionary<int, int>();
        if (best < 0) return map;
        if (bestFormat == 4)
        {
            int segX2 = BinaryPrimitives.ReadUInt16BigEndian(span[(best + 6)..]);
            int ends = best + 14, starts = ends + segX2 + 2, deltas = starts + segX2, ranges = deltas + segX2;
            for (int s = 0; s < segX2 / 2; s++)
            {
                int end = BinaryPrimitives.ReadUInt16BigEndian(span[(ends + s * 2)..]);
                int start = BinaryPrimitives.ReadUInt16BigEndian(span[(starts + s * 2)..]);
                int delta = BinaryPrimitives.ReadInt16BigEndian(span[(deltas + s * 2)..]);
                int rangeOffset = BinaryPrimitives.ReadUInt16BigEndian(span[(ranges + s * 2)..]);
                for (int c = start; c <= end && c != 0xFFFF; c++)
                {
                    int glyph;
                    if (rangeOffset == 0) glyph = (c + delta) & 0xFFFF;
                    else
                    {
                        int at = ranges + s * 2 + rangeOffset + (c - start) * 2;
                        glyph = BinaryPrimitives.ReadUInt16BigEndian(span[at..]);
                        if (glyph != 0) glyph = (glyph + delta) & 0xFFFF;
                    }
                    map[c] = glyph;
                }
            }
        }
        else
        {
            int groups = (int)BinaryPrimitives.ReadUInt32BigEndian(span[(best + 12)..]);
            for (int g = 0; g < groups; g++)
            {
                int at = best + 16 + g * 12;
                int start = (int)BinaryPrimitives.ReadUInt32BigEndian(span[at..]);
                int end = (int)BinaryPrimitives.ReadUInt32BigEndian(span[(at + 4)..]);
                int glyph = (int)BinaryPrimitives.ReadUInt32BigEndian(span[(at + 8)..]);
                for (int c = start; c <= end && c <= 0xFFFF; c++) map[c] = glyph + (c - start);
            }
        }
        return map;
    }
}
