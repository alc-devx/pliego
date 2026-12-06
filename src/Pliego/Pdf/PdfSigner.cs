using System.Formats.Asn1;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Pliego.Pdf.Low;

namespace Pliego.Pdf;

/// <summary>Datos de una firma que se va a añadir.</summary>
public sealed class SignatureRequest
{
    public int PageIndex { get; init; }

    /// <summary>[x1 y1 x2 y2] en coordenadas PDF. Null = firma invisible.</summary>
    public double[]? Rectangle { get; init; }

    public string? Reason { get; init; }
    public string? Location { get; init; }
    public DateTimeOffset Time { get; init; } = DateTimeOffset.Now;

    /// <summary>Firma manuscrita (con transparencia) para mostrar en el sello. Opcional.</summary>
    public PixelData? Handwriting { get; init; }

    /// <summary>Servidor de sello de tiempo RFC 3161 (opcional). Ej.: http://timestamp.digicert.com</summary>
    public string? TimestampUrl { get; init; }

    /// <summary>Mostrar el NIF/DNI en el sello visible (por defecto no).</summary>
    public bool ShowTaxId { get; init; }

    /// <summary>Aspecto del sello visible (sin firma manuscrita).</summary>
    public StampStyle Style { get; init; } = StampStyle.Formal;
}

/// <summary>
/// Formal: recuadro con los datos uno debajo de otro, como los sellos de la Administración o de AutoFirma.
/// Destacado: el nombre grande a la izquierda y los datos a la derecha, como el de Adobe Acrobat.
/// </summary>
public enum StampStyle { Formal, Destacado }

/// <summary>No se pudo obtener el sello de tiempo (sin internet, servidor caído...).</summary>
public sealed class TimestampException : Exception
{
    public TimestampException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Resultado de comprobar una firma existente.</summary>
public sealed record SignatureCheck(
    string FieldName,
    string Signer,
    string? Issuer,
    DateTimeOffset? SigningTime,
    string? Reason,
    bool IntegrityOk,
    bool CoversWholeDocument,
    bool CertificateTrusted,
    string? Problem,
    DateTimeOffset? TimestampTime = null,
    bool? TimestampValid = null,
    string? TimestampAuthority = null);

/// <summary>
/// Firma digital PAdES (ETSI.CAdES.detached) mediante actualización incremental:
/// el PDF original no se toca, se añaden al final los objetos de la firma.
/// Así las firmas anteriores siguen siendo válidas.
/// </summary>
public static class PdfSigner
{
    private const int SignatureBytes = 24 * 1024;   // espacio reservado para el CMS (certificados + firma)
    private const string ByteRangePlaceholder = "/ByteRange [0 ********** ********** **********]";

    public static string DisplayName(X509Certificate2 certificate) =>
        certificate.GetNameInfo(X509NameType.SimpleName, false) is { Length: > 0 } name ? name : certificate.Subject;

