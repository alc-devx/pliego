using System.Security.Cryptography;
using System.Text;
using Pliego.Pdf.Low;

namespace Pliego.Pdf;

/// <summary>Qué puede hacer quien abre el PDF con la contraseña de apertura (la de propietario lo permite todo).</summary>
public sealed record PdfPermissions(bool Print = true, bool Copy = true, bool Edit = false, bool Comment = true, bool FillForms = true);

/// <summary>
/// Protege un PDF con contraseña: cifrado AES de 256 bits (el estándar actual de PDF, «revisión 6», el mismo que usa
/// Acrobat). Se reescribe el documento entero y se cifran todos sus textos y contenidos con una clave aleatoria.
/// </summary>
public static class PdfEncryptor
{
    public static byte[] Encrypt(byte[] plainPdf, string openPassword, string? ownerPassword, PdfPermissions permissions)
    {
        if (string.IsNullOrEmpty(openPassword) && string.IsNullOrEmpty(ownerPassword))
            throw new ArgumentException("Hace falta al menos una contraseña.");
        // Sin contraseña de propietario se usa una aleatoria: así nadie puede quitar las restricciones
        ownerPassword = string.IsNullOrEmpty(ownerPassword) ? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)) : ownerPassword;

        var reader = new PdfFileReader(plainPdf);
        if (reader.IsEncrypted) throw new InvalidOperationException("El PDF ya está cifrado.");
        byte[] fileKey = RandomNumberGenerator.GetBytes(32);

        byte[] user = PasswordBytes(openPassword);
        byte[] owner = PasswordBytes(ownerPassword);
        byte[] userValidationSalt = RandomNumberGenerator.GetBytes(8), userKeySalt = RandomNumberGenerator.GetBytes(8);
        byte[] u = Concat(Hash(user, userValidationSalt, Array.Empty<byte>()), userValidationSalt, userKeySalt);
        byte[] ue = AesNoPadding(Hash(user, userKeySalt, Array.Empty<byte>()), fileKey);
        byte[] ownerValidationSalt = RandomNumberGenerator.GetBytes(8), ownerKeySalt = RandomNumberGenerator.GetBytes(8);
        byte[] o = Concat(Hash(owner, ownerValidationSalt, u), ownerValidationSalt, ownerKeySalt);
        byte[] oe = AesNoPadding(Hash(owner, ownerKeySalt, u), fileKey);

        int p = unchecked((int)0xFFFFF0C0); // bits reservados a 1
        if (permissions.Print) p |= 4 | 2048;
        if (permissions.Edit) p |= 8 | 1024;
        if (permissions.Copy) p |= 16;
        if (permissions.Comment) p |= 32;
        if (permissions.FillForms) p |= 256;
        p |= 512; // accesibilidad siempre permitida
        var perms = new byte[16];
        BitConverter.GetBytes(p).CopyTo(perms, 0);
        perms[4] = perms[5] = perms[6] = perms[7] = 0xFF;
        perms[8] = (byte)'T';
        perms[9] = (byte)'a';
        perms[10] = (byte)'d';
        perms[11] = (byte)'b';
        RandomNumberGenerator.GetBytes(4).CopyTo(perms, 12);
        byte[] permsEncrypted;
        using (var aes = Aes.Create())
        {
            aes.Key = fileKey;
            permsEncrypted = aes.EncryptEcb(perms, PaddingMode.None);
        }

        var writer = new PdfWriter();
        writer.Raw("%PDF-1.7\n%âãÏÓ\n");
        var offsets = new SortedDictionary<int, (long At, int Gen)>();
        int size = reader.Size;
        foreach (int number in reader.ObjectNumbers)
        {
            var obj = reader.GetObject(number);
            if (obj is PdfNull) continue;
            if (obj is PdfStream { Dict: var d } && d.GetName("Type") is "XRef" or "ObjStm") continue;
            int gen = reader.GetGeneration(number);
            offsets[number] = (writer.Position, gen);
            writer.Raw($"{number} {gen} obj\n");
            EncryptObject(obj, fileKey).WriteTo(writer);
            writer.Raw("\nendobj\n");
        }

        int encryptNumber = size;
        var filter = new PdfDict();
        filter.Set("CFM", new PdfName("AESV3"));
        filter.Set("AuthEvent", new PdfName("DocOpen"));
        filter.Set("Length", new PdfNumber(32));
        var filters = new PdfDict();
        filters.Set("StdCF", filter);
        var encrypt = new PdfDict();
        encrypt.Set("Filter", new PdfName("Standard"));
        encrypt.Set("V", new PdfNumber(5));
        encrypt.Set("R", new PdfNumber(6));
        encrypt.Set("Length", new PdfNumber(256));
        encrypt.Set("CF", filters);
        encrypt.Set("StmF", new PdfName("StdCF"));
        encrypt.Set("StrF", new PdfName("StdCF"));
        encrypt.Set("O", new PdfString(o));
        encrypt.Set("U", new PdfString(u));
        encrypt.Set("OE", new PdfString(oe));
        encrypt.Set("UE", new PdfString(ue));
        encrypt.Set("P", new PdfNumber(p));
        encrypt.Set("Perms", new PdfString(permsEncrypted));
        encrypt.Set("EncryptMetadata", new PdfBool(true));
        offsets[encryptNumber] = (writer.Position, 0);
        writer.Raw($"{encryptNumber} 0 obj\n");
        encrypt.WriteTo(writer);
        writer.Raw("\nendobj\n");

        long xref = writer.Position;
        int total = encryptNumber + 1;
        writer.Raw($"xref\n0 {total}\n0000000000 65535 f \n");
        for (int i = 1; i < total; i++)
            writer.Raw(offsets.TryGetValue(i, out var at) ? $"{at.At:D10} {at.Gen:D5} n \n" : "0000000000 65535 f \n");
        var trailer = new PdfDict();
        trailer.Set("Size", new PdfNumber(total));
        trailer.Set("Root", reader.CatalogRef);
        if (reader.Trailer?.Get("Info") is PdfRef info) trailer.Set("Info", info);
        trailer.Set("Encrypt", new PdfRef(encryptNumber, 0));
        byte[] id = RandomNumberGenerator.GetBytes(16);
        trailer.Set("ID", new PdfArray(new PdfObj[] { new PdfString(id), new PdfString(id) }));
        writer.Raw("trailer\n");
        trailer.WriteTo(writer);
        writer.Raw($"\nstartxref\n{xref}\n%%EOF\n");
        return writer.ToArray();
    }

    // ---- cifrado de cada objeto (AES-256-CBC con vector aleatorio delante, como pide la norma)

    private static PdfObj EncryptObject(PdfObj obj, byte[] key) => obj switch
    {
        PdfString s => new PdfString(AesCbc(key, s.Bytes)),
        PdfArray a => new PdfArray(a.Items.Select(i => EncryptObject(i, key))),
        PdfStream s => new PdfStream((PdfDict)EncryptObject(s.Dict, key), AesCbc(key, s.Data)),
        PdfDict d => EncryptDict(d, key),
        _ => obj
    };

    private static PdfDict EncryptDict(PdfDict d, byte[] key)
    {
        var copy = new PdfDict();
        foreach (var (name, value) in d.Entries) copy.Set(name, EncryptObject(value, key));
        return copy;
    }

    private static byte[] AesCbc(byte[] key, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        byte[] iv = RandomNumberGenerator.GetBytes(16);
        return Concat(iv, aes.EncryptCbc(data, iv, PaddingMode.PKCS7));
    }

    private static byte[] AesNoPadding(byte[] key, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(data, new byte[16], PaddingMode.None);
    }

    // ---- algoritmo 2.B de ISO 32000-2 (hash de la contraseña para la revisión 6)

    private static byte[] Hash(byte[] password, byte[] salt, byte[] userKey)
    {
        byte[] k = SHA256.HashData(Concat(password, salt, userKey));
        using var aes = Aes.Create();
        for (int round = 0; ; round++)
        {
            byte[] block = Concat(password, k, userKey);
            var k1 = new byte[block.Length * 64];
            for (int i = 0; i < 64; i++) block.CopyTo(k1, i * block.Length);
            aes.Key = k[..16];
            byte[] e = aes.EncryptCbc(k1, k[16..32], PaddingMode.None);
            int mod = 0;
            for (int i = 0; i < 16; i++) mod += e[i];
            k = (mod % 3) switch { 0 => SHA256.HashData(e), 1 => SHA384.HashData(e), _ => SHA512.HashData(e) };
            if (round >= 63 && e[^1] <= round - 31) break;
        }
        return k[..32];
    }

    private static byte[] PasswordBytes(string password)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormKC));
        return bytes.Length > 127 ? bytes[..127] : bytes;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        int at = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, at);
            at += part.Length;
        }
        return result;
    }
}
