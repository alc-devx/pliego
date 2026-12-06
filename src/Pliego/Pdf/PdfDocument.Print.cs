using static Pliego.Pdf.PdfiumNative;

namespace Pliego.Pdf;

/// <summary>Imprimir en vectores (texto y líneas nítidos, trabajos pequeños) en lugar de mandar fotos de las páginas.</summary>
public sealed partial class PdfDocument
{
    private const int AnnotWidget = 20;

    /// <summary>
    /// Copia para imprimir: los campos de formulario y los comentarios que se imprimen quedan fundidos en la página,
    /// así cualquier impresora los dibuja. Devuelve null si algún campo no tiene apariencia (no se podría imprimir
    /// en vectores tal cual se ve): entonces se imprime como imagen.
    /// </summary>
    public PdfDocument? CreatePrintCopy()
    {
        var copy = OpenBytes(SaveToBytes(), Password, null);
        lock (Sync)
        {
            int count = FPDF_GetPageCount(copy._doc);
            for (int i = 0; i < count; i++)
            {
                IntPtr page = FPDF_LoadPage(copy._doc, i);
                if (page == IntPtr.Zero) continue;
                try
                {
                    FPDFPage_Flatten(page, 1);
                }
                finally
                {
                    FPDF_ClosePage(page);
                }
                // Tras fundir hay que volver a cargar la página: si aún quedan campos, no tenían apariencia
                page = FPDF_LoadPage(copy._doc, i);
                if (page == IntPtr.Zero) continue;
                try
                {
                    int annots = FPDFPage_GetAnnotCount(page);
                    for (int a = 0; a < annots; a++)
                    {
                        IntPtr annot = FPDFPage_GetAnnot(page, a);
                        if (annot == IntPtr.Zero) continue;
                        int subtype = FPDFAnnot_GetSubtype(annot);
                        FPDFPage_CloseAnnot(annot);
                        if (subtype == AnnotWidget)
                        {
                            copy.Dispose();
                            return null;
                        }
                    }
                }
                finally
                {
                    FPDF_ClosePage(page);
                }
            }
        }
        return copy;
    }

    /// <summary>Dibuja la página en un dispositivo de Windows (impresora). rotate: 1 = un cuarto de vuelta a la derecha.</summary>
    public void RenderToDevice(int index, IntPtr dc, int x, int y, int width, int height, int rotate)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            IntPtr page = LoadPageOrThrow(index);
            try
            {
                FPDF_RenderPage(dc, page, x, y, width, height, rotate, FPDF_ANNOT | FPDF_PRINTING);
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }
}
