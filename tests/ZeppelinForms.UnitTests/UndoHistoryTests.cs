using Xunit;
using ZeppelinForms.Forms;
using ZeppelinForms.Headless;
using ZeppelinForms.Input.Commands;
using ZeppelinForms.Input.Keyboard;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class UndoHistoryTests
{
    [Fact]
    public void CapacityDropsOldestAndANewEditDiscardsOnlyTheRedoBranch()
    {
        int value = 0;
        var history = new UndoHistory(2);
        history.Execute("One", () => value--, () => value++);
        history.Execute("Two", () => value--, () => value++);
        history.Execute("Three", () => value--, () => value++);
        Assert.True(history.Undo());
        Assert.True(history.Undo());
        Assert.False(history.Undo());
        Assert.Equal(1, value);
        Assert.True(history.Redo());
        value = 7;
        history.Record("Seven", () => value = 2, () => value = 7);
        Assert.False(history.Redo());
        Assert.Equal("Seven", history.UndoName);
        history.Undo();
        Assert.Equal(2, value);
        Assert.Equal("Two", history.UndoName);
        history.Clear();
        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
        Assert.Equal(2, value);
    }

    [Fact]
    public void FailingOrRecursiveCallbacksLeaveTheCursorAndRedoBranchIntact()
    {
        var history = new UndoHistory();
        history.Record("Recursive", history.Clear, () => { });
        Assert.Throws<InvalidOperationException>(() => history.Undo());
        Assert.Equal("Recursive", history.UndoName);
        history.Record("Broken redo", () => { }, () => throw new FormatException());
        history.Undo();
        Assert.Throws<FormatException>(() => history.Redo());
        Assert.Throws<FormatException>(() => history.Execute("Failure", () => { }, () => throw new FormatException()));
        Assert.Equal("Broken redo", history.RedoName);
        Assert.True(history.UndoCommand.CanExecute(null));
    }

    [Fact]
    public void TheFormRunsHistoryCommandsThroughItsKeyBindings()
    {
        var history = new UndoHistory();
        var form = new Form();
        new HeadlessPlatform().CreateWindow(form);
        try
        {
            form.KeyBindings.Add(new KeyBinding(history.UndoCommand));
            form.KeyBindings.Add(new KeyBinding(history.RedoCommand));
            int value = 0;
            history.Execute("Move", () => value--, () => value++);
            HeadlessInput.PressKey(form, Key.Z, KeyModifiers.Control);
            Assert.Equal(0, value);
            HeadlessInput.PressKey(form, Key.Y, KeyModifiers.Control);
            Assert.Equal(1, value);
        }
        finally { form.PlatformWindow!.Close(); }
    }
}
