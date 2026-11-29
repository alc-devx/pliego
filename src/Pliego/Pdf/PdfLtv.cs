using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Pliego.Pdf.Low;

namespace Pliego.Pdf;

/// <summary>Resumen de la información de validación a largo plazo (DSS) de un PDF.</summary>
public sealed record LtvSummary(int Certificates, int Crls, int Ocsps);

/// <summary>
/// Validación a largo plazo (PAdES-B-LT): añade al PDF, en una actualización incremental posterior
/// a la firma, un diccionario DSS con los certificados de la cadena y sus listas de revocación (CRL).
/// Así la firma se puede validar años después aunque el certificado haya caducado.
/// Añadir el DSS después de firmar está permitido y no invalida la firma.
/// </summary>
public static class PdfLtv
{
    private const int MaxCrlBytes = 8 * 1024 * 1024;

    /// <summary>Devuelve el PDF con el DSS añadido y cuántos elementos se incluyeron.</summary>
    public static (byte[] Pdf, LtvSummary Added) AddValidationInfo(byte[] signedPdf)
    {
        var reader = new PdfFileReader(signedPdf);
        if (reader.StartXref <= 0) throw new PdfFormatException("La tabla de referencias del PDF está dañada.");

        // 1) Certificados de todas las firmas y de sus sellos de tiempo
        var collected = new Dictionary<string, X509Certificate2>();
        foreach (var cms in SignatureBlobs(reader))
        {
            foreach (var cert in cms.Certificates) collected.TryAdd(cert.Thumbprint, cert);
            foreach (var signer in cms.SignerInfos)
            {
                foreach (var attribute in signer.UnsignedAttributes)
                {
                    if (attribute.Oid.Value != "1.2.840.113549.1.9.16.2.14") continue;
                    foreach (var value in attribute.Values)
                        if (Rfc3161TimestampToken.TryDecode(value.RawData, out var token, out _) && token is not null)
                            foreach (var cert in token.AsSignedCms().Certificates) collected.TryAdd(cert.Thumbprint, cert);
                }
            }
        }

        // 2) Completar cadenas (intermedias y raíces del almacén de Windows)
        var all = new Dictionary<string, X509Certificate2>(collected);
        foreach (var cert in collected.Values.ToList())
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority |
                                                  X509VerificationFlags.IgnoreNotTimeValid;
            chain.ChainPolicy.ExtraStore.AddRange(collected.Values.ToArray());
            chain.Build(cert);
            foreach (var element in chain.ChainElements) all.TryAdd(element.Certificate.Thumbprint, element.Certificate);
        }

