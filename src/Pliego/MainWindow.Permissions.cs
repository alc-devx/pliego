using System.Windows;
using System.Windows.Controls;

namespace Pliego;

/// <summary>Lo que se quiere hacer con el documento, para comprobar si el autor de un PDF protegido lo permite.</summary>
public enum DocAction { Print, Modify, Copy, Annotate, FillForms, Sign }

/// <summary>El autor del PDF no permite esta acción (lo lanza PushUndo: así ningún cambio se cuela por un atajo o un menú).</summary>
public sealed class ActionNotAllowedException : Exception
{
    public ActionNotAllowedException(string message) : base(message) { }
}

/// <summary>
/// Permisos de los PDF protegidos por su autor (sin la contraseña de propietario). No basta con desactivar botones:
/// los atajos de teclado, los menús del clic derecho y arrastrar llegan a los mismos comandos. Por eso se comprueba
/// en cada comando y, como red, en PushUndo, por donde pasa cualquier cambio del documento.
/// </summary>
public partial class MainWindow
{
    private bool Allowed(DocAction action) => _doc is null || IsAllowed(_doc.Permissions, action);

    internal static bool IsAllowed(Pdf.PdfDocument.DocPermissions p, DocAction action)
    {
        if (!p.Restricted) return true;
        return action switch
        {
            DocAction.Print => p.Print,
            DocAction.Copy => p.Copy,
            DocAction.Annotate => p.Annotate,
            DocAction.FillForms => p.FillForms,
            DocAction.Sign => false, // un PDF protegido está cifrado y Pliego aún no firma PDF cifrados
            _ => p.Modify,
        };
    }

    private static string Describe(DocAction action) => action switch
    {
        DocAction.Print => "imprimirlo",
        DocAction.Copy => "copiar su contenido",
        DocAction.Annotate => "añadir ni cambiar comentarios",
        DocAction.FillForms => "rellenar sus campos",
        DocAction.Sign => "firmarlo (está protegido y cifrado)",
        _ => "modificarlo",
    };

    /// <summary>true si se puede; si no, lo dice en la barra de estado.</summary>
    private bool CheckAllowed(DocAction action)
    {
        if (Allowed(action)) return true;
        SetStatus($"El autor de este PDF no permite {Describe(action)}.");
        System.Media.SystemSounds.Beep.Play();
        return false;
    }

    private void RequireAllowed(DocAction action)
    {
        if (!CheckAllowed(action)) throw new ActionNotAllowedException($"El autor de este PDF no permite {Describe(action)}.");
    }

    /// <summary>Desactiva en un menú lo que el documento no permite (se llama justo antes de abrirlo).</summary>
    private void ApplyPermissions(ItemsControl menu, Func<MenuItem, DocAction?> actionOf)
    {
        if (_doc is null || !_doc.Permissions.Restricted) return;
        foreach (var item in menu.Items.OfType<MenuItem>())
            if (actionOf(item) is { } action && !Allowed(action))
            {
                item.IsEnabled = false;
                item.ToolTip = $"El autor de este PDF no permite {Describe(action)}.";
                ToolTipService.SetShowOnDisabled(item, true);
            }
    }

    private static DocAction? ViewerMenuAction(MenuItem item) => (item.Header as string) switch
    {
        "Copiar texto" or "Copiar imagen" or "Guardar imagen como…" => DocAction.Copy,
        "Seleccionar todo en esta página" => null,
        "Firmar con certificado aquí…" => DocAction.Sign,
        string h when h.StartsWith("Borrar comentario", StringComparison.Ordinal) || h == "Leer o cambiar la nota…" => DocAction.Annotate,
        _ => DocAction.Modify,
    };

    private static DocAction? ThumbMenuAction(MenuItem item) => (item.Header as string) switch
    {
        "Imprimir…" => DocAction.Print,
        "Exportar como imagen…" => DocAction.Copy,
        "Extraer a un PDF nuevo…" => DocAction.Copy,
        _ => DocAction.Modify,
    };
}