    /// <summary>
    /// Nombre "humano" para el sello: "Juan Garcia Perez" en lugar de "GARCIA PEREZ JUAN - 12345678Z".
    /// Usa los campos Nombre (GN) y Apellidos (SN) del certificado si existen.
    /// </summary>
    public static string FriendlyName(X509Certificate2 certificate)
    {
        string? given = null, surname = null;
        try
        {
            foreach (var rdn in certificate.SubjectName.EnumerateRelativeDistinguishedNames())
            {
                if (rdn.HasMultipleElements) continue;
                switch (rdn.GetSingleElementType().Value)
                {
                    case "2.5.4.42": given = rdn.GetSingleElementValue(); break;
                    case "2.5.4.4": surname = rdn.GetSingleElementValue(); break;
                }
            }
        }
        catch (CryptographicException)
        {
            // nombre con formato raro: se usa el CN
        }

        var culture = CultureInfo.GetCultureInfo("es-ES");
        string Title(string text) => culture.TextInfo.ToTitleCase(text.Trim().ToLower(culture));
        if (!string.IsNullOrWhiteSpace(given) && !string.IsNullOrWhiteSpace(surname))
            return $"{Title(given)} {Title(surname)}";

        string cn = DisplayName(certificate);
        // Formato antiguo de la FNMT para empresas: "ENTIDAD X - CIF Y - NOMBRE APELLIDOS NOMBRE - NIF Z"
        var old = System.Text.RegularExpressions.Regex.Match(cn, @" - NOMBRE (.+?)( - NIF.*)?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (old.Success) cn = old.Groups[1].Value;
        // Representante: "12345678Z NOMBRE APELLIDOS (R: B12345678)"
        cn = System.Text.RegularExpressions.Regex.Replace(cn, @"\s*\(\s*R\s*:[^)]*\)\s*$", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        cn = System.Text.RegularExpressions.Regex.Replace(cn, @"^\s*[0-9XYZ][0-9]{7}[A-Z]\s+", "");
        cn = System.Text.RegularExpressions.Regex.Replace(cn, @"\s*[-–(]\s*(NIF|DNI|NIE)?:?\s*[0-9XYZ][0-9]{7}[A-Z]\)?\s*$", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return cn == cn.ToUpper(culture) ? Title(cn) : cn;
    }

    /// <summary>NIF/DNI del titular si el certificado lo incluye (campo serialNumber o el CN).</summary>
    public static string? TaxId(X509Certificate2 certificate)
    {
        try
        {
            foreach (var rdn in certificate.SubjectName.EnumerateRelativeDistinguishedNames())
            {
                if (rdn.HasMultipleElements || rdn.GetSingleElementType().Value != "2.5.4.5") continue;
                string value = rdn.GetSingleElementValue() ?? "";
                var match = System.Text.RegularExpressions.Regex.Match(value, "[0-9XYZ][0-9]{7}[A-Z]");
                if (match.Success) return match.Value;
            }
        }
        catch (CryptographicException)
        {
        }
        var cnMatch = System.Text.RegularExpressions.Regex.Match(DisplayName(certificate), "[0-9XYZ][0-9]{7}[A-Z]");
        return cnMatch.Success ? cnMatch.Value : null;
    }

    /// <summary>Firma <paramref name="original"/> y devuelve el PDF firmado completo.</summary>
    public static byte[] Sign(byte[] original, X509Certificate2 certificate, SignatureRequest request)
    {
        var reader = new PdfFileReader(original);
        if (reader.IsEncrypted) throw new PdfFormatException("Los PDF cifrados todavía no se pueden firmar.");
        if (reader.StartXref <= 0) throw new PdfFormatException("La tabla de referencias del PDF está dañada.");

        var pages = reader.GetPageRefs();
        if (request.PageIndex < 0 || request.PageIndex >= pages.Count)
            throw new PdfFormatException("Página de firma no válida.");
        var pageRef = pages[request.PageIndex];
        if (reader.Resolve(pageRef) is not PdfDict pageDict) throw new PdfFormatException("No se pudo leer la página.");

        var catalogRef = reader.CatalogRef;
        var catalog = reader.Catalog.Clone();

        int next = reader.Size;
        int sigNumber = next++;
        int fieldNumber = next++;
        var fieldRef = new PdfRef(fieldNumber, 0);
        var sigRef = new PdfRef(sigNumber, 0);
        var updates = new List<(int Number, int Generation, PdfObj Object)>();

        // ---- Apariencia visible ----
        double[] rect = request.Rectangle ?? new double[] { 0, 0, 0, 0 };
        PdfRef? appearanceRef = null;
        if (request.Rectangle is not null)
        {
            double width = Math.Max(1, rect[2] - rect[0]);
            double height = Math.Max(1, rect[3] - rect[1]);
            PdfRef? imageRef = null;
            if (request.Handwriting is { } hw)
            {
                var (image, mask) = BuildImage(hw);
                int maskNumber = next++;
                int imageNumber = next++;
                if (mask is not null)
                {
                    image.Dict.Set("SMask", new PdfRef(maskNumber, 0));
                    updates.Add((maskNumber, 0, mask));
                }
                updates.Add((imageNumber, 0, image));
                imageRef = new PdfRef(imageNumber, 0);
            }
            int appearanceNumber = next++;
            updates.Add((appearanceNumber, 0, BuildAppearance(width, height, certificate, request, imageRef, hw: request.Handwriting)));
            appearanceRef = new PdfRef(appearanceNumber, 0);
        }

        // ---- Campo de firma + anotación (widget) ----
        var field = new PdfDict();
        field.Set("Type", new PdfName("Annot"));
        field.Set("Subtype", new PdfName("Widget"));
        field.Set("FT", new PdfName("Sig"));
        field.Set("T", PdfString.FromText("Firma_" + request.Time.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)
            + "_" + Random.Shared.Next(1000, 9999).ToString(CultureInfo.InvariantCulture)));
        field.Set("V", sigRef);
        field.Set("F", new PdfNumber(132)); // Print + Locked
        field.Set("Rect", new PdfArray(rect.Select(v => (PdfObj)new PdfNumber(v))));
        field.Set("P", pageRef);
        if (appearanceRef is not null)
        {
            var ap = new PdfDict();
            ap.Set("N", appearanceRef);
            field.Set("AP", ap);
        }
        updates.Add((fieldNumber, 0, field));

        // ---- Añadir el widget a /Annots de la página ----
        var newPage = pageDict.Clone();
        switch (pageDict.Get("Annots"))
        {
            case PdfRef annotsRef when reader.Resolve(annotsRef) is PdfArray annots:
                var updatedAnnots = new PdfArray(annots.Items) { Items = { fieldRef } };
                updates.Add((annotsRef.Number, annotsRef.Generation, updatedAnnots));
                break;
            case PdfArray direct:
                newPage.Set("Annots", new PdfArray(direct.Items) { Items = { fieldRef } });
                updates.Add((pageRef.Number, pageRef.Generation, newPage));
                break;
            default:
                newPage.Set("Annots", new PdfArray { Items = { fieldRef } });
                updates.Add((pageRef.Number, pageRef.Generation, newPage));
                break;
        }

        // ---- Registrar el campo en /AcroForm ----
        bool catalogChanged = false;
        switch (catalog.Get("AcroForm"))
        {
            case PdfRef formRef when reader.Resolve(formRef) is PdfDict form:
                var updatedForm = form.Clone();
                AddFieldToForm(reader, updatedForm, fieldRef, updates);
                updates.Add((formRef.Number, formRef.Generation, updatedForm));
                break;
            case PdfDict directForm:
                var copy = directForm.Clone();
                AddFieldToForm(reader, copy, fieldRef, updates);
                catalog.Set("AcroForm", copy);
                catalogChanged = true;
                break;
            default:
                var newForm = new PdfDict();
                newForm.Set("Fields", new PdfArray { Items = { fieldRef } });
                newForm.Set("SigFlags", new PdfNumber(3));
                catalog.Set("AcroForm", newForm);
                catalogChanged = true;
                break;
        }
        if (catalogChanged) updates.Add((catalogRef.Number, catalogRef.Generation, catalog));

        // ---- Escribir la actualización incremental ----
        var writer = new PdfWriter();
        writer.Bytes(original);
        if (original.Length > 0 && original[^1] != 10 && original[^1] != 13) writer.Raw("\n");

        var offsets = new List<(int Number, int Generation, long Offset)>();
        long contentsStart = -1, contentsEnd = -1, byteRangeStart = -1;

        // Diccionario de firma (con huecos que se rellenan después)
        offsets.Add((sigNumber, 0, writer.Position));
        writer.Raw($"{sigNumber} 0 obj\n<</Type /Sig /Filter /Adobe.PPKLite /SubFilter /ETSI.CAdES.detached\n");
        byteRangeStart = writer.Position + 0;
        writer.Raw(ByteRangePlaceholder + "\n/Contents ");
        contentsStart = writer.Position;
        writer.Raw("<" + new string('0', SignatureBytes * 2) + ">");
        contentsEnd = writer.Position;
        writer.Raw("\n/M ");
        PdfString.FromAscii(PdfDate(request.Time)).WriteTo(writer);
        writer.Raw("\n/Name ");
        PdfString.FromText(DisplayName(certificate)).WriteTo(writer);
        if (!string.IsNullOrWhiteSpace(request.Reason))
        {
            writer.Raw("\n/Reason ");
            PdfString.FromText(request.Reason!).WriteTo(writer);
        }
        if (!string.IsNullOrWhiteSpace(request.Location))
        {
            writer.Raw("\n/Location ");
            PdfString.FromText(request.Location!).WriteTo(writer);
        }
        writer.Raw("\n/Prop_Build <</App <</Name /Pliego>>>>\n>>\nendobj\n");

        foreach (var (number, generation, obj) in updates)
        {
            offsets.Add((number, generation, writer.Position));
            writer.Raw($"{number} {generation} obj\n");
            obj.WriteTo(writer);
            writer.Raw("\nendobj\n");
        }

        // Tabla de referencias en formato stream (válida tanto si el original usa tabla clásica como stream)
        int xrefNumber = next++;
        long xrefOffset = writer.Position;
        offsets.Add((xrefNumber, 0, xrefOffset));
        WriteXrefStream(writer, reader, offsets, xrefNumber, Math.Max(next, reader.Size), xrefOffset);
        writer.Raw($"startxref\n{xrefOffset}\n%%EOF\n");

        byte[] output = writer.ToArray();

        // ---- Rellenar ByteRange y calcular la firma ----
        long length2 = output.Length - contentsEnd;
        string byteRange = $"/ByteRange [0 {contentsStart,-10} {contentsEnd,-10} {length2,-10}]";
        if (byteRange.Length != ByteRangePlaceholder.Length) throw new InvalidOperationException("ByteRange fuera de rango.");
        Encoding.ASCII.GetBytes(byteRange).CopyTo(output, byteRangeStart);

        byte[] signedData = new byte[contentsStart + length2];
        Array.Copy(output, 0, signedData, 0, contentsStart);
        Array.Copy(output, contentsEnd, signedData, contentsStart, length2);

        byte[] cms = CreateCms(signedData, certificate);
        if (!string.IsNullOrWhiteSpace(request.TimestampUrl)) cms = AddTimestamp(cms, request.TimestampUrl!);
        if (cms.Length > SignatureBytes) throw new InvalidOperationException("La firma no cabe en el espacio reservado.");
        Encoding.ASCII.GetBytes(Convert.ToHexString(cms)).CopyTo(output, contentsStart + 1);
        return output;
    }

    /// <summary>Añade objetos al final del PDF (actualización incremental) con su tabla de referencias.</summary>
    internal static byte[] AppendIncrementalUpdate(byte[] original, PdfFileReader reader,
        List<(int Number, int Generation, PdfObj Object)> updates, int next)
    {
        var writer = new PdfWriter();
        writer.Bytes(original);
        if (original.Length > 0 && original[^1] != 10 && original[^1] != 13) writer.Raw("\n");
        var offsets = new List<(int Number, int Generation, long Offset)>();
        foreach (var (number, generation, obj) in updates)
        {
            offsets.Add((number, generation, writer.Position));
            writer.Raw($"{number} {generation} obj\n");
            obj.WriteTo(writer);
            writer.Raw("\nendobj\n");
        }
        int xrefNumber = next++;
        long xrefOffset = writer.Position;
        offsets.Add((xrefNumber, 0, xrefOffset));
        WriteXrefStream(writer, reader, offsets, xrefNumber, Math.Max(next, reader.Size), xrefOffset);
        writer.Raw($"startxref\n{xrefOffset}\n%%EOF\n");
        return writer.ToArray();
    }

    private static void AddFieldToForm(PdfFileReader reader, PdfDict form, PdfRef fieldRef,
        List<(int, int, PdfObj)> updates)
    {
        switch (form.Get("Fields"))
        {
            case PdfRef fieldsRef when reader.Resolve(fieldsRef) is PdfArray fields:
                updates.Add((fieldsRef.Number, fieldsRef.Generation, new PdfArray(fields.Items) { Items = { fieldRef } }));
                break;
            case PdfArray direct:
                form.Set("Fields", new PdfArray(direct.Items) { Items = { fieldRef } });
                break;
            default:
                form.Set("Fields", new PdfArray { Items = { fieldRef } });
                break;
        }
        form.Set("SigFlags", new PdfNumber(3));
    }

    private static void WriteXrefStream(PdfWriter writer, PdfFileReader reader,
        List<(int Number, int Generation, long Offset)> entries, int xrefNumber, int size, long xrefOffset)
    {
        var sorted = entries.OrderBy(e => e.Number).ToList();
        var index = new PdfArray();
        var data = new MemoryStream();
        int i = 0;
        while (i < sorted.Count)
        {
            int start = sorted[i].Number;
            int count = 0;
            while (i < sorted.Count && sorted[i].Number == start + count)
            {
                var (_, generation, offset) = sorted[i];
                data.WriteByte(1);
                for (int shift = 24; shift >= 0; shift -= 8) data.WriteByte((byte)(offset >> shift));
                data.WriteByte((byte)(generation >> 8));
                data.WriteByte((byte)generation);
                count++;
                i++;
            }
            index.Items.Add(new PdfNumber(start));
            index.Items.Add(new PdfNumber(count));
        }

        var dict = new PdfDict();
        dict.Set("Type", new PdfName("XRef"));
        dict.Set("Size", new PdfNumber(size));
        dict.Set("Index", index);
        dict.Set("W", new PdfArray { Items = { new PdfNumber(1), new PdfNumber(4), new PdfNumber(2) } });
        dict.Set("Prev", new PdfNumber(reader.StartXref));
        if (reader.Trailer?.Get("Root") is { } root) dict.Set("Root", root);
        if (reader.Trailer?.Get("Info") is { } info) dict.Set("Info", info);
        if (reader.Trailer?.Get("ID") is PdfArray id) dict.Set("ID", id);

        writer.Raw($"{xrefNumber} 0 obj\n");
        new PdfStream(dict, data.ToArray()).WriteTo(writer);
        writer.Raw("\nendobj\n");
    }

    // ------------------------------------------------------------------ apariencia

    // Colores del sello: azul marino y grises, sobrios
    private const string SealNavy = "0.12 0.23 0.37";
    private const string InkDark = "0.13 0.15 0.20";
    private const string InkGray = "0.36 0.39 0.45";

    private static PdfStream BuildAppearance(double width, double height, X509Certificate2 certificate,
        SignatureRequest request, PdfRef? imageRef, PixelData? hw)
    {
        var content = new StringBuilder();
        string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        string name = FriendlyName(certificate);
        string? organization = null;
        try
        {
            organization = CertificateCatalog.Describe(certificate).Organization is { } o ? CertificateCatalog.ToTitle(o) : null;
        }
        catch (Exception)
        {
            // sin organización
        }
        string? taxId = request.ShowTaxId ? TaxId(certificate) : null;
        var local = request.Time.ToLocalTime();
        string offset = local.Offset.ToString((local.Offset < TimeSpan.Zero ? "\\-" : "\\+") + "hh\\:mm", CultureInfo.InvariantCulture);
        string date = local.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture) + " (UTC" + offset + ")";
        string issuer = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: true);

        // Fondo blanco: el sello se lee bien aunque se ponga encima de texto o de una línea del documento
        content.Append($"q 1 1 1 rg 0 0 {F(width)} {F(height)} re f Q\n");
        if (imageRef is not null && hw is not null)
            HandwritingStamp();
        else if (request.Style == StampStyle.Formal)
            FormalStamp();
        else
            TextStamp();

        // ---- Estilo "formal": recuadro fino, título y los datos como en un sello oficial
        void FormalStamp()
        {
            double pad = Math.Clamp(Math.Min(width, height) * 0.07, 2.5, 7);
            // Recuadro y franja del título
            content.Append($"q 0.55 0.60 0.68 RG 0.6 w 0.3 0.3 {F(width - 0.6)} {F(height - 0.6)} re S Q\n");
            var lines = new List<StampLine>
            {
                new("FIRMADO ELECTRÓNICAMENTE", true, 0.82, SealNavy, 0.06),
                new("Firmante: " + name, true, 1, InkDark),
            };
            if (taxId is not null) lines.Add(new("NIF: " + taxId, false, 1, InkDark));
            if (organization is not null) lines.Add(new("En representación de: " + organization, false, 1, InkDark));
            lines.Add(new("Fecha: " + date, false, 1, InkDark));
            if (!string.IsNullOrWhiteSpace(request.Reason)) lines.Add(new("Motivo: " + request.Reason, false, 1, InkGray));
            if (!string.IsNullOrWhiteSpace(request.Location)) lines.Add(new("Lugar: " + request.Location, false, 1, InkGray));
            if (!string.IsNullOrWhiteSpace(issuer)) lines.Add(new("Certificado emitido por: " + issuer, false, 0.9, InkGray));

            double maxSize = Math.Clamp(height / 6.5, 5, 11);
            double size = FitLines(lines, width - 2 * pad, height - 2 * pad - 2, maxSize);
            double titleHeight = lines[0].Scale * size * 1.22;
            double block = lines.Sum(l => l.Scale * size * 1.22) + 2;
            double top = height / 2 + block / 2;
            WriteLines(content, lines.Take(1).ToList(), pad, top, size, center: false, width);
            // Línea bajo el título
            double ruleY = top - titleHeight - 0.8;
            content.Append($"q 0.75 0.79 0.85 RG 0.5 w {F(pad)} {F(ruleY)} m {F(width - pad)} {F(ruleY)} l S Q\n");
            WriteLines(content, lines.Skip(1).ToList(), pad, ruleY - 1.2, size, center: false, width);
        }

        // ---- Estilo "solo texto", sobrio como el de Adobe o Autofirma: sin dibujos ni colores llamativos.
        //      Ancho: el nombre grande a la izquierda y los datos a la derecha. Estrecho: todo en una columna.
        void TextStamp()
        {
            double pad = Math.Clamp(Math.Min(width, height) * 0.06, 2, 6);
            var details = new List<StampLine>();
            if (organization is not null) details.Add(new("En representación de " + organization, false, 1, InkDark));
            if (taxId is not null) details.Add(new("NIF: " + taxId, false, 1, InkGray));
            details.Add(new("Fecha: " + date, false, 1, InkGray));
            if (!string.IsNullOrWhiteSpace(request.Reason)) details.Add(new("Motivo: " + request.Reason, false, 1, InkGray));
            if (!string.IsNullOrWhiteSpace(request.Location)) details.Add(new("Lugar: " + request.Location, false, 1, InkGray));
            if (!string.IsNullOrWhiteSpace(issuer)) details.Add(new("Emisor: " + issuer, false, 0.9, InkGray));

            // Línea fina a la izquierda, como marca de "bloque de firma"
            content.Append($"q {SealNavy} rg 0 {F(pad * 0.5)} 1.1 {F(height - pad)} re f Q\n");
            double left = 1.1 + pad * 1.4;
            double maxSize = Math.Clamp(height / 7, 6, 13);

            if (width > height * 2.4 && width > 150)
            {
                // Dos columnas: nombre (hasta 3 líneas) | datos
                var nameLines = SplitName(name).Select(part => new StampLine(part, true, 1, SealNavy)).ToList();
                double nameWidth = (width - left) * 0.42;
                double nameSize = FitLines(nameLines, nameWidth - pad, height - 2 * pad, Math.Clamp(height / 3.2, 8, 22));
                double nameBlock = nameLines.Count * nameSize * 1.22;
                WriteLines(content, nameLines, left, height / 2 + nameBlock / 2, nameSize, center: false, width);

                double sep = left + nameWidth;
                content.Append($"q 0.80 0.83 0.88 RG 0.5 w {F(sep)} {F(pad)} m {F(sep)} {F(height - pad)} l S Q\n");
                var right = new List<StampLine> { new("Firmado digitalmente por " + name, false, 1, InkDark) };
                right.AddRange(details);
                double size = FitLines(right, width - sep - 2 * pad, height - 2 * pad, maxSize);
                double block = right.Sum(l => l.Scale * size * 1.22);
                WriteLines(content, right, sep + pad, height / 2 + block / 2, size, center: false, width);
            }
            else
            {
                var lines = new List<StampLine>
                {
                    new("Firmado digitalmente por", false, 0.85, InkGray),
                    new(name, true, 1.25, SealNavy),
                };
                lines.AddRange(details);
                double size = FitLines(lines, width - left - pad, height - 2 * pad, maxSize);
                double block = lines.Sum(l => l.Scale * size * 1.22);
                WriteLines(content, lines, left, height / 2 + block / 2, size, center: false, width);
            }
        }

        // ---- Estilo "firma manuscrita": el garabato arriba, una línea fina y debajo los datos
        void HandwritingStamp()
        {
            var lines = new List<StampLine>
            {
                new($"Firmado digitalmente por {name}{(taxId is null ? "" : " · NIF " + taxId)}", true, 1, SealNavy),
            };
            if (organization is not null) lines.Add(new("En representación de " + organization, false, 0.95, InkDark));
            lines.Add(new("Fecha: " + date + (string.IsNullOrWhiteSpace(request.Reason) ? "" : " · " + request.Reason), false, 0.92, InkGray));

            double size = Math.Max(3, Math.Min(7.5, height * 0.075));
            size = FitLines(lines, width - 6, Math.Max(6, height * 0.36), size);
            double blockH = lines.Sum(l => l.Scale * size * 1.22);

            double textTop = blockH + 2;
            double maxW = width - 6, maxH = Math.Max(4, height - textTop - 7);
            double scale = Math.Min(maxW / hw!.Width, maxH / hw.Height);
            double w = hw.Width * scale, h = hw.Height * scale;
            content.Append($"q {F(w)} 0 0 {F(h)} {F((width - w) / 2)} {F(textTop + 5)} cm /Im1 Do Q\n");
            content.Append($"q 0.62 0.66 0.72 RG 0.5 w 3 {F(textTop + 2.5)} m {F(width - 3)} {F(textTop + 2.5)} l S Q\n");
            WriteLines(content, lines, 3, textTop, size, center: false, width);
        }

        var fontRegular = new PdfDict();
        fontRegular.Set("Type", new PdfName("Font"));
        fontRegular.Set("Subtype", new PdfName("Type1"));
        fontRegular.Set("BaseFont", new PdfName("Helvetica"));
        fontRegular.Set("Encoding", new PdfName("WinAnsiEncoding"));
        var fontBold = fontRegular.Clone();
        fontBold.Set("BaseFont", new PdfName("Helvetica-Bold"));
        var fonts = new PdfDict();
        fonts.Set("F1", fontRegular);
        fonts.Set("F2", fontBold);
        var resources = new PdfDict();
        resources.Set("Font", fonts);
        if (imageRef is not null)
        {
            var xobjects = new PdfDict();
            xobjects.Set("Im1", imageRef);
            resources.Set("XObject", xobjects);
        }

        var dict = new PdfDict();
        dict.Set("Type", new PdfName("XObject"));
        dict.Set("Subtype", new PdfName("Form"));
        dict.Set("BBox", new PdfArray { Items = { new PdfNumber(0), new PdfNumber(0), new PdfNumber(width), new PdfNumber(height) } });
        dict.Set("Resources", resources);
        return new PdfStream(dict, Encoding.Latin1.GetBytes(content.ToString()));
    }

