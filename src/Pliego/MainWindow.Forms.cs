using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Pliego.Pdf;

namespace Pliego;

/// <summary>
/// Rellenar formularios: los campos se marcan en azul claro (como en Acrobat); clic en un campo de texto
/// para escribir, en una casilla para marcarla y en una lista para elegir. Tab pasa al campo siguiente.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<int, List<FormFieldInfo>> _formFields = new();
    private bool _documentHasForm;

    private sealed record FormEditor(TextBox Box, PageItem Page, FrameworkElement Element, FormFieldInfo Field);
    private FormEditor? _formEditor;

    /// <summary>Tras abrir o reconstruir el documento: localizar los campos y marcarlos.</summary>
    private void LoadFormFields()
    {
        _formFields.Clear();
        _documentHasForm = false;
        if (_doc is null) return;
        try
        {
            if (_doc.IsXfaForm)
            {
                SetStatus("Este PDF es un formulario XFA (Adobe LiveCycle): se puede ver, pero sus campos no se pueden rellenar aquí.");
                return;
            }
            if (!_doc.HasForm) return;
            int limit = Math.Min(_pages.Count, 500);
            for (int i = 0; i < limit; i++)
            {
                var fields = _doc.GetFormFields(i).Where(IsFillable).ToList();
                if (fields.Count == 0) continue;
                _formFields[i] = fields;
                MarkFields(_pages[i], fields);
            }
            _documentHasForm = _formFields.Count > 0;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "No se pudieron leer los campos del formulario");
        }
    }

    private static bool IsFillable(FormFieldInfo f) =>
        !f.ReadOnly && f.Kind is FormFieldKind.Text or FormFieldKind.CheckBox or FormFieldKind.RadioButton
            or FormFieldKind.ComboBox or FormFieldKind.ListBox;

    private static void MarkFields(PageItem page, IEnumerable<FormFieldInfo> fields)
    {
        for (int i = page.Highlights.Count - 1; i >= 0; i--)
            if (page.Highlights[i].Kind == HighlightKind.Form) page.Highlights.RemoveAt(i);
        foreach (var f in fields)
            page.Highlights.Insert(0, new HighlightRect
            {
                Kind = HighlightKind.Form,
                X = f.Bounds.X * 1000, Y = f.Bounds.Y * 1000, W = f.Bounds.Width * 1000, H = f.Bounds.Height * 1000
            });
    }

    private void RefreshFormPage(PageItem page)
    {
        if (_doc is null) return;
        var fields = _doc.GetFormFields(page.Index).Where(IsFillable).ToList();
        _formFields[page.Index] = fields;
        MarkFields(page, fields);
        RefreshPage(page.Index);
    }

    private FormFieldInfo? FieldAt(PageItem page, double fx, double fy) =>
        _formFields.TryGetValue(page.Index, out var fields)
            ? fields.Where(f => f.Bounds.Contains(fx, fy)).OrderBy(f => f.Bounds.Width * f.Bounds.Height).FirstOrDefault()
            : null;

    /// <summary>Clic en modo Seleccionar: si cae en un campo del formulario, se rellena. Devuelve true si lo ha tratado.</summary>
    private bool TryFormClick(PageItem page, FrameworkElement element, double fx, double fy)
    {
        if (!_documentHasForm || _doc is null) return false;
        var field = FieldAt(page, fx, fy);
        if (field is null) return false;
        CommitFormEditor();
        ClearSelection();

        switch (field.Kind)
        {
            case FormFieldKind.Text:
                OpenFormEditor(page, element, field);
                return true;

            case FormFieldKind.CheckBox:
            case FormFieldKind.RadioButton:
                PushUndo(DocAction.FillForms);
                Guard("No se pudo marcar la casilla.", () =>
                {
                    _doc.ClickField(page.Index, field.AnnotIndex);
                    RefreshFormPage(page);
                    SetStatus($"«{FieldLabel(field)}» {(field.Checked && field.Kind == FormFieldKind.CheckBox ? "desmarcada" : "marcada")}. Ctrl+Z para deshacer.");
                });
                return true;

            case FormFieldKind.ComboBox:
            case FormFieldKind.ListBox:
                ShowOptions(page, element, field);
                return true;
        }
        return false;
    }

    private static string FieldLabel(FormFieldInfo f)
    {
        string name = f.Name;
        int dot = name.LastIndexOf('.');
        if (dot >= 0 && dot < name.Length - 1) name = name[(dot + 1)..];
        return string.IsNullOrWhiteSpace(name) ? "campo" : name;
    }

    private void ShowOptions(PageItem page, FrameworkElement element, FormFieldInfo field)
    {
        if (field.Options.Count == 0)
        {
            SetStatus("Esta lista no tiene opciones.");
            return;
        }
        var menu = new ContextMenu { PlacementTarget = element, Placement = System.Windows.Controls.Primitives.PlacementMode.Relative };
        menu.HorizontalOffset = field.Bounds.X * element.ActualWidth;
        menu.VerticalOffset = field.Bounds.Bottom * element.ActualHeight;
        for (int i = 0; i < field.Options.Count; i++)
        {
            int index = i;
            var item = new MenuItem { Header = field.Options[i], IsCheckable = true, IsChecked = i == field.SelectedOption };
            item.Click += (_, _) =>
            {
                PushUndo(DocAction.FillForms);
                Guard("No se pudo elegir la opción.", () =>
                {
                    _doc!.SelectFieldOption(page.Index, field.AnnotIndex, index);
                    RefreshFormPage(page);
                    SetStatus($"«{FieldLabel(field)}»: {field.Options[index]}. Ctrl+Z para deshacer.");
                });
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OpenFormEditor(PageItem page, FrameworkElement element, FormFieldInfo field)
    {
        CommitFormEditor();
        double heightPx = field.Bounds.Height * element.ActualHeight;
        var box = new TextBox
        {
            Text = field.Value,
            AcceptsReturn = field.Multiline,
            TextWrapping = field.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = field.Multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            FontSize = Math.Clamp(field.Multiline ? 13 * _zoom : heightPx * 0.62, 9, 28),
            Padding = new Thickness(1, 0, 1, 0),
            VerticalContentAlignment = field.Multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x1F, 0x6F, 0xC5)),
            BorderThickness = new Thickness(1.5),
            Background = Brushes.White,
            ToolTip = $"{FieldLabel(field)} — Intro para guardar, Tab para el siguiente campo, Esc para cancelar"
        };
        _formEditor = new FormEditor(box, page, element, field);
        EditorLayer.Children.Add(box);
        PositionFormEditor();
        box.PreviewKeyDown += FormEditor_PreviewKeyDown;
        box.LostKeyboardFocus += (_, args) =>
        {
            if (_formEditor?.Box == box && args.NewFocus is not System.Windows.Controls.ContextMenu) CommitFormEditor();
        };
        Dispatcher.BeginInvoke(() =>
        {
            box.Focus();
            box.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
        SetStatus(field.Multiline
            ? $"Escribe en «{FieldLabel(field)}». Intro: nueva línea · Tab: guardar y pasar al siguiente campo · Esc: cancelar."
            : $"Escribe en «{FieldLabel(field)}». Intro: guardar · Tab: siguiente campo · Esc: cancelar.");
    }

    private void PositionFormEditor()
    {
        if (_formEditor is not { } e || !e.Element.IsLoaded) return;
        Point origin;
        try
        {
            origin = e.Element.TranslatePoint(new Point(0, 0), EditorLayer);
        }
        catch (InvalidOperationException)
        {
            return;
        }
        double w = e.Element.ActualWidth, h = e.Element.ActualHeight;
        var b = e.Field.Bounds;
        Canvas.SetLeft(e.Box, origin.X + b.X * w - 1);
        Canvas.SetTop(e.Box, origin.Y + b.Y * h - 1);
        e.Box.Width = Math.Max(30, b.Width * w + 2);
        e.Box.Height = Math.Max(18, b.Height * h + 2);
    }

    private void FormEditor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_formEditor is not { } editor) return;
        if (e.Key == Key.Escape)
        {
            CloseFormEditor();
            SetStatus("Sin cambios.");
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && (!editor.Field.Multiline || Keyboard.Modifiers == ModifierKeys.Control))
        {
            CommitFormEditor();
            e.Handled = true;
        }
        else if (e.Key == Key.Tab)
        {
            bool back = Keyboard.Modifiers == ModifierKeys.Shift;
            var (page, element, field) = (editor.Page, editor.Element, editor.Field);
            CommitFormEditor();
            MoveToNextField(page, element, field, back);
            e.Handled = true;
        }
    }

    /// <summary>Tab: el siguiente campo de texto en orden de lectura (arriba-abajo, izquierda-derecha).</summary>
    private void MoveToNextField(PageItem page, FrameworkElement element, FormFieldInfo current, bool back)
    {
        if (!_formFields.TryGetValue(page.Index, out var fields)) return;
        var ordered = fields.Where(f => f.Kind == FormFieldKind.Text)
            .OrderBy(f => Math.Round(f.Bounds.Y * 200)).ThenBy(f => f.Bounds.X).ToList();
        int index = ordered.FindIndex(f => f.AnnotIndex == current.AnnotIndex);
        int next = index + (back ? -1 : 1);
        if (index < 0 || next < 0 || next >= ordered.Count) return;
        OpenFormEditor(page, element, ordered[next]);
    }

    private void CommitFormEditor()
    {
        if (_formEditor is not { } editor || _doc is null) return;
        string text = editor.Box.Text;
        CloseFormEditor();
        if (text == editor.Field.Value) return;
        PushUndo(DocAction.FillForms);
        Guard("No se pudo escribir en el campo.", () =>
        {
            _doc.SetFieldText(editor.Page.Index, editor.Field.AnnotIndex, text);
            RefreshFormPage(editor.Page);
            SetStatus($"«{FieldLabel(editor.Field)}» rellenado. Ctrl+Z para deshacer, Ctrl+S para guardar.");
        });
    }

    private void CloseFormEditor()
    {
        if (_formEditor is not { } editor) return;
        _formEditor = null;
        EditorLayer.Children.Remove(editor.Box);
    }
}
