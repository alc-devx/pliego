using System.Windows;
using Pliego.Pdf;

namespace Pliego;

/// <summary>Deshacer / rehacer mediante instantáneas del documento completo.</summary>
public partial class MainWindow
{
    private const int MaxUndoSteps = 40;
    private const long MaxUndoBytes = 400L * 1024 * 1024;

    private readonly LinkedList<byte[]> _undo = new();
    private readonly Stack<byte[]> _redo = new();

    /// <summary>Guarda el estado actual antes de un cambio. Llamar justo antes de modificar el documento.</summary>
    /// <param name="action">Qué tipo de cambio es: si el autor de un PDF protegido no lo permite, no se hace.</param>
    private void PushUndo(DocAction action = DocAction.Modify)
    {
        if (_editor is not null) CommitEditor();
        if (_doc is null) return;
        RequireAllowed(action);
        try
        {
            _undo.AddLast(_doc.SaveToBytes());
            _redo.Clear();
            long total = _undo.Sum(b => (long)b.Length);
            while (_undo.Count > MaxUndoSteps || (_undo.Count > 1 && total > MaxUndoBytes))
            {
                total -= _undo.First!.Value.Length;
                _undo.RemoveFirst();
            }
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "No se pudo guardar la instantánea para deshacer");
        }
        UpdateUndoButtons();
    }

    /// <summary>Quita la última instantánea cuando al final no se cambió nada.</summary>
    private void DropLastUndo()
    {
        if (_undo.Count > 0) _undo.RemoveLast();
        UpdateUndoButtons();
    }

    private void ClearUndo()
    {
        _undo.Clear();
        _redo.Clear();
        UpdateUndoButtons();
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => Redo();

    private void Undo()
    {
        if (_doc is null || _undo.Count == 0) return;
        CloseEditor(commit: false);
        try
        {
            byte[] current = _doc.SaveToBytes();
            byte[] previous = _undo.Last!.Value;
            _undo.RemoveLast();
            _redo.Push(current);
            RestoreSnapshot(previous);
            SetStatus("Cambio deshecho.");
        }
        catch (Exception ex)
        {
            ShowError("No se pudo deshacer.", ex);
        }
        UpdateUndoButtons();
    }

    private void Redo()
    {
        if (_doc is null || _redo.Count == 0) return;
        CloseEditor(commit: false);
        try
        {
            byte[] current = _doc.SaveToBytes();
            byte[] next = _redo.Pop();
            _undo.AddLast(current);
            RestoreSnapshot(next);
            SetStatus("Cambio rehecho.");
        }
        catch (Exception ex)
        {
            ShowError("No se pudo rehacer.", ex);
        }
        UpdateUndoButtons();
    }

    private void RestoreSnapshot(byte[] snapshot)
    {
        var restored = PdfDocument.FromSnapshot(snapshot, _doc!);
        var old = _doc;
        _doc = restored;
        old?.Dispose();
        _blockCache.Clear();
        RebuildPages(_currentPage);
        UpdateUiState();
    }

    private void UpdateUndoButtons()
    {
        bool canUndo = _doc is not null && _undo.Count > 0;
        bool canRedo = _doc is not null && _redo.Count > 0;
        BtnUndo.IsEnabled = canUndo;
        BtnRedo.IsEnabled = canRedo;
        RibbonUndo.IsEnabled = canUndo;
        RibbonRedo.IsEnabled = canRedo;
    }
}