    /// <summary>Parte el nombre en 1–3 líneas equilibradas para la columna grande del sello.</summary>
    private static List<string> SplitName(string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length <= 1) return new List<string> { name };
        int parts = words.Length >= 4 ? 3 : 2;
        var result = new List<string>();
        int per = (int)Math.Ceiling(words.Length / (double)parts);
        for (int i = 0; i < words.Length; i += per) result.Add(string.Join(' ', words.Skip(i).Take(per)));
        return result;
    }

    /// <summary>Una línea del sello: texto, negrita, tamaño relativo, color y espaciado entre letras (en em).</summary>
    private sealed record StampLine(string Text, bool Bold, double Scale, string Color, double Tracking = 0);

    /// <summary>Tamaño base que hace caber todas las líneas a lo ancho y a lo alto.</summary>
    private static double FitLines(IList<StampLine> lines, double availableWidth, double availableHeight, double maxSize)
    {
        double widest = lines.Max(l => (HelveticaWidth(l.Text, l.Bold) + l.Tracking * Math.Max(0, l.Text.Length - 1)) * l.Scale);
        double byWidth = availableWidth / Math.Max(0.1, widest);
        double byHeight = availableHeight / Math.Max(0.1, lines.Sum(l => l.Scale * 1.22));
        return Math.Max(2.5, Math.Min(maxSize, Math.Min(byWidth, byHeight)));
    }