        // 3) Listas de revocación de cada certificado (menos las raíces autofirmadas)
        var crls = new List<byte[]>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) })
        {
            foreach (var cert in all.Values)
            {
                if (cert.SubjectName.RawData.AsSpan().SequenceEqual(cert.IssuerName.RawData)) continue;
                foreach (var url in CrlUrls(cert))
                {
                    if (!seenUrls.Add(url)) continue;
                    try
                    {
                        byte[] data = http.GetByteArrayAsync(url).GetAwaiter().GetResult();
                        if (data.Length > 0 && data.Length <= MaxCrlBytes && data[0] == 0x30)
                        {
                            crls.Add(data);
                            break; // con una CRL válida por certificado basta
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(ex, "No se pudo descargar la CRL " + url);
                    }
                }
            }
        }

        // 4) Escribir el DSS (fusionando con uno anterior si existe)
        int next = reader.Size;
        var updates = new List<(int Number, int Generation, PdfObj Object)>();
        var certRefs = new PdfArray();
        var crlRefs = new PdfArray();
        var ocspRefs = new PdfArray();

        var catalog = reader.Catalog.Clone();
        if (reader.Resolve(catalog.Get("DSS")) is PdfDict oldDss)
        {
            if (reader.Resolve(oldDss.Get("Certs")) is PdfArray c) certRefs.Items.AddRange(c.Items);
            if (reader.Resolve(oldDss.Get("CRLs")) is PdfArray r) crlRefs.Items.AddRange(r.Items);
            if (reader.Resolve(oldDss.Get("OCSPs")) is PdfArray o) ocspRefs.Items.AddRange(o.Items);
        }

        foreach (var cert in all.Values)
        {
            int n = next++;
            updates.Add((n, 0, new PdfStream(new PdfDict(), cert.RawData)));
            certRefs.Items.Add(new PdfRef(n, 0));
        }
        foreach (var crl in crls)
        {
            int n = next++;
            updates.Add((n, 0, new PdfStream(new PdfDict(), crl)));
            crlRefs.Items.Add(new PdfRef(n, 0));
        }

        var dss = new PdfDict();
        dss.Set("Type", new PdfName("DSS"));
        dss.Set("Certs", certRefs);
        if (crlRefs.Items.Count > 0) dss.Set("CRLs", crlRefs);
        if (ocspRefs.Items.Count > 0) dss.Set("OCSPs", ocspRefs);
        int dssNumber = next++;
        updates.Add((dssNumber, 0, dss));

        catalog.Set("DSS", new PdfRef(dssNumber, 0));
        var catalogRef = reader.CatalogRef;
        updates.Add((catalogRef.Number, catalogRef.Generation, catalog));

        byte[] output = PdfSigner.AppendIncrementalUpdate(signedPdf, reader, updates, next);
        return (output, new LtvSummary(all.Count, crls.Count, 0));
    }

    /// <summary>Cuántos certificados, CRL y respuestas OCSP hay en el DSS del documento (null si no tiene).</summary>
    public static LtvSummary? Summary(byte[] pdf)
    {
        try
        {
            var reader = new PdfFileReader(pdf);
            if (reader.Resolve(reader.Catalog.Get("DSS")) is not PdfDict dss) return null;
            int Count(string key) => (reader.Resolve(dss.Get(key)) as PdfArray)?.Items.Count ?? 0;
            return new LtvSummary(Count("Certs"), Count("CRLs"), Count("OCSPs"));
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<SignedCms> SignatureBlobs(PdfFileReader reader)
    {
        if (reader.Resolve(reader.Catalog.Get("AcroForm")) is not PdfDict form) yield break;
        if (reader.Resolve(form.Get("Fields")) is not PdfArray fields) yield break;
        var stack = new Stack<PdfObj>(fields.Items);
        var visited = new HashSet<int>();
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is PdfRef r && !visited.Add(r.Number)) continue;
            if (reader.Resolve(node) is not PdfDict dict) continue;
            if (reader.Resolve(dict.Get("Kids")) is PdfArray kids)
                foreach (var kid in kids.Items) stack.Push(kid);
            if (reader.Resolve(dict.Get("V")) is not PdfDict sig || sig.GetName("Type") is not ("Sig" or null)) continue;
            if (reader.Resolve(sig.Get("Contents")) is not PdfString contents) continue;
            SignedCms? cms = null;
            try
            {
                cms = new SignedCms();
                cms.Decode(TrimDer(contents.Bytes));
            }
            catch (CryptographicException)
            {
                cms = null;
            }
            if (cms is not null) yield return cms;
        }
    }

    private static byte[] TrimDer(byte[] data)
    {
        if (data.Length < 2 || data[0] != 0x30) return data;
        int lengthByte = data[1];
        long total;
        if (lengthByte < 0x80) total = 2 + lengthByte;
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

    /// <summary>URLs http(s) de la extensión "CRL Distribution Points" (2.5.29.31).</summary>
    private static IEnumerable<string> CrlUrls(X509Certificate2 cert)
    {
        var extension = cert.Extensions["2.5.29.31"];
        if (extension is null) yield break;
        byte[] raw = extension.RawData;
        // Las URL van como GeneralName uniformResourceIdentifier: etiqueta [6] = 0x86, longitud, texto
        for (int i = 0; i + 2 < raw.Length; i++)
        {
            if (raw[i] != 0x86) continue;
            int length = raw[i + 1];
            int start = i + 2;
            if (length >= 0x80)
            {
                int n = length & 0x7F;
                if (n is 0 or > 2 || i + 2 + n > raw.Length) continue;
                length = 0;
                for (int k = 0; k < n; k++) length = (length << 8) | raw[i + 2 + k];
                start = i + 2 + n;
            }
            if (start + length > raw.Length) continue;
            string url = System.Text.Encoding.ASCII.GetString(raw, start, length);
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                yield return url;
        }
    }
}
