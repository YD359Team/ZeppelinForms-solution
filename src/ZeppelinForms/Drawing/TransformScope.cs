namespace ZeppelinForms.Drawing;

/// <summary>Restores drawing state at the end of a using block. Keep scopes
/// nested and do not copy them.</summary>
public ref struct TransformScope
{
    private Graphics? _graphics;

    internal TransformScope(Graphics graphics) => _graphics = graphics;

    public void Dispose()
    {
        Graphics? graphics = _graphics;
        _graphics = null;
        graphics?.Restore();
    }
}
