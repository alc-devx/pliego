using System.IO.Compression;
using Pliego.Pdf.Low;

namespace Pliego.Pdf;

/// <summary>
/// Une los varios flujos de contenido de una página en uno solo.
/// PDFium guarda cada objeto en el flujo del que salió, así que "traer al frente" o "enviar al fondo"
/// solo funciona entre objetos del mismo flujo; con un único flujo, el orden se puede cambiar libremente.
/// El resultado se ve exactamente igual: el PDF define varios flujos como su concatenación.
/// </summary>
public static class ContentMerger
{
    /// <summary>Devuelve el PDF con la página unificada, o null si ya tenía un solo flujo (o no se puede).</summary>
    public static byte[]? MergePageContents(byte[] pdf, int pageIndex)
    {
        var reader = new PdfFileReader(pdf);
        if (reader.IsEncrypted || reader.StartXref <= 0) return null;
        var pages = reader.GetPageRefs();
        if (pageIndex < 0 || pageIndex >= pages.Count) return null;
        var pageRef = pages[pageIndex];
        if (reader.Resolve(pageRef) is not PdfDict page) return null;

        var contents = reader.Resolve(page.Get("Contents"));
        if (contents is not PdfArray array || array.Items.Count < 2) return null;

        using var merged = new MemoryStream();
        foreach (var item in array.Items)
        {
            if (reader.Resolve(item) is not PdfStream stream) continue;
            byte[] data = reader.Decode(stream);
            merged.Write(data);
            merged.WriteByte((byte)'\n');
        }

        byte[] compressed;
        using (var output = new MemoryStream())
        {
            using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
                zlib.Write(merged.GetBuffer(), 0, (int)merged.Length);
            compressed = output.ToArray();
        }

        int next = reader.Size;
        var streamDict = new PdfDict();
        streamDict.Set("Filter", new PdfName("FlateDecode"));
        var newPage = page.Clone();
        newPage.Set("Contents", new PdfRef(next, 0));
        var updates = new List<(int Number, int Generation, PdfObj Object)>
        {
            (next, 0, new PdfStream(streamDict, compressed)),
            (pageRef.Number, pageRef.Generation, newPage)
        };
        return PdfSigner.AppendIncrementalUpdate(pdf, reader, updates, next + 1);
    }
}
