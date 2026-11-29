using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using static Pliego.Pdf.PdfiumNative;

namespace Pliego.Pdf;

public enum FormFieldKind { Unknown, PushButton, CheckBox, RadioButton, ComboBox, ListBox, Text, Signature }

/// <summary>Un campo de formulario (AcroForm) de una página, con su posición normalizada (0..1) en pantalla.</summary>
public sealed record FormFieldInfo(
    int PageIndex,
    int AnnotIndex,
    string Name,
    FormFieldKind Kind,
    Rect Bounds,
    string Value,
    bool Checked,
    bool ReadOnly,
    bool Multiline,
    bool Password,
    IReadOnlyList<string> Options,
    int SelectedOption);

/// <summary>
/// Rellenar formularios PDF con el propio motor de PDFium: así los valores, las casillas y la apariencia
/// de cada campo quedan como los dejaría Acrobat (y se ven en cualquier lector).
/// </summary>
public sealed partial class PdfDocument
{
    private const int FPDF_ANNOT_WIDGET = 20;
    private const int FieldFlagReadOnly = 1, FieldFlagMultiline = 1 << 12, FieldFlagPassword = 1 << 13;

    /// <summary>True si el documento tiene un formulario rellenable (no XFA).</summary>
    public bool HasForm
    {
        get
        {
            lock (Sync)
            {
                ThrowIfDisposed();
                return _form != IntPtr.Zero && FPDF_GetFormType(_doc) == 1;
            }
        }
    }

    /// <summary>True si es un formulario XFA (el formato de Adobe LiveCycle), que PDFium no rellena.</summary>
    public bool IsXfaForm
    {
        get
        {
            lock (Sync)
            {
                ThrowIfDisposed();
                int type = FPDF_GetFormType(_doc);
                return type is 2 or 3;
            }
        }
    }

    public List<FormFieldInfo> GetFormFields(int pageIndex)
    {
        var result = new List<FormFieldInfo>();
        lock (Sync)
        {
            ThrowIfDisposed();
            if (_form == IntPtr.Zero) return result;
            WithFormPage(pageIndex, page =>
            {
                int count = FPDFPage_GetAnnotCount(page);
                for (int i = 0; i < count; i++)
                {
                    IntPtr annot = FPDFPage_GetAnnot(page, i);
                    if (annot == IntPtr.Zero) continue;
                    try
                    {
                        if (FPDFAnnot_GetSubtype(annot) != FPDF_ANNOT_WIDGET) continue;
                        if (!FPDFAnnot_GetRect(annot, out var r)) continue;
                        var kind = (FormFieldKind)Math.Clamp(FPDFAnnot_GetFormFieldType(_form, annot), 0, 7);
                        int flags = FPDFAnnot_GetFormFieldFlags(_form, annot);
                        var options = new List<string>();
                        int selected = -1;
                        if (kind is FormFieldKind.ComboBox or FormFieldKind.ListBox)
                        {
                            int n = FPDFAnnot_GetOptionCount(_form, annot);
                            for (int o = 0; o < n; o++)
                            {
                                options.Add(ReadWide((buffer, length) => FPDFAnnot_GetOptionLabel(_form, annot, o, buffer, length)));
                                if (selected < 0 && FPDFAnnot_IsOptionSelected(_form, annot, o)) selected = o;
                            }
                        }
                        result.Add(new FormFieldInfo(
                            pageIndex, i,
                            ReadWide((buffer, length) => FPDFAnnot_GetFormFieldName(_form, annot, buffer, length)),
                            kind,
                            NormalizedBounds(page, Math.Min(r.Left, r.Right), Math.Min(r.Top, r.Bottom), Math.Max(r.Left, r.Right), Math.Max(r.Top, r.Bottom)),
                            ReadWide((buffer, length) => FPDFAnnot_GetFormFieldValue(_form, annot, buffer, length)),
                            kind is FormFieldKind.CheckBox or FormFieldKind.RadioButton && FPDFAnnot_IsChecked(_form, annot),
                            (flags & FieldFlagReadOnly) != 0,
                            kind == FormFieldKind.Text && (flags & FieldFlagMultiline) != 0,
                            kind == FormFieldKind.Text && (flags & FieldFlagPassword) != 0,
                            options, selected));
                    }
                    finally
                    {
                        FPDFPage_CloseAnnot(annot);
                    }
                }
            });
        }
        return result;
    }

