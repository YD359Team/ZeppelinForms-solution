namespace ZeppelinForms.Android;

/// <summary>One activity owns all the layers on its surface.</summary>
internal sealed class ActivityLifetime(IReadOnlyList<IPlatformWindow> windows, Action detach)
{
    internal bool IsEnded { get; private set; }

    internal void End(Action? finishActivity = null)
    {
        // A Closed handler can call Exit even while Android is recreating the activity.
        if (IsEnded) return;
        IsEnded = true;

        detach();

        // Close the top dialog first. Its handlers can close other layers too.
        IPlatformWindow[] layers = windows.ToArray();
        for (int i = layers.Length - 1; i >= 0; i--)
            App.RunGuarded(layers[i].Close);

        finishActivity?.Invoke();
    }
}