    private static void WriteLines(StringBuilder content, IList<StampLine> lines, double left, double top, double size, bool center, double width)
    {
        string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        content.Append("BT\n");
        double y = top;
        foreach (var line in lines)
        {
            double s = size * line.Scale;
            y -= s * 1.02;
            double lineWidth = (HelveticaWidth(line.Text, line.Bold) + line.Tracking * Math.Max(0, line.Text.Length - 1)) * s;
            double x = center ? Math.Max(2, (width - lineWidth) / 2) : left;
            content.Append($"{line.Color} rg {(line.Bold ? "/F2" : "/F1")} {F(s)} Tf {F(line.Tracking * s)} Tc 1 0 0 1 {F(x)} {F(y)} Tm ({EscapeWinAnsi(line.Text)}) Tj\n");
            y -= s * 0.20;
        }
        content.Append("0 Tc ET\n");
    }

    // Anchos de Helvetica y Helvetica-Bold (caracteres 32..126, en milésimas de em), de las métricas estándar de Adobe
    private static readonly short[] HelveticaRegular =
    {
        278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,
        278,278,584,584,584,556,1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,667,778,722,667,
        611,722,667,944,667,667,611,278,278,278,469,556,333,556,556,500,556,556,278,556,556,222,222,500,222,833,
        556,556,556,556,333,500,278,556,500,722,500,500,500,334,260,334,584
    };

