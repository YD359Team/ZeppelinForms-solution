using ZeppelinForms.Input.Mouse;

namespace ZF_SharedLib.Showcase;

public sealed record QuantityState(int Quantity)
{
    public bool CanRemove => Quantity > 0;
    public string Summary => $"Quantity: {Quantity}   Total: {Quantity * 12m:0.00}";
}

/// <summary>One immutable data context for the card. Only the bindings change.</summary>
public partial class StateCard
{
    private QuantityState _state = new(0);

    public StateCard()
    {
        InitializeComponent();
        DataContext = _state;
    }

    private void SetState(Func<QuantityState, QuantityState> update)
    {
        QuantityState next = update(_state);
        if (next == _state) return;
        _state = next;
        DataContext = next;
    }

    private void OnAdd(object? sender, MouseClickEventArgs e) =>
        SetState(state => state with { Quantity = state.Quantity + 1 });

    private void OnRemove(object? sender, MouseClickEventArgs e) =>
        SetState(state => state with { Quantity = Math.Max(0, state.Quantity - 1) });
}
