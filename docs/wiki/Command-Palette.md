# Command palette

Open a searchable list of the commands in a menu bar. A toolbar button and
a keyboard shortcut can share the same command.

```csharp
using ZeppelinForms.Input.Commands;
using ZeppelinForms.Input.Keyboard;

var search = new Command(() => form.ShowCommandPalette(menuBar.Items))
{
    Gesture = new KeyGesture(Key.P, KeyModifiers.Control | KeyModifiers.Shift),
};
form.KeyBindings.Add(new KeyBinding(search));
searchButton.Command = search;
```

The application chooses the shortcut. Pass a set of `MenuItem` objects
directly for a palette without a menu bar. Keep command parameters on the
items. An item can also use its Click handler or a toggle command.

Opening the palette raises each group's Opening event and lists its leaves
in menu order. Separators are omitted. Type words in any order to search
the path and shortcut. The arrows skip disabled commands and wrap around.
Enter runs the highlighted command. Escape or a click outside dismisses
the palette. Focus returns to the previous control before the action runs.

The Dialogs and overlays showcase combines text actions and a shared
[undo history](Undo-and-Redo).