    private static readonly short[] HelveticaBold =
    {
        278,333,474,556,556,889,722,238,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,
        333,333,584,584,584,611,975,722,722,722,722,667,611,778,722,278,556,722,611,833,722,778,667,778,722,667,
        611,722,667,944,667,667,611,333,278,333,584,556,333,556,611,556,611,556,333,611,611,278,278,556,278,889,
        611,611,611,611,389,556,333,611,556,778,556,556,500,389,280,389,584
    };

    /// <summary>Ancho del texto en em (las letras con tilde miden como la letra sin tilde).</summary>
    internal static double HelveticaWidth(string text, bool bold)
    {
        var table = bold ? HelveticaBold : HelveticaRegular;
        double total = 0;
        foreach (char ch in text)
        {
            char c = ch;
            if (c > 126)
            {
                string d = c.ToString().Normalize(NormalizationForm.FormD);
                c = d.Length > 0 && d[0] <= 126 ? d[0] : 'o';
            }
            total += c >= 32 ? table[c - 32] : 0;
        }
        return total / 1000.0;
    }

    /// <summary>Texto para una fuente estándar con WinAnsiEncoding (cubre español y la mayoría de idiomas europeos).</summary>
    private static string EscapeWinAnsi(string text)
    {
        var sb = new StringBuilder();
        foreach (char ch in text)
        {
            char c = ch switch
            {
                '€' => (char)0x80,
                '‘' or '’' => '\'',
                '“' or '”' => '"',
                '–' or '—' => '-',
                _ => ch
            };
            if (c > 255) c = '?';
            if (c is '(' or ')' or '\\') sb.Append('\\');
            if (c < 32 || c > 126) sb.Append('\\').Append(Convert.ToString(c, 8).PadLeft(3, '0'));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static (PdfStream Image, PdfStream? Mask) BuildImage(PixelData pixels)
    {
        int count = pixels.Width * pixels.Height;
        var rgb = new byte[count * 3];
        var alpha = new byte[count];
        bool anyTransparent = false;
        for (int y = 0; y < pixels.Height; y++)
        {
            for (int x = 0; x < pixels.Width; x++)
            {
                int src = y * pixels.Stride + x * 4;
                int dst = y * pixels.Width + x;
                rgb[dst * 3] = pixels.Data[src + 2];
                rgb[dst * 3 + 1] = pixels.Data[src + 1];
                rgb[dst * 3 + 2] = pixels.Data[src];
                alpha[dst] = pixels.HasAlpha ? pixels.Data[src + 3] : (byte)255;
                if (alpha[dst] < 255) anyTransparent = true;
            }
        }

        PdfStream Make(byte[] raw, string colorSpace)
        {
            var dict = new PdfDict();
            dict.Set("Type", new PdfName("XObject"));
            dict.Set("Subtype", new PdfName("Image"));
            dict.Set("Width", new PdfNumber(pixels.Width));
            dict.Set("Height", new PdfNumber(pixels.Height));
            dict.Set("ColorSpace", new PdfName(colorSpace));
            dict.Set("BitsPerComponent", new PdfNumber(8));
            dict.Set("Filter", new PdfName("FlateDecode"));
            return new PdfStream(dict, Deflate(raw));
        }

        return (Make(rgb, "DeviceRGB"), anyTransparent ? Make(alpha, "DeviceGray") : null);
    }

    private static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(data, 0, data.Length);
        return output.ToArray();
    }

    private static string PdfDate(DateTimeOffset time)
    {
        var offset = time.Offset;
        string sign = offset < TimeSpan.Zero ? "-" : "+";
        offset = offset.Duration();
        return $"D:{time:yyyyMMddHHmmss}{sign}{offset.Hours:00}'{offset.Minutes:00}'";
    }

    // ------------------------------------------------------------------ CMS

    private static byte[] CreateCms(byte[] data, X509Certificate2 certificate)
    {
        try
        {
            return CreateCms(data, certificate, X509IncludeOption.WholeChain);
        }
        catch (CryptographicException)
        {
            // Si no se puede construir la cadena, firmamos solo con el certificado final
            return CreateCms(data, certificate, X509IncludeOption.EndCertOnly);
        }
    }

    private static byte[] CreateCms(byte[] data, X509Certificate2 certificate, X509IncludeOption include)
    {
        var cms = new SignedCms(new ContentInfo(data), detached: true);
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, certificate)
        {
            DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"), // SHA-256
            IncludeOption = include
        };
        // Atributo ESS signing-certificate-v2: obligatorio en PAdES
        signer.SignedAttributes.Add(new AsnEncodedData("1.2.840.113549.1.9.16.2.47", SigningCertificateV2(certificate)));
        cms.ComputeSignature(signer, silent: false);
        return cms.Encode();
    }

