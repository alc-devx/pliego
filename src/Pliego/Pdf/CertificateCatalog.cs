using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace Pliego.Pdf;

public enum CertificateKind { Personal, Representative, CompanySeal, Dnie, PublicEmployee, Test, Other }

/// <summary>Un certificado del equipo con su tipo y, si no se puede usar para firmar, el motivo.</summary>
public sealed record CertificateEntry(
    X509Certificate2 Certificate,
    string StoreLabel,
    CertificateKind Kind,
    string KindLabel,
    string Holder,
    string? Organization,
    string Issuer,
    bool Qualified,
    string? Problem)
{
    public bool Usable => Problem is null;
    public DateTime NotAfter => Certificate.NotAfter;
}

/// <summary>
/// Busca todos los certificados del equipo (usuario y equipo, incluidos los de tarjetas/DNIe que Windows
/// tiene cargados) y los clasifica: persona física, representante de empresa, sello de empresa, DNIe...
/// </summary>
public static class CertificateCatalog
{
    private static readonly (StoreLocation Location, string Label)[] Stores =
    {
        (StoreLocation.CurrentUser, "Usuario"),
        (StoreLocation.LocalMachine, "Equipo")
    };

    // OID de políticas y campos
    private const string FnmtRepresentativePolicy = "1.3.6.1.4.1.5734.3.11";
    private const string EtsiQcpNatural = "0.4.0.194112.1.0", EtsiQcpLegal = "0.4.0.194112.1.1",
        EtsiQcpNaturalQscd = "0.4.0.194112.1.2", EtsiQcpLegalQscd = "0.4.0.194112.1.3";
    private const string SpanishPublicEmployeePolicy = "2.16.724.1.3.5.7";
    private const string SpanishSealPolicy = "2.16.724.1.3.5.6";
    private const string QcStatements = "1.3.6.1.5.5.7.1.3";

