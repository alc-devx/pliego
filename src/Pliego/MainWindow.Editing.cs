using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Pliego.Pdf;
using Pliego.Pdf.Low;

namespace Pliego;

/// <summary>Edición de contenido y firmas: todo lo que necesita un clic sobre la página.</summary>
public partial class MainWindow
{
    private enum ClickMode
    {
        None, Select, EditText, AddText, PlaceImage, PlaceHandwriting, PlaceDigitalSignature,
        PlaceTable, Highlight, Underline, StrikeOut, Note, Rectangle, Ellipse, Ink,
        MarkCheck, MarkCross, MarkDot, MarkDate, Redact
    }

    private ClickMode _clickMode = ClickMode.None;
    private PreparedImage? _pendingImage;
    private SignOptions? _pendingSignature;

    // ------------------------------------------------------------------ modos

    private void SetClickMode(ClickMode mode, string message)
    {
        if (mode != ClickMode.Select) ClearSelection();
        if (mode != ClickMode.EditText) ShowHover(null, null);
        _clickMode = mode;
        bool special = mode is not (ClickMode.None or ClickMode.Select);
        Viewer.Cursor = special ? (mode is ClickMode.EditText or ClickMode.Highlight or ClickMode.Underline or ClickMode.StrikeOut ? Cursors.IBeam : Cursors.Cross) : null;
        ModeText.Text = message;
        ModeBanner.Visibility = special ? Visibility.Visible : Visibility.Collapsed;
        if (special) SetStatus(message);
    }

    /// <summary>Modo normal: Seleccionar si hay documento.</summary>
    private ClickMode DefaultMode => _doc is null ? ClickMode.None : ClickMode.Select;

    private void CancelClickMode()
    {
        ShowHover(null, null);
        if (_clickMode == DefaultMode) return;
        _pendingImage = null;
        _pendingSignature = null;
        _pendingTable = null;
        if (_ink is not null) FinishInk();
        SetClickMode(DefaultMode, string.Empty);
        SetStatus("Listo");
    }

    private void CancelMode_Click(object sender, RoutedEventArgs e) => CancelClickMode();

    // Arrastre para colocar imagen / firma
    private sealed record DragState(PageItem Page, FrameworkElement Element, ClickMode Mode, Point Start);
    private DragState? _drag;
    private HighlightRect? _dragFrame;

    private static (double Fx, double Fy) Normalized(FrameworkElement element, MouseEventArgs e)
    {
        var position = e.GetPosition(element);
        return (Math.Clamp(position.X / Math.Max(1, element.ActualWidth), 0, 1),
                Math.Clamp(position.Y / Math.Max(1, element.ActualHeight), 0, 1));
    }

