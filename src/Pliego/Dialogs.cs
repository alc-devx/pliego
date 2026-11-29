using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pliego;

/// <summary>Cuadro de diálogo mínimo para pedir un texto o una contraseña.</summary>
public sealed class InputDialog : Window
{
    private readonly TextBox? _textBox;
    private readonly PasswordBox? _passwordBox;

    private InputDialog(string title, string prompt, string initialValue, bool isPassword)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var panel = new StackPanel { Margin = new Thickness(16), MinWidth = 340 };
        panel.Children.Add(new TextBlock
        {
            Text = prompt,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 440,
            Margin = new Thickness(0, 0, 0, 8)
        });

        Control input;
        if (isPassword)
        {
            _passwordBox = new PasswordBox();
            input = _passwordBox;
        }
        else
        {
            _textBox = new TextBox { Text = initialValue };
            input = _textBox;
        }
        input.Padding = new Thickness(4, 3, 4, 3);
        panel.Children.Add(input);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        var ok = new Button { Content = "Aceptar", IsDefault = true, MinWidth = 84, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(8, 3, 8, 3) };
        ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = "Cancelar", IsCancel = true, MinWidth = 84, Padding = new Thickness(8, 3, 8, 3) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);

        Content = panel;
        Loaded += (_, _) =>
        {
            input.Focus();
            _textBox?.SelectAll();
        };
    }

    /// <summary>Devuelve el texto introducido o null si se cancela.</summary>
    public static string? Ask(Window owner, string title, string prompt, string initialValue = "", bool isPassword = false)
    {
        var dialog = new InputDialog(title, prompt, initialValue, isPassword) { Owner = owner };
        if (dialog.ShowDialog() != true) return null;
        return dialog._passwordBox?.Password ?? dialog._textBox?.Text ?? string.Empty;
    }
}

/// <summary>Muestra el cursor de espera mientras dura el using.</summary>
internal sealed class WaitCursor : IDisposable
{
    private readonly Cursor? _previous;

    public WaitCursor()
    {
        _previous = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Wait;
    }

    public void Dispose() => Mouse.OverrideCursor = _previous;
}
