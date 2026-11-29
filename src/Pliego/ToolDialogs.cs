using System.Data;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pliego.Pdf;

namespace Pliego;

/// <summary>Colores con nombre para los desplegables.</summary>
internal static class NamedColors
{
    public static readonly (string Name, Color Color)[] Header =
    {
        ("Azul", Color.FromRgb(0x1F, 0x4E, 0x79)), ("Gris", Color.FromRgb(0xD9, 0xDE, 0xE5)),
        ("Verde", Color.FromRgb(0x1E, 0x8A, 0x5A)), ("Rojo", Color.FromRgb(0xC2, 0x39, 0x2B)),
        ("Morado", Color.FromRgb(0x7A, 0x3F, 0xB8))
    };

    public static readonly (string Name, Color Color)[] Watermark =
    {
        ("Gris", Color.FromRgb(0x80, 0x80, 0x80)), ("Rojo", Color.FromRgb(0xC0, 0x30, 0x30)),
        ("Azul", Color.FromRgb(0x2A, 0x5C, 0xAA))
    };

    public static ComboBox Combo(IEnumerable<(string Name, Color Color)> colors, int selected = 0)
    {
        var box = new ComboBox { Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (name, color) in colors)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Border { Width = 14, Height = 14, Background = new SolidColorBrush(color), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 6, 0) });
            row.Children.Add(new TextBlock { Text = name });
            box.Items.Add(new ComboBoxItem { Content = row, Tag = color });
        }
        box.SelectedIndex = selected;
        return box;
    }
}

/// <summary>Insertar tabla: filas, columnas, estilo y el contenido de las celdas (como una hoja de cálculo).</summary>
public sealed class TableDialog : SmallDialog
{
    private readonly TextBox _rows = new() { Width = 50, Text = "4" }, _cols = new() { Width = 50, Text = "3" }, _size = new() { Width = 50, Text = "10" };
    private readonly CheckBox _header = new() { Content = "La primera fila es la cabecera", IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };
    private readonly CheckBox _striped = new() { Content = "Filas alternas sombreadas", IsChecked = true, Margin = new Thickness(0, 4, 0, 0) };
    private readonly ComboBox _color = NamedColors.Combo(NamedColors.Header.Prepend(("Sin color", Colors.White)), 1);
    private readonly DataGrid _grid = new()
    {
        Height = 220, Width = 560, AutoGenerateColumns = true, CanUserAddRows = false, CanUserDeleteRows = false,
        CanUserSortColumns = false, HeadersVisibility = DataGridHeadersVisibility.Column, Margin = new Thickness(0, 10, 0, 0),
        SelectionUnit = DataGridSelectionUnit.Cell
    };
    private DataTable _table = new();

    private TableDialog() : base("Insertar tabla")
    {
        var sizes = new StackPanel { Orientation = Orientation.Horizontal };
        void Field(string label, UIElement box)
        {
            sizes.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            sizes.Children.Add(box);
            if (box is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 16, 0);
        }
        Field("Filas:", _rows);
        Field("Columnas:", _cols);
        Field("Tamaño de letra:", _size);
        Field("Cabecera:", _color);
        Body.Children.Add(sizes);
        Body.Children.Add(_header);
        Body.Children.Add(_striped);
        Body.Children.Add(Label("Escribe el contenido de las celdas (también podrás editarlo después en la página):", 10));
        Body.Children.Add(_grid);
        _grid.AutoGeneratingColumn += (_, e) => e.Column.Header = "Columna " + e.PropertyName.Substring(1);
        _rows.TextChanged += (_, _) => Rebuild();
        _cols.TextChanged += (_, _) => Rebuild();
        Rebuild();
        var ok = AddButton("Colocar en la página", isDefault: true);
        ok.Click += (_, _) => DialogResult = true;
        AddButton("Cancelar", isCancel: true);
    }

    private static int ParseCount(string text, int max) => int.TryParse(text, out int n) ? Math.Clamp(n, 1, max) : 1;

