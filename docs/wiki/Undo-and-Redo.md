# Undo and redo

Create one `UndoHistory` per document on the UI thread. The default capacity
is 100 committed edits across both directions. Each entry holds references
to its callbacks and their targets. Call `Clear()` when closing a document.

```csharp
using ZeppelinForms.Input.Commands;

var history = new UndoHistory(capacity: 200);
grid.History = history;
undoButton.Command = history.UndoCommand;
redoButton.Command = history.RedoCommand;
form.KeyBindings.Add(new KeyBinding(history.UndoCommand));
form.KeyBindings.Add(new KeyBinding(history.RedoCommand));
```

The shortcuts are Ctrl+Z and Ctrl+Y. A focused text editor gets the first
chance to handle them. Bind a different gesture with the two-argument
`KeyBinding` constructor. Use `Changed`, `UndoName` and `RedoName` for captions.
The Styles showcase includes a working inspector.

## Application edits

Capture the edited object and both values. Looking up the current selection
inside the callback could change a different object after selection moves.

```csharp
var target = selected;
var before = target.Position;
var after = pointerPosition;
history.Execute("Move", undo: () => target.Position = before,
                        redo: () => target.Position = after);
```

`Execute` calls redo immediately. For an edit already applied, such as a
completed drag, use `Record` with the same arguments. A successful edit
discards the redo branch. The history rejects recursive mutation in callbacks.
If a callback throws, the cursor stays put. Callbacks are responsible for
rolling back any partial writes. Store copies when editing mutable values.

## PropertyGrid

Assign the same history to multiple grids. One field edit is one step, even
across many changes or multiple selected objects. The step stores each
target's old value and the value actually accepted by its setter. A cancelled
or unchanged edit creates no entry. The history commits an open field before
undo or another tool's edit. Switching histories commits to the old history.
The grid refreshes after replay even for objects without change notifications.
Use `PropertyValueChanged` for observers. Recording the event again would
duplicate the built-in step.