    private void Page_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_doc is null) return;
        if (sender is not FrameworkElement { DataContext: PageItem page } element) return;
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return;
        _lastPageElement = element;
        var (fx, fy) = Normalized(element, e);

        // Clic fuera del campo de formulario abierto: se guarda lo escrito
        if (_formEditor is not null)
        {
            CommitFormEditor();
            e.Handled = true;
            if (FieldAt(page, fx, fy) is null) return;
        }

        // Clic fuera del editor abierto: se aplica lo escrito
        if (_editor is not null)
        {
            CommitEditor();
            e.Handled = true;
            if (_clickMode != ClickMode.EditText) return;
        }
        if (_clickMode == ClickMode.None) return;
        e.Handled = true;

        switch (_clickMode)
        {
            case ClickMode.Select:
                if (e.ClickCount == 1 && (Keyboard.Modifiers & ModifierKeys.Control) == 0 &&
                    (TryFormClick(page, element, fx, fy) || TryNoteClick(page, fx, fy))) break;
                SelectMouseDown(page, element, fx, fy, e);
                break;

            case ClickMode.EditText:
                var block = BlockAt(page, fx, fy);
                if (block is null)
                {
                    SetStatus("No hay texto editable en ese punto (puede ser una imagen o un documento escaneado).");
                    return;
                }
                OpenEditorForBlock(page, element, block);
                break;

            case ClickMode.AddText:
                SetClickMode(DefaultMode, string.Empty);
                OpenEditorForNewText(page, element, fx, fy);
                break;

            case ClickMode.Note:
                AddNoteAt(page, fx, fy);
                break;

            case ClickMode.Ink:
                StartInk(page, element, fx, fy);
                break;

            case ClickMode.MarkCheck or ClickMode.MarkCross or ClickMode.MarkDot or ClickMode.MarkDate:
                AddMarkAt(page, _clickMode, fx, fy);
                break;

            case var mode when IsDragMode(mode):
                _drag = new DragState(page, element, _clickMode, new Point(fx, fy));
                element.CaptureMouse();
                break;
        }
    }

    private void Page_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PageItem page } element) return;

        if (_clickMode == ClickMode.Select && _editor is null)
        {
            var (sx, sy) = Normalized(element, e);
            SelectMouseMove(page, element, sx, sy);
            return;
        }

        if (_ink is { } ink && ReferenceEquals(ink.Element, element))
        {
            var (ix, iy) = Normalized(element, e);
            AddInkPoint(ix, iy);
            return;
        }

        if (_drag is { } drag && ReferenceEquals(drag.Element, element))
        {
            var (fx, fy) = Normalized(element, e);
            var rect = new Rect(drag.Start, new Point(fx, fy));
            if (_dragFrame is not null) page.Highlights.Remove(_dragFrame);
            _dragFrame = new HighlightRect
            {
                Kind = HighlightKind.Frame,
                X = rect.X * 1000, Y = rect.Y * 1000, W = rect.Width * 1000, H = rect.Height * 1000
            };
            page.Highlights.Add(_dragFrame);
            return;
        }

        if (_clickMode == ClickMode.EditText && _editor is null && _doc is not null)
        {
            var (fx, fy) = Normalized(element, e);
            var block = BlockAt(page, fx, fy);
            if (block is null) ShowHover(null, null);
            else if (_hoverPage != page || _hover is null || Math.Abs(_hover.X - (block.Bounds.X * 1000 - 3)) > 0.01 ||
                     Math.Abs(_hover.Y - (block.Bounds.Y * 1000 - 3)) > 0.01)
            {
                ShowHover(page, block.Bounds);
                SetStatus(DescribeBlock(block) + " · Clic para editarlo");
            }
        }
    }

    private void Page_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_drag is null) ShowHover(null, null);
    }

    private void Page_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_clickMode == ClickMode.Select && sender is FrameworkElement { DataContext: PageItem selPage } selElement)
        {
            var (sx, sy) = Normalized(selElement, e);
            if (SelectMouseUp(selPage, selElement, sx, sy)) e.Handled = true;
            return;
        }
        if (_ink is not null)
        {
            FinishInk();
            e.Handled = true;
            return;
        }
        if (_drag is not { } drag || sender is not FrameworkElement element || !ReferenceEquals(drag.Element, element)) return;
        element.ReleaseMouseCapture();
        _drag = null;
        if (_dragFrame is not null) drag.Page.Highlights.Remove(_dragFrame);
        _dragFrame = null;
        e.Handled = true;

        var (fx, fy) = Normalized(element, e);
        var rect = new Rect(drag.Start, new Point(fx, fy));
        bool isClick = rect.Width < 0.012 && rect.Height < 0.012;
        if (!IsStickyMode(drag.Mode)) SetClickMode(DefaultMode, string.Empty);
        FinishPlacement(drag.Page, drag.Mode, drag.Start.X, drag.Start.Y, isClick ? null : rect);
    }

    private void FinishPlacement(PageItem page, ClickMode mode, double fx, double fy, Rect? dragged)
    {
        switch (mode)
        {
            case ClickMode.PlaceImage or ClickMode.PlaceHandwriting when _pendingImage is { } image:
                _pendingImage = null;
                if (dragged is { } r)
                {
                    // Encajar la imagen en el rectángulo manteniendo la proporción
                    double aspect = (double)image.PixelHeight / Math.Max(1, image.PixelWidth) * (page.WidthPt / page.HeightPt);
                    double w = r.Width, h = w * aspect;
                    if (h > r.Height)
                    {
                        h = r.Height;
                        w = h / aspect;
                    }
                    PlaceImageInRect(page, image, new Rect(r.X, r.Y, w, h));
                }
                else
                {
                    double widthPt = mode == ClickMode.PlaceHandwriting ? 160 : Math.Min(220, page.WidthPt * 0.35);
                    PlaceImageAt(page, image, fx, fy, widthPt);
                }
                break;

            case ClickMode.PlaceDigitalSignature when _pendingSignature is { } options:
                _pendingSignature = null;
                Rect rect;
                if (dragged is { } d)
                {
                    double minW = 90 / page.WidthPt, minH = 30 / page.HeightPt;
                    rect = new Rect(d.X, d.Y, Math.Max(d.Width, minW), Math.Max(d.Height, minH));
                }
                else
                {
                    rect = options.IncludeHandwriting
                        ? CenteredRect(page, fx, fy, Math.Min(210, page.WidthPt * 0.9), 85)
                        : CenteredRect(page, fx, fy, Math.Min(200, page.WidthPt * 0.9), 62);
                }
                CompleteSigning(options, page.Index, rect);
                break;

            default:
                FinishCommentPlacement(page, mode, fx, fy, dragged);
                break;
        }
    }

    /// <summary>Rectángulo normalizado de w×h puntos centrado en el clic y dentro de la página.</summary>
    private static Rect CenteredRect(PageItem page, double fx, double fy, double widthPt, double heightPt)
    {
        double fw = Math.Min(1, widthPt / page.WidthPt);
        double fh = Math.Min(1, heightPt / page.HeightPt);
        double x = Math.Clamp(fx - fw / 2, 0, 1 - fw);
        double y = Math.Clamp(fy - fh / 2, 0, 1 - fh);
        return new Rect(x, y, fw, fh);
    }

    /// <summary>Vuelve a dibujar una página tras editar su contenido.</summary>
    private void RefreshPage(int index)
    {
        ClearSearch();
        if (index < 0 || index >= _pages.Count) return;
        var page = _pages[index];
        page.Image = null;
        page.Thumbnail = null;
        _ = RenderThumbnailAsync(page, null);
        UpdateTitle();
        ScheduleRender();
    }

    // ------------------------------------------------------------------ texto

    private void EditText_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        ClearSearch();
        if (_clickMode == ClickMode.EditText)
        {
            CancelClickMode();
            return;
        }
        SetClickMode(ClickMode.EditText, "Editar texto: pasa el ratón por el documento y haz clic en el párrafo que quieras cambiar.");
    }

    private void AddText_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        CloseEditor(commit: true);
        SetClickMode(ClickMode.AddText, "Haz clic donde quieras empezar a escribir.");
    }

    // ------------------------------------------------------------------ imágenes y firma manuscrita

    private void PlaceImage_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        var dialog = new OpenFileDialog { Filter = ImageImport.DialogFilter, Title = "Imagen para colocar en la página" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            _pendingImage = ImageImport.LoadForPlacement(dialog.FileName);
        }
        catch (Exception ex)
        {
            ShowError("No se pudo leer la imagen.", ex);
            return;
        }
        SetClickMode(ClickMode.PlaceImage, "Haz clic donde quieras la imagen, o arrastra para dibujar su tamaño.");
    }

    private void Handwriting_Click(object sender, RoutedEventArgs e)
    {
        if (!CheckAllowed(DocAction.Modify)) return;
        var image = AskHandwriting();
        if (image is null) return;
        _pendingImage = image;
        SetClickMode(ClickMode.PlaceHandwriting, "Haz clic donde quieras tu firma, o arrastra para dibujar su tamaño.");
    }

    /// <summary>La firma manuscrita guardada (o una nueva si el usuario quiere dibujarla), lista para colocar.</summary>
    private PreparedImage? AskHandwriting()
    {
        if (_doc is null) return null;
        if (HandwritingStore.Exists)
        {
            var answer = MessageBox.Show(this, "¿Usar la firma que ya tienes guardada?\n\nSí: usarla.\nNo: crear una nueva (dibujarla, escribir tu nombre o usar una foto de tu firma).",
                "Firma manuscrita", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return null;
            if (answer == MessageBoxResult.No && !HandwritingDialog.Ask(this)) return null;
        }
        else if (!HandwritingDialog.Ask(this))
        {
            return null;
        }

        try
        {
            return ImageImport.LoadForPlacement(HandwritingStore.PathOnDisk);
        }
        catch (Exception ex)
        {
            ShowError("No se pudo cargar la firma.", ex);
            return null;
        }
    }

    private void PlaceImageAt(PageItem page, PreparedImage image, double fx, double fy, double widthPt)
    {
        double heightPt = widthPt * image.PixelHeight / Math.Max(1, image.PixelWidth);
        PlaceImageInRect(page, image, CenteredRect(page, fx, fy, widthPt, heightPt));
    }

    private void PlaceImageInRect(PageItem page, PreparedImage image, Rect rect)
    {
        if (_doc is null) return;
        PushUndo();
        Guard("No se pudo colocar la imagen.", () =>
        {
            _doc.PlaceImage(page.Index, image, rect.X, rect.Y, rect.Width, rect.Height);
            RefreshPage(page.Index);
            SetStatus("Imagen colocada. Recuerda guardar.");
        });
    }

    // ------------------------------------------------------------------ firma digital

    private void SignCertificate_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null || !CheckAllowed(DocAction.Sign) || !ConfirmSignModified()) return;
        StartSigning(null, 0, 0);
    }

    private bool ConfirmSignModified()
    {
        if (_doc is null) return false;
        return !(_doc.IsModified && _doc.SignatureCount > 0 &&
            MessageBox.Show(this,
                "El documento ya tiene firmas y has hecho cambios sin guardar. Si firmas ahora, las firmas anteriores dejarán de ser válidas.\n\n¿Continuar?",
                "Firmar", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK);
    }

    /// <summary>Pide el certificado y firma; si se indica una página (clic derecho → "Firmar aquí"), el sello va en ese punto.</summary>
    private void StartSigning(PageItem? at, double fx, double fy)
    {
        if (_doc is null) return;
        var options = SignDialog.Ask(this);
        if (options is null) return;

        if (!options.Visible)
            CompleteSigning(options, at?.Index ?? _currentPage, null);
        else if (at is not null)
        {
            _pendingSignature = options;
            FinishPlacement(at, ClickMode.PlaceDigitalSignature, fx, fy, null);
        }
        else
        {
            _pendingSignature = options;
            SetClickMode(ClickMode.PlaceDigitalSignature, "Haz clic donde quieras el sello de la firma, o arrastra para dibujar su tamaño.");
        }
    }

    private void CompleteSigning(SignOptions options, int pageIndex, Rect? normalizedRect)
    {
        if (_doc is null) return;
        string baseName = Path.GetFileNameWithoutExtension(_doc.DisplayName);
        var dialog = new SaveFileDialog
        {
            Filter = "Documento PDF (*.pdf)|*.pdf",
            FileName = baseName.EndsWith("_firmado", StringComparison.OrdinalIgnoreCase) ? baseName + ".pdf" : baseName + "_firmado.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            Title = "Guardar el PDF firmado"
        };
        if (_doc.FilePath is not null) dialog.InitialDirectory = Path.GetDirectoryName(_doc.FilePath);
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            PixelData? handwriting = null;
            if (options.IncludeHandwriting && HandwritingStore.Exists)
                handwriting = ImageImport.LoadForPlacement(HandwritingStore.PathOnDisk, 900).Pixels;

            var request = new SignatureRequest
            {
                PageIndex = pageIndex,
                Rectangle = normalizedRect is { } r ? _doc.ToPdfRect(pageIndex, r) : null,
                Reason = options.Reason,
                Location = options.Location,
                Handwriting = handwriting,
                Time = DateTimeOffset.Now,
                TimestampUrl = options.TimestampUrl,
                ShowTaxId = options.ShowTaxId,
                Style = options.Style
            };

            // Sin cambios: se firma el archivo original tal cual (conserva firmas anteriores).
            // Con cambios: se firma la versión actual generada por el motor.
            byte[] source = !_doc.IsModified && _doc.OriginalBytes is { } original ? original : _doc.SaveToBytes();
            byte[] signed;
            SetStatus(request.TimestampUrl is null ? "Firmando…" : "Firmando y pidiendo el sello de tiempo…");
            using (new WaitCursor())
            {
                try
                {
                    signed = SignWithFallback(source, options, request);
                }
                catch (TimestampException ex)
                {
                    var answer = MessageBox.Show(this,
                        ex.Message + "\n\n¿Quieres firmar sin sello de tiempo?", "Sello de tiempo",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (answer != MessageBoxResult.Yes) return;
                    request = new SignatureRequest
                    {
                        PageIndex = request.PageIndex, Rectangle = request.Rectangle, Reason = request.Reason,
                        Location = request.Location, Handwriting = request.Handwriting, Time = request.Time,
                        ShowTaxId = request.ShowTaxId
                    };
                    signed = SignWithFallback(source, options, request);
                }
            }

            string ltvNote = "";
            if (options.LongTermValidation)
            {
                SetStatus("Añadiendo la información de validación a largo plazo…");
                try
                {
                    using (new WaitCursor())
                    {
                        var (withLtv, summary) = PdfLtv.AddValidationInfo(signed);
                        signed = withLtv;
                        ltvNote = summary.Crls > 0
                            ? $" Con LTV ({summary.Crls} listas de revocación)."
                            : " LTV: no se pudieron descargar listas de revocación (sin internet o el certificado no las publica).";
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "No se pudo añadir LTV");
                    ltvNote = " No se pudo añadir la información LTV; la firma es válida igualmente.";
                }
            }

            WriteAllBytesSafely(dialog.FileName, signed);
            Logger.Info($"Documento firmado: {dialog.FileName}");

            var checks = PdfSigner.Verify(signed);
            var signedDoc = PdfDocument.Open(dialog.FileName);
            SetDocument(signedDoc);
            GoToPage(pageIndex);
            bool ok = checks.Count > 0 && checks[^1].IntegrityOk;
            SetStatus(ok
                ? $"Firmado por {PdfSigner.DisplayName(options.Certificate)} y guardado en {dialog.FileName}.{ltvNote}"
                : "Se generó el archivo, pero la comprobación de la firma ha fallado. Revisa Firmar → Ver firmas.");
        }
        catch (CryptographicException ex)
        {
            ShowError("No se pudo firmar con el certificado (¿PIN cancelado o tarjeta retirada?).", ex);
        }
        catch (Exception ex)
        {
            ShowError("No se pudo firmar el documento.", ex);
        }
    }

    private byte[] SignWithFallback(byte[] source, SignOptions options, SignatureRequest request)
    {
        try
        {
            return PdfSigner.Sign(source, options.Certificate, request);
        }
        catch (PdfFormatException) when (_doc is not null && _doc.SignatureCount == 0)
        {
            // Estructura rara o dañada: firmamos una copia normalizada por el motor
            return PdfSigner.Sign(_doc.SaveToBytes(), options.Certificate, request);
        }
    }

    private static void WriteAllBytesSafely(string path, byte[] data)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllBytes(temp, data);
        File.Move(temp, path, overwrite: true);
    }

    private void Certificates_Click(object sender, RoutedEventArgs e) => CertificatesWindow.ShowFor(this);

    private void ViewSignatures_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        byte[]? bytes = _doc.OriginalBytes;
        if (bytes is null)
        {
            SignaturesWindow.Show(this, Array.Empty<SignatureCheck>());
            return;
        }
        try
        {
            List<SignatureCheck> checks;
            using (new WaitCursor())
                checks = PdfSigner.Verify(bytes);
            SignaturesWindow.Show(this, checks, PdfLtv.Summary(bytes));
            if (_doc.IsModified && checks.Count > 0)
                SetStatus("Nota: se han comprobado las firmas del archivo guardado; tus cambios sin guardar no están firmados.");
        }
        catch (Exception ex)
        {
            ShowError("No se pudieron comprobar las firmas.", ex);
        }
    }
}
