using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pliego;

/// <summary>Cuadros de zoom en los que se puede escribir el porcentaje (además de los botones + y −).</summary>
public partial class MainWindow
{
    private const string ZoomFitWidth = "Ajustar al ancho";
    private const string ZoomFitPage = "Página entera";
    private bool _showingZoom;

    private void InitZoomBoxes()
    {
        foreach (var box in new[] { ZoomBox, ViewZoomBox })
        {
            foreach (int p in new[] { 25, 50, 75, 100, 125, 150, 200, 300, 400 }) box.Items.Add($"{p} %");
            box.Items.Add(ZoomFitWidth);
            box.Items.Add(ZoomFitPage);
            var current = box;
            box.SelectionChanged += (_, _) =>
            {
                if (_showingZoom || current.SelectedItem is not string choice) return;
                Dispatcher.BeginInvoke(() =>
                {
                    ApplyZoomText(choice, current);
                    Viewer.Focus();
                    ShowZoomValue();
                });
            };
            box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    ApplyZoomText(current.Text, current);
                    Viewer.Focus();
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape)
                {
                    ShowZoomValue();
                    Viewer.Focus();
                    e.Handled = true;
                }
            };
            box.LostKeyboardFocus += (sender, args) =>
            {
                // Si se sale del cuadro sin pulsar Intro, se aplica lo escrito (si es un número válido)
                if (current.IsKeyboardFocusWithin) return;
                if (TryParseZoom(current.Text, out _)) ApplyZoomText(current.Text, current);
                else ShowZoomValue();
            };
        }
        ShowZoomValue();
    }

    /// <summary>"135", "135 %", "135,5%", "1.35x"… → 1,35</summary>
    internal static bool TryParseZoom(string? text, out double zoom)
    {
        zoom = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string t = text.Trim().TrimEnd('%', ' ').Replace(',', '.');
        bool factor = t.EndsWith('x') || t.EndsWith('X');
        if (factor) t = t[..^1].Trim();
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || value <= 0) return false;
        zoom = factor ? value : value / 100.0;
        return true;
    }

    private void ApplyZoomText(string? text, ComboBox source)
    {
        if (_doc is null)
        {
            ShowZoomValue();
            return;
        }
        if (text == ZoomFitWidth) FitWidth();
        else if (text == ZoomFitPage) FitPage_Click(source, new RoutedEventArgs());
        else if (TryParseZoom(text, out double zoom))
        {
            if (zoom < MinZoom || zoom > MaxZoom)
                SetStatus($"El zoom va de {MinZoom * 100:0} % a {MaxZoom * 100:0} %; se ha ajustado al límite.");
            SetZoom(Math.Clamp(zoom, MinZoom, MaxZoom));
        }
        else SetStatus("Escribe el zoom como un número, por ejemplo 150.");
        ShowZoomValue();
    }

    private void ShowZoomValue()
    {
        if (ZoomBox is null || ViewZoomBox is null) return;
        _showingZoom = true;
        try
        {
            string value = $"{Math.Round(_zoom * 100)} %";
            foreach (var box in new[] { ZoomBox, ViewZoomBox })
            {
                if (box.IsKeyboardFocusWithin && !box.IsDropDownOpen) continue; // no pisar lo que se está escribiendo
                box.SelectedItem = null;
                box.Text = value;
            }
        }
        finally
        {
            _showingZoom = false;
        }
    }
}
