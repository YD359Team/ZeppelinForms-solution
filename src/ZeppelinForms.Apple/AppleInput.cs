namespace ZeppelinForms.Apple;

// UIKit identifies a finger by the lifetime of the native touch object.
// Never truncate a 64-bit handle into a framework pointer ID.
internal sealed class AppleContacts
{
    internal readonly record struct Contact(int Id, bool Primary);
    private readonly Dictionary<nint, Contact> _active = [];
    private int _next = 10;

    internal bool Begin(nint handle, out Contact contact)
    {
        if (_active.TryGetValue(handle, out contact)) return false;
        contact = new Contact(_next++, _active.Count == 0);
        _active.Add(handle, contact);
        return true;
    }

    internal bool Move(nint handle, out Contact contact) => _active.TryGetValue(handle, out contact);
    internal bool End(nint handle, out Contact contact) => _active.Remove(handle, out contact);
    internal void Reset() => _active.Clear();
}

internal sealed class AppleScroll
{
    private double _x;
    private double _y;

    internal (int Vertical, int Horizontal) Add(double x, double y, bool precise)
    {
        // A wheel notch is 120 units. Keep subpixel trackpad movement between events.
        double factor = precise ? 1 : 120;
        _x += x * factor;
        _y += y * factor;
        int horizontal = (int)_x;
        int vertical = (int)_y;
        _x -= horizontal;
        _y -= vertical;
        return (vertical, horizontal);
    }

    internal void Reset() => _x = _y = 0;
}
