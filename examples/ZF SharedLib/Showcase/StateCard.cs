using ZeppelinForms.Data;
using ZeppelinForms.Input.Mouse;

namespace ZF_SharedLib.Showcase;

/// <summary>Each card owns its quantity and draft. Its parent supplies the price.</summary>
public partial class StateCard
{
    private State<int> Quantity { get; } = new(0);
    private State<decimal> Price { get; } = new(12m);
    private State<string> Note { get; } = new("");
    private Computed<bool> CanRemove { get; }
    private Computed<string> Summary { get; }

    public decimal UnitPrice
    {
        get => Price.Value;
        set => Price.Value = value;
    }

    public StateCard()
    {
        CanRemove = new(() => Quantity.Value > 0, Quantity);
        Summary = new(() => $"Quantity: {Quantity.Value}   Total: {Quantity.Value * Price.Value:0.00}", Quantity, Price);
        InitializeComponent();
    }

    private void OnAdd(object? sender, MouseClickEventArgs e) => Quantity.Value++;

    private void OnRemove(object? sender, MouseClickEventArgs e) =>
        Quantity.Update(n => Math.Max(0, n - 1));

    private void OnReset(object? sender, MouseClickEventArgs e) => State.Batch(() =>
    {
        Quantity.Value = 0;
        Note.Value = "";
    });
}
