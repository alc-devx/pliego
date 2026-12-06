using System.Windows;
using System.Windows.Media;
using static Pliego.Pdf.PdfiumNative;

namespace Pliego.Pdf;

public enum TextAlign { Left, Center, Right, Justify }

/// <summary>
/// Un párrafo (o línea suelta) detectado en la página. Coordenadas en puntos PDF salvo
/// <see cref="Bounds"/> y <see cref="EditRect"/>, que van normalizadas (0..1) respecto a la página mostrada.
/// </summary>
public sealed class TextBlockInfo
{
    public int PageIndex { get; init; }
    public int[] ObjectIndices { get; init; } = Array.Empty<int>();
    public string Text { get; init; } = string.Empty;
    public Rect Bounds { get; init; }
    public Rect EditRect { get; init; }
    public Point Origin { get; init; }          // inicio de la línea base de la primera línea
    public double Width { get; init; }          // ancho disponible para recolocar el texto
    public float FontSize { get; init; }
    public double LineSpacing { get; init; }
    public FontChoice Family { get; init; }
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public Color Color { get; init; } = Colors.Black;
    public TextAlign Align { get; init; }
    public int LineCount { get; init; }
    public Vector Ux { get; init; } = new(1, 0);
    public Vector Uy { get; init; } = new(0, 1);

    /// <summary>Nombre de la fuente en el PDF (p. ej. "ABCDEF+Calibri-Bold").</summary>
    public string OriginalFontName { get; init; } = string.Empty;

    /// <summary>Caracteres que ya usa esa fuente en la página (seguro que están en el subconjunto incrustado).</summary>
    public IReadOnlySet<char> OriginalChars { get; init; } = new HashSet<char>();

    /// <summary>Objeto de texto principal del bloque (para reutilizar su fuente).</summary>
    public int MainObjectIndex { get; init; } = -1;

    /// <summary>Familia equivalente instalada en Windows (null si no hay).</summary>
    public string? InstalledFamily { get; init; }

    /// <summary>True si el texto extraído no es legible (fuente sin mapa Unicode).</summary>
    public bool Unreadable { get; init; }

    /// <summary>Qué objeto de la página escribe cada trozo de <see cref="Text"/> (para editar sin perder el formato).</summary>
    public IReadOnlyList<TextSpan> Spans { get; init; } = Array.Empty<TextSpan>();

    /// <summary>Letras disponibles en cada fuente de la página (por nombre de fuente del PDF).</summary>
    public IReadOnlyDictionary<string, HashSet<char>> CharsByFont { get; init; } = new Dictionary<string, HashSet<char>>();
}

/// <summary>Trozo del texto de un bloque escrito por un único objeto de la página (misma fuente, tamaño y color).</summary>
public sealed record TextSpan(int ObjectIndex, int Start, int Length, int Line, string FontName, bool Horizontal);

/// <summary>Cómo escribir un bloque de texto: se recoloca en líneas dentro de <see cref="Width"/>.</summary>
public sealed record TextLayout(
    string Text,
    Point Origin,
    double Width,
    float FontSize,
    double LineSpacing,
    FontChoice Family,
    bool Bold,
    bool Italic,
    Color Color,
    TextAlign Align,
    Vector Ux,
    Vector Uy,
    string? SystemFamily = null,
    bool KeepOriginalFont = false,
    int OriginalObjectIndex = -1,
    IReadOnlySet<char>? OriginalChars = null,
    string? OriginalFontName = null);

/// <summary>Detección de párrafos y escritura de texto recolocado ("editar como en Word").</summary>
public sealed partial class PdfDocument
{
    private sealed class Piece
    {
        public int Index;
        public string Text = "";
        public double L, B, R, T;
        public double X, Y;        // origen de la línea base
        public double Size;        // tamaño efectivo en puntos
        public bool Axis;          // texto horizontal sin girar
        public Vector Ux = new(1, 0), Uy = new(0, 1);
        public FontChoice Family;
        public bool Bold, Italic;
        public Color Color;
        public string FontName = "";
    }

    private sealed class Line
    {
        public readonly List<Piece> Pieces = new();
        public double L, R, Baseline, Size;
        public double X;            // origen (no el borde del glifo) del primer trozo
        public string Text = "";
        public readonly List<(Piece Piece, int Start, int Length)> Spans = new();
        public Piece Main => Pieces.OrderByDescending(p => p.Text.Length).First();
    }