    private void Rebuild()
    {
        int rows = ParseCount(_rows.Text, 60), cols = ParseCount(_cols.Text, 12);
        var old = _table;
        var table = new DataTable();
        for (int c = 0; c < cols; c++) table.Columns.Add($"C{c + 1}", typeof(string));
        for (int r = 0; r < rows; r++)
        {
            var row = table.NewRow();
            for (int c = 0; c < cols; c++)
                row[c] = r < old.Rows.Count && c < old.Columns.Count ? old.Rows[r][c] : (r == 0 && old.Rows.Count == 0 ? $"Título {c + 1}" : "");
            table.Rows.Add(row);
        }
        _table = table;
        _grid.ItemsSource = table.DefaultView;
    }

    private TableSpec Result()
    {
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        var cells = new string[_table.Rows.Count, _table.Columns.Count];
        for (int r = 0; r < _table.Rows.Count; r++)
            for (int c = 0; c < _table.Columns.Count; c++)
                cells[r, c] = _table.Rows[r][c] as string ?? "";
        var color = (_color.SelectedItem as ComboBoxItem)?.Tag is Color picked && _color.SelectedIndex > 0 ? picked : (Color?)null;
        return new TableSpec(cells)
        {
            HeaderRow = _header.IsChecked == true,
            HeaderColor = color,
            Striped = _striped.IsChecked == true,
            FontSize = float.TryParse(_size.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float s) ? Math.Clamp(s, 5, 30) : 10
        };
    }