    /// <summary>Añade un sello de tiempo RFC 3161 sobre la firma (atributo no firmado, PAdES-T).</summary>
    private static byte[] AddTimestamp(byte[] cmsBytes, string url)
    {
        var cms = new SignedCms();
        cms.Decode(cmsBytes);
        var signerInfo = cms.SignerInfos[0];
        var nonce = new byte[8];
        RandomNumberGenerator.Fill(nonce);
        var request = Rfc3161TimestampRequest.CreateFromData(signerInfo.GetSignature(), HashAlgorithmName.SHA256,
            requestSignerCertificates: true, nonce: nonce);

        byte[] response;
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            using var content = new System.Net.Http.ByteArrayContent(request.Encode());
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/timestamp-query");
            using var reply = http.PostAsync(url, content).GetAwaiter().GetResult();
            if (!reply.IsSuccessStatusCode)
                throw new TimestampException($"El servidor de sello de tiempo respondió {(int)reply.StatusCode}.");
            response = reply.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        }
        catch (TimestampException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new TimestampException("No se pudo contactar con el servidor de sello de tiempo (" + url + ").", ex);
        }

        Rfc3161TimestampToken token;
        try
        {
            token = request.ProcessResponse(response, out _);
        }
        catch (CryptographicException ex)
        {
            throw new TimestampException("La respuesta del servidor de sello de tiempo no es válida.", ex);
        }