    /// <summary>Escribe el texto de un campo (sustituye lo que hubiera).</summary>
    public void SetFieldText(int pageIndex, int annotIndex, string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\n', '\r');
        WithFocusedField(pageIndex, annotIndex, (page, _) =>
        {
            FORM_SelectAllText(_form, page);
            FORM_ReplaceSelection(_form, page, text);
        });
    }

    /// <summary>Marca o desmarca una casilla o un botón de opción (como un clic encima).</summary>
    public void ClickField(int pageIndex, int annotIndex)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            if (_form == IntPtr.Zero) return;
            WithFormPage(pageIndex, page =>
            {
                IntPtr annot = FPDFPage_GetAnnot(page, annotIndex);
                if (annot == IntPtr.Zero) return;
                try
                {
                    if (!FPDFAnnot_GetRect(annot, out var r)) return;
                    double x = (r.Left + r.Right) / 2, y = (r.Top + r.Bottom) / 2;
                    FORM_OnMouseMove(_form, page, 0, x, y);
                    FORM_OnLButtonDown(_form, page, 0, x, y);
                    FORM_OnLButtonUp(_form, page, 0, x, y);
                    FORM_ForceToKillFocus(_form);
                }
                finally
                {
                    FPDFPage_CloseAnnot(annot);
                }
            });
            Touch();
        }
    }

    /// <summary>Elige una opción de una lista desplegable o de un cuadro de lista.</summary>
    public void SelectFieldOption(int pageIndex, int annotIndex, int option)
    {
        WithFocusedField(pageIndex, annotIndex, (page, _) => FORM_SetIndexSelected(_form, page, option, true));
    }

    private void WithFocusedField(int pageIndex, int annotIndex, Action<IntPtr, IntPtr> action)
    {
        lock (Sync)
        {
            ThrowIfDisposed();
            if (_form == IntPtr.Zero) throw new InvalidOperationException("El documento no tiene formulario.");
            WithFormPage(pageIndex, page =>
            {
                IntPtr annot = FPDFPage_GetAnnot(page, annotIndex);
                if (annot == IntPtr.Zero) throw new InvalidOperationException("No se encontró el campo.");
                try
                {
                    if (!FORM_SetFocusedAnnot(_form, annot)) throw new InvalidOperationException("No se pudo activar el campo.");
                    action(page, annot);
                    FORM_ForceToKillFocus(_form); // guarda el valor y regenera la apariencia
                }
                finally
                {
                    FPDFPage_CloseAnnot(annot);
                }
            });
            Touch();
        }
    }

    private void WithFormPage(int pageIndex, Action<IntPtr> action)
    {
        IntPtr page = LoadPageOrThrow(pageIndex);
        FORM_OnAfterLoadPage(page, _form);
        try
        {
            action(page);
        }
        finally
        {
            FORM_OnBeforeClosePage(page, _form);
            FPDF_ClosePage(page);
        }
    }

    private delegate uint WideReader(byte[]? buffer, uint length);

    /// <summary>Lee una cadena UTF-16 de PDFium (primero pregunta el tamaño, luego la copia).</summary>
    private static string ReadWide(WideReader reader)
    {
        uint length = reader(null, 0);
        if (length <= 2) return string.Empty;
        var buffer = new byte[length];
        reader(buffer, length);
        return Encoding.Unicode.GetString(buffer, 0, (int)length - 2);
    }
}
