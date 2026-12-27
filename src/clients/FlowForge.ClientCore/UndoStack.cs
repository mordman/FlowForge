// Undo/redo (§6): снапшоты модели — JSON-клонирование, стек фиксированного размера.
// Try-семантика: TryUndo/TryRedo — универсально для ссылочных и значимых типов.
using System.Text.Json;

namespace FlowForge.ClientCore;

public sealed class UndoStack<T>(int limit = 100)
{
    private readonly List<T> _past = [];
    private readonly List<T> _future = [];
    private T? _current;
    private bool _hasCurrent;   // признак «первый push ещё не был» — работает для значимых и ссылочных типов

    /// <summary>Зафиксировать состояние ПОСЛЕ операции: предыдущее уходит в undo-стек.
    /// Первый push — базлайн (undo до него невозможен).</summary>
    public void Push(T state)
    {
        if (_hasCurrent)
        {
            _past.Add(Clone(_current!));
            if (_past.Count > limit) _past.RemoveAt(0);
        }
        _current = Clone(state);
        _hasCurrent = true;
        _future.Clear();
    }

    public bool TryUndo(out T state)
    {
        state = default!;
        if (_past.Count == 0) return false;
        var prev = _past[^1];
        _past.RemoveAt(_past.Count - 1);
        if (_hasCurrent) _future.Insert(0, Clone(_current!));
        _current = Clone(prev);
        _hasCurrent = true;
        state = prev;
        return true;
    }

    public bool TryRedo(out T state)
    {
        state = default!;
        if (_future.Count == 0) return false;
        var next = _future[0];
        _future.RemoveAt(0);
        if (_hasCurrent) _past.Add(Clone(_current!));
        _current = Clone(next);
        _hasCurrent = true;
        state = next;
        return true;
    }

    public bool CanUndo => _past.Count > 0;
    public bool CanRedo => _future.Count > 0;
    public int Depth => _past.Count;

    private static T Clone(T state)
        => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(state))!;
}
