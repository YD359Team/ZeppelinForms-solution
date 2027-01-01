using ZeppelinForms.Data;

namespace Smoke;

internal partial class StateProbe
{
    private State<string> Note { get; } = new("A");
    private Computed<string> Summary { get; }

    internal StateProbe()
    {
        Summary = new(() => Note.Value + "!", Note);
        InitializeComponent();
    }

    internal void Check()
    {
        if (Draft.Text != "A" || Preview.Text != "A!")
            throw new InvalidOperationException("The generated bindings did not read the initial state.");
        Draft.Text = "B";
        if (Note.Value != "B" || Preview.Text != "B!")
            throw new InvalidOperationException("The text field did not update local state.");
        State.Batch(() =>
        {
            Note.Value = "C";
            Note.Value = "D";
        });
        if (Draft.Text != "D" || Preview.Text != "D!")
            throw new InvalidOperationException("The batch did not update both controls.");
    }
}