        signerInfo.AddUnsignedAttribute(new AsnEncodedData("1.2.840.113549.1.9.16.2.14", token.AsSignedCms().Encode()));
        return cms.Encode();
    }

    private static byte[] SigningCertificateV2(X509Certificate2 certificate)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())            // SigningCertificateV2
        using (writer.PushSequence())            //   certs SEQUENCE OF ESSCertIDv2
        using (writer.PushSequence())            //     ESSCertIDv2 (hashAlgorithm por defecto = SHA-256)
        {
            writer.WriteOctetString(SHA256.HashData(certificate.RawData));
        }
        return writer.Encode();
    }

    // ------------------------------------------------------------------ verificación

    /// <summary>Comprueba todas las firmas digitales de un PDF.</summary>
    public static List<SignatureCheck> Verify(byte[] file)
    {
        var results = new List<SignatureCheck>();
        var reader = new PdfFileReader(file);
        if (reader.Resolve(reader.Catalog.Get("AcroForm")) is not PdfDict form) return results;
        if (reader.Resolve(form.Get("Fields")) is not PdfArray fields) return results;

        var visited = new HashSet<int>();
        foreach (var field in fields.Items) CollectSignatures(reader, field, null, null, file, results, visited);
        return results;
    }

    private static void CollectSignatures(PdfFileReader reader, PdfObj node, string? inheritedType, string? parentName,
        byte[] file, List<SignatureCheck> results, HashSet<int> visited)
    {
        if (node is PdfRef r && !visited.Add(r.Number)) return;
        if (reader.Resolve(node) is not PdfDict dict) return;

        string? type = dict.GetName("FT") ?? inheritedType;
        string name = (reader.Resolve(dict.Get("T")) as PdfString)?.Text ?? "";
        string fullName = string.IsNullOrEmpty(parentName) ? name : $"{parentName}.{name}";

        if (reader.Resolve(dict.Get("Kids")) is PdfArray kids && kids.Items.Count > 0 && dict.Get("V") is null)
        {
            foreach (var kid in kids.Items) CollectSignatures(reader, kid, type, fullName, file, results, visited);
            return;
        }

        if (type != "Sig" || reader.Resolve(dict.Get("V")) is not PdfDict sig) return;
        results.Add(CheckSignature(reader, fullName, sig, file));
    }

    private static SignatureCheck CheckSignature(PdfFileReader reader, string fieldName, PdfDict sig, byte[] file)
    {
        string? reason = (reader.Resolve(sig.Get("Reason")) as PdfString)?.Text;
        DateTimeOffset? time = ParsePdfDate((reader.Resolve(sig.Get("M")) as PdfString)?.Text);
        string signerName = (reader.Resolve(sig.Get("Name")) as PdfString)?.Text ?? "(desconocido)";

        try
        {
            if (reader.Resolve(sig.Get("ByteRange")) is not PdfArray rangeArray || rangeArray.Items.Count != 4)
                return new SignatureCheck(fieldName, signerName, null, time, reason, false, false, false, "Sin ByteRange");
            long[] range = rangeArray.Items.Select(i => (i as PdfNumber)?.AsLong ?? -1).ToArray();
            if (range.Any(v => v < 0) || range[0] + range[1] > file.Length || range[2] + range[3] > file.Length)
                return new SignatureCheck(fieldName, signerName, null, time, reason, false, false, false, "ByteRange fuera del archivo");

            var data = new byte[range[1] + range[3]];
            Array.Copy(file, range[0], data, 0, range[1]);
            Array.Copy(file, range[2], data, range[1], range[3]);

            byte[] contents = (reader.Resolve(sig.Get("Contents")) as PdfString)?.Bytes ?? Array.Empty<byte>();
            contents = TrimDer(contents);

            string? subFilter = sig.GetName("SubFilter");
            if (subFilter is not ("ETSI.CAdES.detached" or "adbe.pkcs7.detached"))
                return new SignatureCheck(fieldName, signerName, null, time, reason, false, false, false,
                    $"Tipo de firma no compatible ({subFilter})");

            var cms = new SignedCms(new ContentInfo(data), detached: true);
            cms.Decode(contents);
            bool integrity = true;
            string? problem = null;
            try
            {
                cms.CheckSignature(verifySignatureOnly: true);
            }
            catch (CryptographicException ex)
            {
                integrity = false;
                problem = "La firma no coincide con el contenido: el documento se modificó después de firmar. " + ex.Message;
            }

            var cert = cms.SignerInfos.Count > 0 ? cms.SignerInfos[0].Certificate : null;
            if (cert is not null) signerName = DisplayName(cert);
            string? issuer = cert?.GetNameInfo(X509NameType.SimpleName, true);

            bool trusted = false;
            if (cert is not null)
            {
                using var chain = new X509Chain();
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.ExtraStore.AddRange(cms.Certificates);
                if (time is { } t) chain.ChainPolicy.VerificationTime = t.LocalDateTime;
                trusted = chain.Build(cert);
            }

            bool coversAll = range[2] + range[3] == file.Length;

            // Sello de tiempo (si lo hay)
            DateTimeOffset? tsTime = null;
            bool? tsValid = null;
            string? tsAuthority = null;
            if (cms.SignerInfos.Count > 0)
            {
                var signerInfo = cms.SignerInfos[0];
                foreach (var attribute in signerInfo.UnsignedAttributes)
                {
                    if (attribute.Oid.Value != "1.2.840.113549.1.9.16.2.14") continue;
                    foreach (var value in attribute.Values)
                    {
                        if (!Rfc3161TimestampToken.TryDecode(value.RawData, out var token, out _) || token is null) continue;
                        tsTime = token.TokenInfo.Timestamp;
                        tsValid = token.VerifySignatureForSignerInfo(signerInfo, out var tsaCert);
                        tsAuthority = tsaCert?.GetNameInfo(X509NameType.SimpleName, false);
                    }
                }
            }

            return new SignatureCheck(fieldName, signerName, issuer, time, reason, integrity, coversAll, trusted, problem,
                tsTime, tsValid, tsAuthority);
        }
        catch (Exception ex)
        {
            return new SignatureCheck(fieldName, signerName, null, time, reason, false, false, false, ex.Message);
        }
    }

    /// <summary>Quita el relleno de ceros que sigue a la estructura DER.</summary>
    private static byte[] TrimDer(byte[] data)
    {
        if (data.Length < 2 || data[0] != 0x30) return data;
        int lengthByte = data[1];
        long total;
        if (lengthByte < 0x80)
        {
            total = 2 + lengthByte;
        }
        else
        {
            int n = lengthByte & 0x7F;
            if (n == 0 || n > 4 || data.Length < 2 + n) return data;
            long len = 0;
            for (int i = 0; i < n; i++) len = (len << 8) | data[2 + i];
            total = 2 + n + len;
        }
        return total <= data.Length ? data[..(int)total] : data;
    }

    private static DateTimeOffset? ParsePdfDate(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        string s = text.StartsWith("D:", StringComparison.Ordinal) ? text[2..] : text;
        string digits = new string(s.TakeWhile(char.IsDigit).ToArray());
        if (digits.Length < 8) return null;
        digits = digits.PadRight(14, '0')[..14];
        if (!DateTime.TryParseExact(digits, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return null;
        string rest = s[Math.Min(s.Length, s.TakeWhile(char.IsDigit).Count())..];
        TimeSpan offset = TimeSpan.Zero;
        if (rest.Length >= 3 && (rest[0] == '+' || rest[0] == '-'))
        {
            var parts = rest[1..].Replace("'", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int h = parts.Length > 0 && int.TryParse(parts[0], out int hh) ? hh : 0;
            int m = parts.Length > 1 && int.TryParse(parts[1], out int mm) ? mm : 0;
            offset = new TimeSpan(h, m, 0);
            if (rest[0] == '-') offset = -offset;
        }
        try { return new DateTimeOffset(dt, offset); } catch { return null; }
    }
}