    /// <summary>Todos los certificados personales (con o sin clave), los utilizables primero.</summary>
    public static List<CertificateEntry> LoadAll(List<string>? errors = null)
    {
        var result = new List<CertificateEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (location, label) in Stores)
        {
            try
            {
                using var store = new X509Store(StoreName.My, location);
                store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                foreach (var cert in store.Certificates)
                {
                    if (!seen.Add(cert.Thumbprint)) continue;
                    try
                    {
                        result.Add(Describe(cert, label));
                    }
                    catch (Exception ex)
                    {
                        errors?.Add($"{cert.Subject}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                errors?.Add($"Almacén {label}: {ex.Message}");
            }
        }
        return result
            .OrderBy(e => e.Usable ? 0 : 1)
            .ThenBy(e => e.Kind == CertificateKind.Test ? 1 : 0)
            .ThenBy(e => e.Holder, StringComparer.CurrentCultureIgnoreCase)
            .ThenByDescending(e => e.NotAfter)
            .ToList();
    }

    public static CertificateEntry Describe(X509Certificate2 cert, string storeLabel = "Usuario")
    {
        var subject = ReadNames(cert.SubjectName);
        var policies = ReadPolicies(cert);
        string issuer = cert.GetNameInfo(X509NameType.SimpleName, true);
        string cn = subject.GetValueOrDefault("2.5.4.3") ?? cert.GetNameInfo(X509NameType.SimpleName, false);
        bool selfSigned = cert.SubjectName.RawData.AsSpan().SequenceEqual(cert.IssuerName.RawData);
        bool hasPerson = subject.ContainsKey("2.5.4.42") || subject.ContainsKey("2.5.4.4");
        bool hasOrgId = subject.ContainsKey("2.5.4.97");
        bool qualified = cert.Extensions.Any(e => e.Oid?.Value == QcStatements) ||
                         policies.Any(p => p.StartsWith("0.4.0.194112.1.", StringComparison.Ordinal));

        CertificateKind kind;
        if (selfSigned) kind = CertificateKind.Test;
        else if (issuer.Contains("DNIE", StringComparison.OrdinalIgnoreCase)) kind = CertificateKind.Dnie;
        else if (policies.Any(p => p.StartsWith(FnmtRepresentativePolicy, StringComparison.Ordinal)) ||
                 Regex.IsMatch(cn, @"\(\s*R\s*:", RegexOptions.IgnoreCase) ||
                 Regex.IsMatch(cn, @"^ENTIDAD .+ - NOMBRE ", RegexOptions.IgnoreCase) ||
                 (hasOrgId && hasPerson))
            kind = CertificateKind.Representative;
        else if (policies.Contains(EtsiQcpLegal) || policies.Contains(EtsiQcpLegalQscd) ||
                 policies.Any(p => p.StartsWith(SpanishSealPolicy, StringComparison.Ordinal)) ||
                 (hasOrgId && !hasPerson))
            kind = CertificateKind.CompanySeal;
        else if (policies.Any(p => p.StartsWith(SpanishPublicEmployeePolicy, StringComparison.Ordinal)))
            kind = CertificateKind.PublicEmployee;
        else if (hasPerson || policies.Contains(EtsiQcpNatural) || policies.Contains(EtsiQcpNaturalQscd) ||
                 Regex.IsMatch(cn, "[0-9XYZ][0-9]{7}[A-Z]"))
            kind = CertificateKind.Personal;
        else
            kind = CertificateKind.Other;

        string kindLabel = kind switch
        {
            CertificateKind.Personal => "Persona física",
            CertificateKind.Representative => "Representante de empresa",
            CertificateKind.CompanySeal => "Sello de empresa",
            CertificateKind.Dnie => cn.Contains("AUTENTICACI", StringComparison.OrdinalIgnoreCase)
                ? "DNIe (autenticación)"
                : cn.Contains("FIRMA", StringComparison.OrdinalIgnoreCase) ? "DNIe (firma)" : "DNIe",
            CertificateKind.PublicEmployee => "Empleado público",
            CertificateKind.Test => "De pruebas (autofirmado)",
            _ => "Otro"
        };

        // Formato antiguo de la FNMT ("ENTIDAD X - CIF ..."): la empresa va en el CN (O es "FNMT")
        var oldFormat = Regex.Match(cn, @"^ENTIDAD (.+?) - CIF", RegexOptions.IgnoreCase);
        string? organization = oldFormat.Success ? oldFormat.Groups[1].Value.Trim() : subject.GetValueOrDefault("2.5.4.10");
        if (kind is not (CertificateKind.Representative or CertificateKind.CompanySeal or CertificateKind.PublicEmployee))
            organization = null;

        return new CertificateEntry(cert, storeLabel, kind, kindLabel, PdfSigner.FriendlyName(cert), organization,
            issuer, qualified, Problem(cert, kind, policies));
    }

    /// <summary>Por qué no se puede firmar con este certificado (null si se puede).</summary>
    private static string? Problem(X509Certificate2 cert, CertificateKind kind, HashSet<string> policies)
    {
        var now = DateTime.Now;
        if (!cert.HasPrivateKey)
            return "Falta la clave privada: solo está instalado el certificado público. Hay que importar la copia " +
                   "de seguridad (.pfx o .p12) con su contraseña.";
        if (cert.NotAfter < now) return $"Caducado el {cert.NotAfter:dd/MM/yyyy}. Hay que renovarlo.";
        if (cert.NotBefore > now) return $"Todavía no es válido (desde el {cert.NotBefore:dd/MM/yyyy}).";
        if (kind == CertificateKind.Test) return "Autofirmado (de pruebas o de algún programa): no sirve para firmar documentos.";

        var usage = cert.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault();
        if (usage is not null &&
            (usage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) == 0)
            return "Este certificado no permite firmar (solo cifrado).";

        var eku = cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
        if (eku is not null && eku.EnhancedKeyUsages.Count > 0)
        {
            var allowed = new[]
            {
                "2.5.29.37.0", "1.3.6.1.5.5.7.3.2", "1.3.6.1.5.5.7.3.4", "1.3.6.1.4.1.311.10.3.12",
                "1.2.840.113583.1.1.5", "1.3.6.1.5.5.7.3.36", "1.3.6.1.4.1.311.20.2.2"
            };
            bool ok = eku.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value is not null && allowed.Contains(o.Value));
            if (!ok)
            {
                string uses = string.Join(", ", eku.EnhancedKeyUsages.Cast<Oid>().Select(o => o.FriendlyName ?? o.Value));
                return $"Solo sirve para otros usos ({uses}), no para firmar documentos.";
            }
        }
        _ = policies;
        return null;
    }

    private static Dictionary<string, string> ReadNames(X500DistinguishedName name)
    {
        var values = new Dictionary<string, string>();
        try
        {
            foreach (var rdn in name.EnumerateRelativeDistinguishedNames())
            {
                if (rdn.HasMultipleElements) continue;
                string? oid = rdn.GetSingleElementType().Value;
                string? value = rdn.GetSingleElementValue();
                if (oid is not null && value is not null) values.TryAdd(oid, value);
            }
        }
        catch (CryptographicException)
        {
        }
        return values;
    }

    private static HashSet<string> ReadPolicies(X509Certificate2 cert)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var extension = cert.Extensions.FirstOrDefault(e => e.Oid?.Value == "2.5.29.32");
        if (extension is null) return result;
        try
        {
            var reader = new AsnReader(extension.RawData, AsnEncodingRules.DER);
            var sequence = reader.ReadSequence();
            while (sequence.HasData)
            {
                var info = sequence.ReadSequence();
                result.Add(info.ReadObjectIdentifier());
            }
        }
        catch (Exception)
        {
            // extensión mal formada: se ignora
        }
        return result;
    }

    /// <summary>Texto corto para listas: "Nombre — tipo — emisor (caduca ...)".</summary>
    public static string Summary(CertificateEntry entry)
    {
        string org = entry.Organization is null ? "" : $" ({ToTitle(entry.Organization)})";
        return $"{entry.Holder}{org}   —   {entry.KindLabel}{(entry.Qualified ? ", cualificado" : "")}   —   " +
               $"{entry.Issuer}   (caduca {entry.NotAfter:dd/MM/yyyy})";
    }

    public static string ToTitle(string text)
    {
        var culture = CultureInfo.GetCultureInfo("es-ES");
        return text == text.ToUpper(culture) ? culture.TextInfo.ToTitleCase(text.ToLower(culture)) : text;
    }

    /// <summary>Importa una copia de seguridad .pfx/.p12 al almacén personal del usuario.</summary>
    public static X509Certificate2 ImportPfx(string path, string password)
    {
        var collection = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, password,
            X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet);
        X509Certificate2? personal = null;
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        foreach (var cert in collection)
        {
            if (!cert.HasPrivateKey) continue; // los de la cadena (CA) no se instalan en "Personal"
            store.Add(cert);
            personal ??= cert;
        }
        return personal ?? throw new CryptographicException("El archivo no contiene ningún certificado con clave privada.");
    }
}
