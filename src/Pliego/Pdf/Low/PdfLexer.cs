using System.Text;

namespace Pliego.Pdf.Low;

/// <summary>Analizador léxico/sintáctico de objetos PDF sobre un array de bytes.</summary>
public sealed class PdfLexer
{
    private readonly byte[] _data;
    private readonly int _end;

    public PdfLexer(byte[] data, int position = 0, int end = -1)
    {
        _data = data;
        Position = position;
        _end = end < 0 ? data.Length : Math.Min(end, data.Length);
    }

    public int Position { get; set; }
    public bool AtEnd => Position >= _end;

    public static bool IsWhite(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;

    public static bool IsDelimiter(byte b) =>
        b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}'
            or (byte)'/' or (byte)'%';

    public void SkipWhite()
    {
        while (Position < _end)
        {
            byte b = _data[Position];
            if (IsWhite(b))
            {
                Position++;
            }
            else if (b == '%')
            {
                while (Position < _end && _data[Position] != 10 && _data[Position] != 13) Position++;
            }
            else
            {
                break;
            }
        }
    }

    /// <summary>True si en la posición actual (tras espacios) empieza la palabra indicada.</summary>
    public bool PeekWord(string word)
    {
        SkipWhite();
        if (Position + word.Length > _end) return false;
        for (int i = 0; i < word.Length; i++)
            if (_data[Position + i] != word[i]) return false;
        int after = Position + word.Length;
        return after >= _end || IsWhite(_data[after]) || IsDelimiter(_data[after]);
    }

    /// <summary>Lee el siguiente objeto. Devuelve null al final de los datos.</summary>
    public PdfObj? ReadObject()
    {
        SkipWhite();
        if (Position >= _end) return null;
        byte c = _data[Position];

        switch (c)
        {
            case (byte)'/':
                return ReadName();
            case (byte)'<':
                if (Position + 1 < _end && _data[Position + 1] == '<')
                {
                    Position += 2;
                    return ReadDictionaryBody();
                }
                return ReadHexString();
            case (byte)'[':
                Position++;
                return ReadArrayBody();
            case (byte)'(':
                return ReadLiteralString();
        }

        if (c is >= (byte)'0' and <= (byte)'9' or (byte)'+' or (byte)'-' or (byte)'.')
            return ReadNumberOrReference();

        return ReadKeyword();
    }

    private PdfObj ReadKeyword()
    {
        int start = Position;
        while (Position < _end && !IsWhite(_data[Position]) && !IsDelimiter(_data[Position])) Position++;
        if (Position == start)
        {
            // Delimitador inesperado: lo consumimos para no quedarnos en bucle
            Position++;
            return new PdfKeyword(((char)_data[start]).ToString());
        }
        string word = Encoding.Latin1.GetString(_data, start, Position - start);
        return word switch
        {
            "true" => new PdfBool(true),
            "false" => new PdfBool(false),
            "null" => PdfNull.Instance,
            _ => new PdfKeyword(word)
        };
    }

    private PdfName ReadName()
    {
        Position++; // '/'
        int start = Position;
        while (Position < _end && !IsWhite(_data[Position]) && !IsDelimiter(_data[Position])) Position++;
        return new PdfName(Encoding.Latin1.GetString(_data, start, Position - start));
    }

    private string ReadNumberToken()
    {
        int start = Position;
        while (Position < _end && _data[Position] is >= (byte)'0' and <= (byte)'9' or (byte)'+' or (byte)'-' or (byte)'.')
            Position++;
        return Encoding.Latin1.GetString(_data, start, Position - start);
    }

    private PdfObj ReadNumberOrReference()
    {
        string first = ReadNumberToken();
        if (IsPlainInteger(first))
        {
            int save = Position;
            SkipWhite();
            if (Position < _end && _data[Position] is >= (byte)'0' and <= (byte)'9')
            {
                string second = ReadNumberToken();
                if (IsPlainInteger(second))
                {
                    SkipWhite();
                    if (Position < _end && _data[Position] == 'R' &&
                        (Position + 1 >= _end || IsWhite(_data[Position + 1]) || IsDelimiter(_data[Position + 1])))
                    {
                        Position++;
                        return new PdfRef(int.Parse(first), int.Parse(second));
                    }
                }
            }
            Position = save;
        }
        return new PdfNumber(first.Length == 0 ? "0" : first);
    }

    private static bool IsPlainInteger(string token) =>
        token.Length is > 0 and < 10 && token.All(ch => ch is >= '0' and <= '9');

    private PdfDict ReadDictionaryBody()
    {
        var dict = new PdfDict();
        while (true)
        {
            SkipWhite();
            if (Position >= _end) break;
            if (_data[Position] == '>' && Position + 1 < _end && _data[Position + 1] == '>')
            {
                Position += 2;
                break;
            }
            var key = ReadObject();
            if (key is null) break;
            if (key is not PdfName name) continue; // basura: la ignoramos
            var value = ReadObject();
            if (value is null) break;
            if (value is PdfKeyword { Word: ">" }) break;
            dict.Set(name.Raw, value);
        }
        return dict;
    }

    private PdfArray ReadArrayBody()
    {
        var array = new PdfArray();
        while (true)
        {
            SkipWhite();
            if (Position >= _end) break;
            if (_data[Position] == ']')
            {
                Position++;
                break;
            }
            var item = ReadObject();
            if (item is null) break;
            array.Items.Add(item);
        }
        return array;
    }

    private PdfString ReadHexString()
    {
        Position++; // '<'
        var bytes = new List<byte>();
        int high = -1;
        while (Position < _end)
        {
            byte b = _data[Position++];
            if (b == '>') break;
            int v = HexValue(b);
            if (v < 0) continue;
            if (high < 0)
            {
                high = v;
            }
            else
            {
                bytes.Add((byte)(high * 16 + v));
                high = -1;
            }
        }
        if (high >= 0) bytes.Add((byte)(high * 16));
        return new PdfString(bytes.ToArray());
    }

    private static int HexValue(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
        _ => -1
    };

    private PdfString ReadLiteralString()
    {
        Position++; // '('
        var bytes = new List<byte>();
        int depth = 1;
        while (Position < _end)
        {
            byte b = _data[Position++];
            if (b == '\\')
            {
                if (Position >= _end) break;
                byte e = _data[Position++];
                switch (e)
                {
                    case (byte)'n': bytes.Add(10); break;
                    case (byte)'r': bytes.Add(13); break;
                    case (byte)'t': bytes.Add(9); break;
                    case (byte)'b': bytes.Add(8); break;
                    case (byte)'f': bytes.Add(12); break;
                    case 13:
                        if (Position < _end && _data[Position] == 10) Position++;
                        break;
                    case 10:
                        break;
                    case >= (byte)'0' and <= (byte)'7':
                        int value = e - '0';
                        for (int k = 0; k < 2 && Position < _end && _data[Position] is >= (byte)'0' and <= (byte)'7'; k++)
                            value = value * 8 + (_data[Position++] - '0');
                        bytes.Add((byte)value);
                        break;
                    default:
                        bytes.Add(e);
                        break;
                }
            }
            else if (b == '(')
            {
                depth++;
                bytes.Add(b);
            }
            else if (b == ')')
            {
                depth--;
                if (depth == 0) break;
                bytes.Add(b);
            }
            else
            {
                bytes.Add(b);
            }
        }
        return new PdfString(bytes.ToArray());
    }
}
