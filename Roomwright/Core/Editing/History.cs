using Roomwright.Core.Model;

namespace Roomwright.Core.Editing;

/// <summary>
/// Snapshot undo/redo. Each entry is a whole immutable <see cref="Project"/> plus the label of the
/// edit that produced the next state, so "Undo Move Sofa" always restores exactly what was there.
/// </summary>
public sealed class History
{
    private readonly List<(Project State, string Label)> _undo = [];
    private readonly List<(Project State, string Label)> _redo = [];
    private readonly int _capacity;

    public History(Project initial, int capacity = 200)
    {
        Current = initial;
        _capacity = capacity;
    }

    public Project Current { get; private set; }

    /// <summary>Increments on every commit, undo and redo; the save service compares it to what it last wrote.</summary>
    public long Revision { get; private set; }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoLabel => _undo.Count > 0 ? _undo[^1].Label : null;
    public string? RedoLabel => _redo.Count > 0 ? _redo[^1].Label : null;

    /// <summary>Records <paramref name="next"/> as the new state. A no-op when nothing changed.</summary>
    public bool Commit(Project next, string label)
    {
        if (ReferenceEquals(next, Current))
        {
            return false;
        }
        _undo.Add((Current, label));
        if (_undo.Count > _capacity)
        {
            _undo.RemoveAt(0);
        }
        _redo.Clear();
        Current = next;
        Revision++;
        return true;
    }

    public string? Undo()
    {
        if (_undo.Count == 0)
        {
            return null;
        }
        var (state, label) = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add((Current, label));
        Current = state;
        Revision++;
        return label;
    }

    public string? Redo()
    {
        if (_redo.Count == 0)
        {
            return null;
        }
        var (state, label) = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add((Current, label));
        Current = state;
        Revision++;
        return label;
    }

    /// <summary>Starts over from <paramref name="state"/> (new or loaded project); clears both stacks.</summary>
    public void Reset(Project state)
    {
        _undo.Clear();
        _redo.Clear();
        Current = state;
        Revision++;
    }
}