    /// <summary>Detecta los bloques de texto (párrafos) de una página.</summary>
    public List<TextBlockInfo> GetTextBlocks(int pageIndex)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            IntPtr textPage = FPDFText_LoadPage(page);
            try
            {
                var pieces = new List<Piece>();
                var blanks = new List<Piece>();
                int count = FPDFPage_CountObjects(page);
                for (int i = 0; i < count; i++)
                {
                    IntPtr obj = FPDFPage_GetObject(page, i);
                    if (FPDFPageObj_GetType(obj) != FPDF_PAGEOBJ_TEXT) continue;
                    if (FPDFPageObj_GetBounds(obj, out float l, out float b, out float r, out float t) == 0) continue;
                    FPDFPageObj_GetMatrix(obj, out FS_MATRIX m);
                    if (FPDFTextObj_GetFontSize(obj, out float size) == 0 || size <= 0) size = 1;

                    double scaleX = Math.Sqrt(m.A * m.A + m.B * m.B);
                    double scaleY = Math.Sqrt(m.C * m.C + m.D * m.D);
                    if (scaleX < 1e-6 || scaleY < 1e-6) continue;

                    var piece = new Piece
                    {
                        Index = i,
                        Text = ReadText(obj, textPage),
                        L = l, B = b, R = r, T = t,
                        X = m.E, Y = m.F,
                        Size = size * scaleY,
                        Axis = Math.Abs(m.B) < 1e-3 * scaleX && Math.Abs(m.C) < 1e-3 * scaleY && m.A > 0 && m.D > 0,
                        Ux = new Vector(m.A / scaleX, m.B / scaleX),
                        Uy = new Vector(m.C / scaleY, m.D / scaleY)
                    };
                    if (piece.Size < 0.5) piece.Size = Math.Max(1, t - b);

                    IntPtr font = FPDFTextObj_GetFont(obj);
                    int flags = font == IntPtr.Zero ? -1 : FPDFFont_GetFlags(font);
                    int weight = font == IntPtr.Zero ? -1 : FPDFFont_GetWeight(font);
                    string name = font == IntPtr.Zero ? string.Empty : ReadFontName(font);
                    piece.FontName = name;
                    (piece.Family, piece.Bold, piece.Italic) = DescribeFont(flags, weight, name);
                    piece.Color = FPDFPageObj_GetFillColor(obj, out uint cr, out uint cg, out uint cb, out _) != 0
                        ? Color.FromRgb((byte)cr, (byte)cg, (byte)cb)
                        : Colors.Black;

                    if (string.IsNullOrWhiteSpace(piece.Text)) blanks.Add(piece);
                    else pieces.Add(piece);
                }

                var blocks = new List<TextBlockInfo>();
                float pageWidth = FPDF_GetPageWidthF(page);
                var charsByFont = new Dictionary<string, HashSet<char>>();
                foreach (var p in pieces)
                {
                    if (!charsByFont.TryGetValue(p.FontName, out var set)) charsByFont[p.FontName] = set = new HashSet<char>();
                    foreach (char ch in p.Text) set.Add(ch);
                }
                int rotation = FPDFPage_GetRotation(page);

                // Texto girado o inclinado: cada trozo es un bloque independiente
                foreach (var p in pieces.Where(p => !p.Axis))
                {
                    blocks.Add(new TextBlockInfo
                    {
                        PageIndex = pageIndex,
                        ObjectIndices = new[] { p.Index },
                        Text = p.Text.Trim(),
                        Bounds = NormalizedBounds(page, p.L, p.B, p.R, p.T),
                        EditRect = NormalizedBounds(page, p.L, p.B, p.R, p.T),
                        Origin = new Point(p.X, p.Y),
                        Width = Math.Max(p.R - p.L, p.Size * 4) * 1.5,
                        FontSize = (float)p.Size,
                        LineSpacing = p.Size * 1.2,
                        Family = p.Family, Bold = p.Bold, Italic = p.Italic, Color = p.Color,
                        Align = TextAlign.Left,
                        LineCount = 1,
                        Ux = p.Ux, Uy = p.Uy,
                        OriginalFontName = p.FontName,
                        OriginalChars = charsByFont.GetValueOrDefault(p.FontName) ?? new HashSet<char>(),
                        MainObjectIndex = p.Index,
                        InstalledFamily = FontResolver.FindInstalledFamily(p.FontName),
                        Unreadable = IsUnreadable(p.Text)
                    });
                }

                var lines = BuildLines(pieces.Where(p => p.Axis));
                foreach (var group in BuildParagraphs(lines))
                    blocks.Add(MakeBlock(page, pageIndex, group, blanks, rotation == 0 ? pageWidth : 0, charsByFont));

                return blocks;
            }
            finally
            {
                if (textPage != IntPtr.Zero) FPDFText_ClosePage(textPage);
                FPDF_ClosePage(page);
            }
        }
    }

    private static List<Line> BuildLines(IEnumerable<Piece> pieces)
    {
        var lines = new List<Line>();
        foreach (var p in pieces.OrderByDescending(p => p.Y).ThenBy(p => p.L))
        {
            Line? target = null;
            foreach (var line in lines)
            {
                double tolerance = 0.35 * Math.Min(line.Size, p.Size);
                if (Math.Abs(line.Baseline - p.Y) > tolerance) continue;
                double gap = 1.6 * Math.Max(line.Size, p.Size);
                if (p.L <= line.R + gap && p.R >= line.L - gap)
                {
                    target = line;
                    break;
                }
            }
            if (target is null)
            {
                target = new Line { L = p.L, R = p.R, Baseline = p.Y, Size = p.Size };
                lines.Add(target);
            }
            target.Pieces.Add(p);
            target.L = Math.Min(target.L, p.L);
            target.R = Math.Max(target.R, p.R);
        }

        foreach (var line in lines)
        {
            line.Pieces.Sort((a, b) => a.L.CompareTo(b.L));
            line.X = line.Pieces[0].X;
            var main = line.Main;
            line.Size = main.Size;
            line.Baseline = main.Y;
            var text = new System.Text.StringBuilder();
            Piece? previous = null;
            var starts = new List<(Piece, int)>();
            foreach (var p in line.Pieces)
            {
                if (previous is not null && p.L - previous.R > 0.15 * line.Size &&
                    !previous.Text.EndsWith(' ') && !p.Text.StartsWith(' '))
                    text.Append(' ');
                starts.Add((p, text.Length));
                text.Append(p.Text);
                previous = p;
            }
            string raw = text.ToString().Replace("\r", " ").Replace("\n", " ");
            line.Text = raw.Trim();
            int lead = raw.Length - raw.TrimStart().Length;
            foreach (var (p, start) in starts)
            {
                int from = Math.Max(0, start - lead);
                int to = Math.Min(line.Text.Length, start - lead + p.Text.Length);
                if (to > from) line.Spans.Add((p, from, to - from));
            }
        }
        return lines;
    }

    private static List<List<Line>> BuildParagraphs(List<Line> lines)
    {
        var ordered = lines.OrderByDescending(l => l.Baseline).ThenBy(l => l.L).ToList();
        var used = new HashSet<Line>();
        var paragraphs = new List<List<Line>>();

        foreach (var first in ordered)
        {
            if (!used.Add(first)) continue;
            var block = new List<Line> { first };
            double? spacing = null;

            while (true)
            {
                var current = block[^1];
                double blockL = block.Count > 1 ? block.Skip(1).Min(l => l.L) : first.L;
                double blockR = block.Max(l => l.R);
                double size = current.Size;
                Line? best = null;

                foreach (var candidate in ordered)
                {
                    if (used.Contains(candidate) || candidate.Baseline >= current.Baseline) continue;
                    double delta = current.Baseline - candidate.Baseline;
                    if (delta < 0.8 * size || delta > 2.0 * size) continue;
                    if (Math.Abs(candidate.Size - size) > 0.15 * size) continue;
                    if (candidate.Main.Bold != first.Main.Bold) continue;
                    if (spacing is { } s && Math.Abs(delta - s) > 0.3 * size) continue;
                    if (candidate.L >= blockR + 0.5 * size || candidate.R <= blockL - 0.5 * size) continue;
                    bool aligned = Math.Abs(candidate.L - blockL) < 2.5 * size ||
                                   Math.Abs(candidate.R - blockR) < 1.0 * size ||
                                   Math.Abs((candidate.L + candidate.R) / 2 - (blockL + blockR) / 2) < 1.0 * size;
                    if (!aligned) continue;
                    if (best is null || candidate.Baseline > best.Baseline) best = candidate;
                }

                if (best is null) break;
                spacing ??= current.Baseline - best.Baseline;
                block.Add(best);
                used.Add(best);
            }
            paragraphs.Add(block);
        }
        return paragraphs;
    }

    private static bool IsUnreadable(string text) =>
        text.Length > 0 && (text.Count(c => c == '\uFFFD' || (c < 32 && c != '\n' && c != '\r' && c != '\t')) > text.Length / 10.0);

    private static TextBlockInfo MakeBlock(IntPtr page, int pageIndex, List<Line> lines, List<Piece> blanks, double pageWidth,
        Dictionary<string, HashSet<char>> charsByFont)
    {
        var first = lines[0];
        var main = first.Main;
        double size = first.Size;
        double minL = lines.Min(l => l.L);
        double maxR = lines.Max(l => l.R);
        double top = lines.Max(l => l.Pieces.Max(p => p.T));
        double bottom = lines.Min(l => l.Pieces.Min(p => p.B));
        double spacing = lines.Count > 1 ? (first.Baseline - lines[^1].Baseline) / (lines.Count - 1) : size * 1.2;

        // Texto: une líneas; si una línea acaba en guion, se une sin espacio
        var text = new System.Text.StringBuilder();
        var spans = new List<TextSpan>();
        for (int i = 0; i < lines.Count; i++)
        {
            string t = lines[i].Text;
            if (i > 0)
            {
                if (text.Length > 0 && text[^1] == '-' && t.Length > 0 && char.IsLower(t[0]))
                {
                    text.Length--;
                    // el guion era el final del último trozo de la línea anterior
                    if (spans.Count > 0 && spans[^1].Start + spans[^1].Length > text.Length)
                        spans[^1] = spans[^1] with { Length = Math.Max(0, text.Length - spans[^1].Start) };
                }
                else text.Append(' ');
            }
            int offset = text.Length;
            foreach (var (piece, start, length) in lines[i].Spans)
                spans.Add(new TextSpan(piece.Index, offset + start, length, i, piece.FontName, piece.Axis));
            text.Append(t);
        }

        // Alineación
        TextAlign align = TextAlign.Left;
        double tol = 0.6 * size;
        if (lines.Count >= 2)
        {
            var body = lines.Skip(1).ToList();
            bool lefts = body.All(l => Math.Abs(l.L - body[0].L) < tol) && (Math.Abs(first.L - body[0].L) < 3 * size);
            var notLast = lines.Take(lines.Count - 1).ToList();
            bool rights = notLast.All(l => Math.Abs(l.R - maxR) < tol);
            bool centers = lines.All(l => Math.Abs((l.L + l.R) / 2 - (minL + maxR) / 2) < tol);
            if (lefts && rights && lines.Count >= 2 && lines[^1].R < maxR - tol) align = TextAlign.Justify;
            else if (lefts) align = TextAlign.Left;
            else if (lines.All(l => Math.Abs(l.R - maxR) < tol)) align = TextAlign.Right;
            else if (centers) align = TextAlign.Center;
        }
        else if (pageWidth > 0)
        {
            double center = (first.L + first.R) / 2;
            if (Math.Abs(center - pageWidth / 2) < pageWidth * 0.03 && first.L > pageWidth * 0.15) align = TextAlign.Center;
        }

        // Ancho para recolocar. Una línea suelta puede crecer hasta el margen.
        double originX = align is TextAlign.Left or TextAlign.Justify
            ? (lines.Count > 1 ? lines.Skip(1).Min(l => l.X) : first.X)
            : minL;
        double width = maxR - originX;
        if (lines.Count == 1 && pageWidth > 0)
        {
            double margin = Math.Min(Math.Max(36, originX), 72);
            switch (align)
            {
                case TextAlign.Center:
                    double center = (minL + maxR) / 2;
                    double half = Math.Max((maxR - minL) / 2, Math.Min(center, pageWidth - center) - margin);
                    originX = center - half;
                    width = 2 * half;
                    break;
                default:
                    width = Math.Max(maxR - originX, pageWidth - originX - margin);
                    break;
            }
        }
        width = Math.Max(width, size * 2);

        // Objetos de solo espacios dentro del bloque: también se eliminan al reescribir
        var indices = lines.SelectMany(l => l.Pieces).Select(p => p.Index).ToList();
        indices.AddRange(blanks.Where(b => b.L >= minL - size && b.R <= maxR + size && b.B >= bottom - size && b.T <= top + size)
            .Select(b => b.Index));

        // El primer renglón puede tener sangría: el texto nuevo empieza en la línea base del primero
        var origin = new Point(originX, first.Baseline);
        double editTop = first.Baseline + size * 0.95;
        double editBottom = Math.Min(bottom, lines[^1].Baseline - size * 0.3);

        return new TextBlockInfo
        {
            PageIndex = pageIndex,
            ObjectIndices = indices.Distinct().ToArray(),
            Text = text.ToString(),
            Bounds = NormalizedBounds(page, minL, bottom, maxR, top),
            EditRect = NormalizedBounds(page, originX, editBottom, originX + width, Math.Max(top, editTop)),
            Origin = origin,
            Width = width,
            FontSize = (float)size,
            LineSpacing = spacing,
            Family = main.Family,
            Bold = main.Bold,
            Italic = main.Italic,
            Color = main.Color,
            Align = align,
            LineCount = lines.Count,
            OriginalFontName = main.FontName,
            OriginalChars = charsByFont.GetValueOrDefault(main.FontName) ?? new HashSet<char>(),
            MainObjectIndex = main.Index,
            InstalledFamily = FontResolver.FindInstalledFamily(main.FontName),
            Unreadable = IsUnreadable(text.ToString()),
            Spans = spans.Where(sp => sp.Length > 0).ToList(),
            CharsByFont = charsByFont
        };
    }

    /// <summary>
    /// Borra los objetos indicados y escribe el texto nuevo recolocado en líneas.
    /// Con <paramref name="removeIndices"/> vacío solo añade texto.
    /// </summary>
    /// <returns>Descripción de la fuente usada (para informar al usuario).</returns>
    public string ReplaceTextBlock(int pageIndex, IReadOnlyList<int> removeIndices, TextLayout layout)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            try
            {
                // Primero se escribe el texto nuevo (los objetos se añaden al final, así los índices
                // antiguos siguen valiendo y la fuente original sigue viva mientras la usamos).
                string used = string.Empty;
                if (!string.IsNullOrWhiteSpace(layout.Text)) used = WriteLayout(page, layout);

                foreach (int index in removeIndices.Distinct().OrderByDescending(i => i))
                {
                    IntPtr obj = FPDFPage_GetObject(page, index);
                    if (obj == IntPtr.Zero || FPDFPageObj_GetType(obj) != FPDF_PAGEOBJ_TEXT) continue;
                    FPDFPage_RemoveObject(page, obj);
                    FPDFPageObj_Destroy(obj);
                }
                FPDFPage_GenerateContent(page);
                Touch();
                return used;
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Calcula cómo quedarían las líneas (para pruebas y para avisar si el texto crece).</summary>
    public int CountLayoutLines(TextLayout layout, int pageIndex)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(pageIndex);
            var (font, close, description) = ResolveFont(page, layout);
            try
            {
                var primary = MeasureWith(font, layout.FontSize);
                var covers = CoverageOf(description, layout);
                double measure(string w) => SplitByFont(w, font, covers, layout).Sum(r => (r.Font == font ? primary : MeasureWith(r.Font, layout.FontSize))(r.Text));
                return BreakLines(layout, measure, SpaceWidth(layout, primary)).Count;
            }
            finally
            {
                if (close) FPDFFont_Close(font);
                FPDF_ClosePage(page);
            }
        }
    }

    // Fuentes del sistema ya incrustadas en este documento (se reutilizan para no duplicarlas)
    // Se incrusta solo un trozo de la fuente (las letras habituales y las del texto); si luego hace falta una
    // letra que no estaba, se incrusta otro trozo más grande.
    private readonly Dictionary<string, IntPtr> _systemFonts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<char>> _systemFontCoverage = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="commonLatin">Incluir siempre las letras latinas habituales (para la fuente principal: así se
    /// puede seguir escribiendo sin volver a incrustarla). Las de respaldo solo llevan lo que dibujan: pesan mucho menos.</param>
    private IntPtr GetSystemFont(string family, bool bold, bool italic, string text, bool commonLatin = true)
    {
        string key = $"{family}|{bold}|{italic}";
        bool covered = _systemFontCoverage.TryGetValue(key, out var coverage) &&
                       text.All(c => c is '\n' or '\r' || coverage.Contains(c));
        if (_systemFonts.TryGetValue(key, out var cached) && (cached == IntPtr.Zero || covered)) return cached;
        IntPtr handle = IntPtr.Zero;
        if (FontResolver.LoadFontFace(family, bold, italic) is { } face)
        {
            // (el espacio siempre: tras cada palabra se escribe con la fuente de su última letra)
            var wanted = commonLatin ? new HashSet<char>(FontSubsetter.CommonLatin()) : new HashSet<char> { ' ' };
            if (coverage is not null) wanted.UnionWith(coverage);
            wanted.UnionWith(text.Where(c => c is not ('\n' or '\r')));
            byte[] subset = FontSubsetter.Subset(face.Data, wanted, face.FaceIndex, family);
            bool collection = subset.Length > 4 && subset[0] == 't' && subset[1] == 't' && subset[2] == 'c' && subset[3] == 'f';
            if (!collection) handle = FPDFText_LoadFont(_doc, subset, (uint)subset.Length, FPDF_FONT_TRUETYPE, 1);
            _systemFontCoverage[key] = wanted;
        }
        // La fuente anterior puede seguir usada por otros textos: no se cierra hasta cerrar el documento
        if (cached != IntPtr.Zero && handle != IntPtr.Zero) _retiredSystemFonts.Add(cached);
        _systemFonts[key] = handle;
        return handle;
    }

    private readonly List<IntPtr> _retiredSystemFonts = new();

    private const string SystemFontSuffix = " (fuente de Windows incrustada)";

    /// <summary>
    /// Trozos de una palabra con la fuente que puede dibujar cada uno: la principal y, para las letras que no tiene,
    /// una fuente de respaldo de Windows (símbolos, chino…). Así ninguna letra sale como «ÿ» o como un cuadro vacío.
    /// </summary>
    private List<(string Text, IntPtr Font)> SplitByFont(string word, IntPtr primary, Func<char, bool> primaryCovers, TextLayout layout)
    {
        var runs = new List<(string Text, IntPtr Font)>();
        var current = new System.Text.StringBuilder();
        IntPtr currentFont = primary;
        foreach (char c in word)
        {
            IntPtr font = primary;
            if (!primaryCovers(c) && FontResolver.FallbackFor(c) is { } fallback)
            {
                // Se pide para todo el texto de una vez (un solo trozo de la fuente de respaldo por párrafo), pero solo
                // con las letras que dibuja ella
                string needed = new(layout.Text.Where(ch => !primaryCovers(ch) && FontResolver.FallbackFor(ch) == fallback).Distinct().ToArray());
                IntPtr alt = GetSystemFont(fallback, false, false, needed, commonLatin: false);
                if (alt != IntPtr.Zero) font = alt;
            }
            if (font != currentFont && current.Length > 0)
            {
                runs.Add((current.ToString(), currentFont));
                current.Clear();
            }
            currentFont = font;
            current.Append(c);
        }
        if (current.Length > 0) runs.Add((current.ToString(), currentFont));
        return runs;
    }

    /// <summary>Qué letras sabe dibujar la fuente principal elegida para este texto.</summary>
    private static Func<char, bool> CoverageOf(string description, TextLayout layout)
    {
        if (description.StartsWith("la fuente original", StringComparison.Ordinal) && layout.OriginalChars is { } chars)
            return c => c == ' ' || chars.Contains(c);
        if (description.EndsWith(SystemFontSuffix, StringComparison.Ordinal))
        {
            string family = description[..^SystemFontSuffix.Length];
            return c => FontResolver.Covers(family, layout.Bold, layout.Italic, c);
        }
        return FontResolver.IsWinAnsi;
    }

    /// <summary>
    /// Elige la fuente para escribir: 1) la original del PDF si ya contiene todas las letras;
    /// 2) la misma familia instalada en Windows (se incrusta); 3) una de las 14 estándar.
    /// </summary>
    private (IntPtr Font, bool Close, string Description) ResolveFont(IntPtr page, TextLayout layout)
    {
        if (layout.KeepOriginalFont && layout.OriginalObjectIndex >= 0 && layout.OriginalChars is { } chars)
        {
            IntPtr obj = FPDFPage_GetObject(page, layout.OriginalObjectIndex);
            if (obj != IntPtr.Zero && FPDFPageObj_GetType(obj) == FPDF_PAGEOBJ_TEXT)
            {
                IntPtr original = FPDFTextObj_GetFont(obj);
                bool allPresent = layout.Text.All(c => c is ' ' or '\n' or '\r' || chars.Contains(c));
                if (original != IntPtr.Zero && allPresent)
                    return (original, false, "la fuente original del documento");
            }
        }

        string? family = layout.SystemFamily;
        if (family is null && layout.KeepOriginalFont && layout.OriginalFontName is { Length: > 0 } name)
            family = FontResolver.FindInstalledFamily(name);
        if (family is not null)
        {
            IntPtr system = GetSystemFont(family, layout.Bold, layout.Italic, layout.Text);
            if (system != IntPtr.Zero) return (system, false, family + SystemFontSuffix);
        }

        // Las fuentes estándar del PDF solo tienen las letras de Europa occidental: si hacen falta otras (Ж, →, ✓…),
        // se usa la equivalente de Windows (Arial, Times New Roman, Courier New) incrustada en parte
        if (layout.Text.Any(c => !FontResolver.IsWinAnsi(c)))
        {
            string windows = FontResolver.WindowsFamilyFor(layout.Family);
            IntPtr system = GetSystemFont(windows, layout.Bold, layout.Italic, layout.Text);
            if (system != IntPtr.Zero) return (system, false, windows + SystemFontSuffix);
        }
        string standard = StandardFontName(layout.Family, layout.Bold, layout.Italic);
        IntPtr font = FPDFText_LoadStandardFont(_doc, standard);
        if (font == IntPtr.Zero) throw new InvalidOperationException("No se pudo cargar la fuente " + standard);
        return (font, true, standard + " (fuente estándar sustituta)");
    }

    private static double SpaceWidth(TextLayout layout, Func<string, double> measure)
    {
        // Muchas fuentes incrustadas por Word no incluyen el espacio: se calcula aparte
        if (layout.OriginalChars is { } chars && layout.KeepOriginalFont && !chars.Contains(' '))
            return layout.FontSize * 0.26;
        double w = measure("n n") - measure("nn");
        return w > layout.FontSize * 0.1 && w < layout.FontSize ? w : layout.FontSize * 0.26;
    }

    private string WriteLayout(IntPtr page, TextLayout layout)
    {
        var (font, close, description) = ResolveFont(page, layout);
        try
        {
            var primaryMeasure = MeasureWith(font, layout.FontSize);
            var covers = CoverageOf(description, layout);
            var measurers = new Dictionary<IntPtr, Func<string, double>> { [font] = primaryMeasure };
            Func<string, double> MeasureOf(IntPtr f) =>
                measurers.TryGetValue(f, out var m) ? m : measurers[f] = MeasureWith(f, layout.FontSize);
            var runCache = new Dictionary<string, List<(string Text, IntPtr Font)>>();
            List<(string Text, IntPtr Font)> RunsOf(string w) =>
                runCache.TryGetValue(w, out var r) ? r : runCache[w] = SplitByFont(w, font, covers, layout);
            double measure(string w) => RunsOf(w).Sum(r => MeasureOf(r.Font)(r.Text));
            double space = SpaceWidth(layout, primaryMeasure);
            bool usesOriginal = description.StartsWith("la fuente original", StringComparison.Ordinal);
            bool fontHasSpace = !usesOriginal || layout.OriginalChars?.Contains(' ') == true;
            var ux = layout.Ux;
            var uy = layout.Uy;
            double y = 0;

            foreach (var line in BreakLines(layout, measure, space))
            {
                if (line.Words.Count > 0)
                {
                    var widths = line.Words.Select(measure).ToList();
                    double natural = widths.Sum() + space * (line.Words.Count - 1);
                    double gap = space;
                    double x = layout.Align switch
                    {
                        TextAlign.Center => (layout.Width - natural) / 2,
                        TextAlign.Right => layout.Width - natural,
                        _ => 0
                    };
                    if (layout.Align == TextAlign.Justify && !line.LastOfParagraph && line.Words.Count > 1)
                    {
                        double justified = (layout.Width - widths.Sum()) / (line.Words.Count - 1);
                        if (justified >= space * 0.5 && justified <= space * 4) gap = justified;
                    }
                    x = Math.Max(0, x);
                    // Cada palabra es un objeto (no depende de que la fuente tenga el espacio ni del ancho de este).
                    // Si la fuente tiene el espacio, se escribe detrás de cada palabra: así, al copiar o buscar, las
                    // palabras salen separadas en cualquier lector (si no, cada programa adivina por la distancia).
                    for (int i = 0; i < line.Words.Count; i++)
                    {
                        bool last = i == line.Words.Count - 1;
                        double runX = x;
                        var runs = RunsOf(line.Words[i]);
                        for (int k = 0; k < runs.Count; k++)
                        {
                            var (text, runFont) = runs[k];
                            bool addSpace = !last && k == runs.Count - 1 && (runFont != font || fontHasSpace);
                            Place(addSpace ? text + " " : text, runFont, runX, y);
                            runX += MeasureOf(runFont)(text);
                        }
                        x += widths[i] + gap;
                    }
                }
                y += layout.LineSpacing;
            }
            return description;

            void Place(string s, IntPtr runFont, double x, double dy)
            {
                IntPtr obj = FPDFPageObj_CreateTextObj(_doc, runFont, layout.FontSize);
                if (obj == IntPtr.Zero) throw new InvalidOperationException("No se pudo crear el texto.");
                FPDFText_SetText(obj, s);
                FPDFPageObj_SetFillColor(obj, layout.Color.R, layout.Color.G, layout.Color.B, 255);
                var p = layout.Origin + ux * x - uy * dy;
                FPDFPageObj_Transform(obj, ux.X, ux.Y, uy.X, uy.Y, p.X, p.Y);
                FPDFPage_InsertObject(page, obj);
            }
        }
        finally
        {
            if (close) FPDFFont_Close(font);
        }
    }

    private sealed record LaidLine(List<string> Words, bool LastOfParagraph);

    private static List<LaidLine> BreakLines(TextLayout layout, Func<string, double> measure, double space)
    {
        var result = new List<LaidLine>();
        string text = layout.Text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();
        foreach (var paragraph in text.Split('\n'))
        {
            var words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (words.Count == 0)
            {
                result.Add(new LaidLine(new List<string>(), true));
                continue;
            }
            var current = new List<string>();
            double width = 0;
            foreach (var word in words)
            {
                double w = measure(word);
                if (current.Count == 0)
                {
                    current.Add(word);
                    width = w;
                    continue;
                }
                if (width + space + w <= layout.Width + 0.5)
                {
                    current.Add(word);
                    width += space + w;
                }
                else
                {
                    result.Add(new LaidLine(current, false));
                    current = new List<string> { word };
                    width = w;
                }
            }
            result.Add(new LaidLine(current, true));
        }
        return result;
    }

    private Func<string, double> MeasureWith(IntPtr font, float size)
    {
        var cache = new Dictionary<string, double>();
        return s =>
        {
            if (cache.TryGetValue(s, out double w)) return w;
            // Lo que avanza el texto al escribirse (suma de los anchos de cada letra, como hace el PDF). El rectángulo
            // de la tinta no sirve: no incluye los márgenes de las letras y con algunas fuentes ignora las acentuadas,
            // y las palabras quedaban pegadas o montadas.
            double advance = 0;
            bool ok = s.Length > 0;
            foreach (char c in s)
            {
                if (FPDFFont_GetGlyphWidth(font, c, size, out float glyphWidth) == 0 || glyphWidth < 0) { ok = false; break; }
                advance += glyphWidth;
            }
            if (ok && advance > 0)
            {
                cache[s] = advance;
                return advance;
            }
            IntPtr obj = FPDFPageObj_CreateTextObj(_doc, font, size);
            try
            {
                FPDFText_SetText(obj, s);
                w = FPDFPageObj_GetBounds(obj, out float l, out _, out float r, out _) != 0 ? r - l : s.Length * size * 0.5;
            }
            finally
            {
                FPDFPageObj_Destroy(obj);
            }
            cache[s] = w;
            return w;
        };
    }

    public static string StandardFontName(FontChoice family, bool bold, bool italic) => family switch
    {
        FontChoice.Mono => bold ? (italic ? "Courier-BoldOblique" : "Courier-Bold") : (italic ? "Courier-Oblique" : "Courier"),
        FontChoice.Serif => bold ? (italic ? "Times-BoldItalic" : "Times-Bold") : (italic ? "Times-Italic" : "Times-Roman"),
        _ => bold ? (italic ? "Helvetica-BoldOblique" : "Helvetica-Bold") : (italic ? "Helvetica-Oblique" : "Helvetica")
    };

    private static (FontChoice Family, bool Bold, bool Italic) DescribeFont(int flags, int weight, string fontName)
    {
        string standard = PickStandardFont(flags, weight, fontName);
        var family = standard.StartsWith("Courier") ? FontChoice.Mono : standard.StartsWith("Times") ? FontChoice.Serif : FontChoice.Sans;
        return (family, standard.Contains("Bold"), standard.Contains("Italic") || standard.Contains("Oblique"));
    }
}
