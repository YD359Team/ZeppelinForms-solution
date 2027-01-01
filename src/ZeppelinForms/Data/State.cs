using System.ComponentModel;

namespace ZeppelinForms.Data;

/// <summary>Groups synchronous updates on the UI thread.</summary>
public static class State
{
    [ThreadStatic]
    private static HashSet<Action>? s_pending;

    /// <summary>Write values immediately and defer notifications to the outermost batch.
    /// On failure, already applied writes are still published.</summary>
    public static void Batch(Action update)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (s_pending is not null)
        {
            update();
            return;
        }

        var pending = new HashSet<Action>();
        s_pending = pending;
        try { update(); }
        finally
        {
            try
            {
                // A computed value can depend on several sources in this round.
                // Publish its change once, after all those sources have spoken.
                while (pending.Count != 0)
                {
                    var round = pending.ToArray();
                    pending.Clear();
                    foreach (var publish in round) publish();
                }
            }
            finally { s_pending = null; }
        }
    }

    internal static void Schedule(Action publish)
    {
        if (s_pending is { } pending) pending.Add(publish);
        else publish();
    }

    internal static readonly PropertyChangedEventArgs ValueChanged = new("Value");
}

/// <summary>A component's writable value. Bind Value in C# or use {State Name} in ZFML.</summary>
public sealed class State<T> : INotifyPropertyChanged
{
    private readonly Action _publish;
    private T _value;

    public State(T initialValue)
    {
        _value = initialValue;
        _publish = () => PropertyChanged?.Invoke(this, State.ValueChanged);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Assigning an equal value does not notify bindings.</summary>
    public T Value
    {
        get => _value;
        set
        {
            if (EqualityComparer<T>.Default.Equals(_value, value)) return;
            _value = value;
            if (PropertyChanged is not null) State.Schedule(_publish);
        }
    }

    /// <summary>Replace the value with a function of its current value.</summary>
    public void Update(Func<T, T> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        Value = update(Value);
    }
}

/// <summary>A read-only projection of explicit sources. The calculation must be pure.
/// Reads always see current inputs, including inside a batch.</summary>
public sealed class Computed<T> : INotifyPropertyChanged
{
    private readonly Func<T> _read;
    private readonly INotifyPropertyChanged[] _sources;
    private readonly Action _publish;
    private PropertyChangedEventHandler? _listeners;
    private T _last = default!;

    public Computed(Func<T> read, params INotifyPropertyChanged[] sources)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Length == 0 || sources.Any(source => source is null))
            throw new ArgumentException("Supply at least one source and no null entries.", nameof(sources));

        _read = read;
        _sources = [.. sources];
        _publish = Publish;
    }

    /// <summary>The current result. The previous result is retained only while observed.</summary>
    public T Value => _read();

    public event PropertyChangedEventHandler? PropertyChanged
    {
        add
        {
            if (value is null) return;
            if (_listeners is null)
            {
                _last = Value;
                foreach (var source in _sources) source.PropertyChanged += OnInputChanged;
            }
            _listeners += value;
        }
        remove
        {
            if (_listeners is null) return;
            _listeners -= value;
            if (_listeners is not null) return;
            foreach (var source in _sources) source.PropertyChanged -= OnInputChanged;
            _last = default!;
        }
    }

    private void OnInputChanged(object? sender, PropertyChangedEventArgs args) => State.Schedule(_publish);

    private void Publish()
    {
        if (_listeners is null) return;
        T next = Value;
        if (EqualityComparer<T>.Default.Equals(_last, next)) return;
        _last = next;
        _listeners.Invoke(this, State.ValueChanged);
    }
}
