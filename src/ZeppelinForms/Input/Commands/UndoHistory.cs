using ZeppelinForms.Input.Keyboard;

namespace ZeppelinForms.Input.Commands;

/// <summary>A bounded undo and redo history shared by the tools editing one document.</summary>
/// <remarks>Use on the UI thread. Callbacks must restore their own state if they fail.
/// A failed callback leaves the history cursor in place. Clear on document close to
/// release references to the edited objects.</remarks>
public sealed class UndoHistory
{
    private sealed record Step(string Name, Action Undo, Action Redo);

    private readonly List<Step> _steps = [];
    private readonly int _capacity;
    private int _position;
    private bool _busy;
    private Action? _commit;

    /// <summary>Keep at most capacity steps across both directions.</summary>
    public UndoHistory(int capacity = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        UndoCommand = new Command(() => Undo(), () => CanUndo) { Gesture = new KeyGesture(Key.Z, KeyModifiers.Control) };
        RedoCommand = new Command(() => Redo(), () => CanRedo) { Gesture = new KeyGesture(Key.Y, KeyModifiers.Control) };
    }

    /// <summary>The command for Ctrl+Z. Add it to the form's key bindings to enable the shortcut.</summary>
    public Command UndoCommand { get; }

    /// <summary>The command for Ctrl+Y.</summary>
    public Command RedoCommand { get; }

    /// <summary>Whether a step or an open property edit can be undone.</summary>
    public bool CanUndo => !_busy && (_position > 0 || _commit is not null);

    /// <summary>Whether a step can be replayed.</summary>
    public bool CanRedo => !_busy && _commit is null && _position < _steps.Count;

    /// <summary>The next committed step to undo.</summary>
    public string? UndoName => _position > 0 ? _steps[_position - 1].Name : null;

    /// <summary>The next available step to redo.</summary>
    public string? RedoName => CanRedo ? _steps[_position].Name : null;

    /// <summary>Raised after a change to the history or command availability.</summary>
    public event EventHandler? Changed;

    /// <summary>Apply a new edit and remember it only if it succeeds.</summary>
    public void Execute(string name, Action undo, Action redo) => Add(name, undo, redo, apply: true);

    /// <summary>Remember an edit the caller has already applied.</summary>
    public void Record(string name, Action undo, Action redo) => Add(name, undo, redo, apply: false);

    private void Add(string name, Action undo, Action redo, bool apply)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(undo);
        ArgumentNullException.ThrowIfNull(redo);
        CommitPending();
        if (apply) Run(redo);

        _steps.RemoveRange(_position, _steps.Count - _position);
        if (_steps.Count == _capacity) _steps.RemoveAt(0);
        _steps.Add(new Step(name, undo, redo));
        _position = _steps.Count;
        Notify();
    }

    /// <summary>Commit a pending edit and undo the latest step. False if empty.</summary>
    public bool Undo()
    {
        CommitPending();
        if (_position == 0) return false;
        Run(_steps[_position - 1].Undo);
        _position--;
        Notify();
        return true;
    }

    /// <summary>Replay the next step. False if no redo remains.</summary>
    public bool Redo()
    {
        CommitPending();
        if (_position == _steps.Count) return false;
        Run(_steps[_position].Redo);
        _position++;
        Notify();
        return true;
    }

    /// <summary>Forget both directions without rolling back the document.</summary>
    public void Clear()
    {
        CommitPending();
        _steps.Clear();
        _position = 0;
        Notify();
    }

    private void Run(Action action)
    {
        _busy = true;
        try { action(); }
        finally { _busy = false; }
    }

    // A second grid or another tool must commit the earlier edit first.
    internal void CommitPending()
    {
        if (_busy) throw new InvalidOperationException("Cannot change history inside a history callback.");
        _commit?.Invoke();
    }

    internal void BeginEdit(Action commit)
    {
        _commit = commit;
        Notify();
    }

    internal void EndEdit(bool changed)
    {
        _commit = null;
        if (!changed) Notify();
    }

    private void Notify()
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