    public static TableSpec? Ask(Window owner)
    {
        var dialog = new TableDialog { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.Result() : null;
    }
}

public sealed record PageNumberOptions(string Format, PageNumberPosition Position, float Size, int First, bool SkipFirstPage);

/// <summary>Números de página: formato, posición y desde qué número.</summary>
public sealed class PageNumbersDialog : SmallDialog
{
    private readonly ComboBox _format = new() { Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ComboBox _position = new() { Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _first = new() { Width = 60, Text = "1", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _size = new() { Width = 60, Text = "10", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CheckBox _skipFirst = new() { Content = "No numerar la primera página (portada)", Margin = new Thickness(0, 10, 0, 0) };

    private static readonly (string Label, string Format)[] Formats =
    {
        ("1", "{n}"), ("Página 1", "Página {n}"), ("Página 1 de 10", "Página {n} de {total}"), ("1 / 10", "{n} / {total}"), ("- 1 -", "- {n} -")
    };

    private static readonly (string Label, PageNumberPosition Position)[] Positions =
    {
        ("Abajo, en el centro", PageNumberPosition.BottomCenter), ("Abajo a la derecha", PageNumberPosition.BottomRight),
        ("Abajo a la izquierda", PageNumberPosition.BottomLeft), ("Arriba a la derecha", PageNumberPosition.TopRight),
        ("Arriba, en el centro", PageNumberPosition.TopCenter)
    };

    private PageNumbersDialog() : base("Números de página")
    {
        foreach (var f in Formats) _format.Items.Add(f.Label);
        foreach (var p in Positions) _position.Items.Add(p.Label);
        _format.SelectedIndex = 2;
        _position.SelectedIndex = 0;
        Body.Children.Add(Label("Formato:", 0));
        Body.Children.Add(_format);
        Body.Children.Add(Label("Posición:"));
        Body.Children.Add(_position);
        Body.Children.Add(Label("Empezar en el número:"));
        Body.Children.Add(_first);
        Body.Children.Add(Label("Tamaño de letra:"));
        Body.Children.Add(_size);
        Body.Children.Add(_skipFirst);
        var ok = AddButton("Numerar", isDefault: true);
        ok.Click += (_, _) => DialogResult = true;
        AddButton("Cancelar", isCancel: true);
    }

    public static PageNumberOptions? Ask(Window owner)
    {
        var d = new PageNumbersDialog { Owner = owner };
        if (d.ShowDialog() != true) return null;
        return new PageNumberOptions(
            Formats[Math.Max(0, d._format.SelectedIndex)].Format,
            Positions[Math.Max(0, d._position.SelectedIndex)].Position,
            float.TryParse(d._size.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float s) ? Math.Clamp(s, 6, 24) : 10,
            int.TryParse(d._first.Text, out int first) ? first : 1,
            d._skipFirst.IsChecked == true);
    }
}

public sealed record WatermarkOptions(string Text, Color Color, double Opacity);

/// <summary>Marca de agua: texto, color y transparencia.</summary>
public sealed class WatermarkDialog : SmallDialog
{
    private readonly ComboBox _text = new() { Width = 260, IsEditable = true, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ComboBox _color = NamedColors.Combo(NamedColors.Watermark);
    private readonly Slider _opacity = new() { Minimum = 5, Maximum = 60, Value = 18, Width = 260, HorizontalAlignment = HorizontalAlignment.Left, TickFrequency = 5, IsSnapToTickEnabled = true };
    private readonly TextBlock _opacityText = new() { Foreground = Brushes.DimGray };

    private WatermarkDialog() : base("Marca de agua")
    {
        foreach (string t in new[] { "BORRADOR", "COPIA", "CONFIDENCIAL", "NO VÁLIDO", "MUESTRA", "PAGADO" }) _text.Items.Add(t);
        _text.Text = "BORRADOR";
        Body.Children.Add(Label("Texto (elige uno o escribe el tuyo):", 0));
        Body.Children.Add(_text);
        Body.Children.Add(Label("Color:"));
        Body.Children.Add(_color);
        Body.Children.Add(Label("Opacidad:"));
        Body.Children.Add(_opacity);
        Body.Children.Add(_opacityText);
        _opacity.ValueChanged += (_, _) => _opacityText.Text = $"{_opacity.Value:0} % (más bajo = más suave, deja leer el texto)";
        _opacityText.Text = $"{_opacity.Value:0} % (más bajo = más suave, deja leer el texto)";
        Body.Children.Add(Label("Se pone en diagonal en todas las páginas. Se puede deshacer con Ctrl+Z.", 10));
        var ok = AddButton("Poner marca de agua", isDefault: true);
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_text.Text)) return;
            DialogResult = true;
        };
        AddButton("Cancelar", isCancel: true);
    }

    public static WatermarkOptions? Ask(Window owner)
    {
        var d = new WatermarkDialog { Owner = owner };
        if (d.ShowDialog() != true) return null;
        var color = (d._color.SelectedItem as ComboBoxItem)?.Tag is Color c ? c : Colors.Gray;
        return new WatermarkOptions(d._text.Text.Trim(), color, d._opacity.Value / 100);
    }
}

/// <summary>Escribir o cambiar el texto de una nota adhesiva.</summary>
public sealed class NoteDialog : SmallDialog
{
    private readonly TextBox _text = new()
    {
        Width = 360, Height = 120, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private bool _delete;

    private NoteDialog(string text, bool existing) : base(existing ? "Nota" : "Nueva nota")
    {
        _text.Text = text;
        Body.Children.Add(Label("Texto de la nota:", 0));
        Body.Children.Add(_text);
        var ok = AddButton("Guardar", isDefault: false);
        ok.Click += (_, _) => DialogResult = true;
        if (existing)
        {
            var delete = AddButton("Borrar nota");
            delete.Click += (_, _) =>
            {
                _delete = true;
                DialogResult = true;
            };
        }
        AddButton("Cancelar", isCancel: true);
        Loaded += (_, _) => _text.Focus();
    }

    /// <summary>Devuelve el texto, "" si se pide borrar la nota, o null si se cancela.</summary>
    public static string? Ask(Window owner, string text = "", bool existing = false)
    {
        var d = new NoteDialog(text, existing) { Owner = owner };
        if (d.ShowDialog() != true) return null;
        return d._delete ? "" : d._text.Text;
    }
}
