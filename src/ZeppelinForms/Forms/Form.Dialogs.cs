using ZeppelinForms.Forms.Enums;

namespace ZeppelinForms.Forms;

/// <summary>A form as a dialog: shown over its owner and awaited, closed with
/// <see cref="Accept"/> and a value or with <see cref="Cancel"/>.</summary>
public partial class Form
{
    private bool _dialogAccepted;
    private object? _dialogValue;

    /// <summary>Show the dialog and wait for the result. Requires a platform
    /// with a nested loop; where there is none, use ShowDialogAsync.</summary>
    public DialogResult<T> ShowDialog<T>(Form owner)
    {
        IPlatform platform = owner.Platform
            ?? throw new InvalidOperationException("The dialog owner is not bound to a platform yet.");

        if (platform is not INestedLoopSupport loop)
            throw new NotSupportedException(
                $"Platform {platform.GetType().Name} does not support a nested loop. " +
                "Use ShowDialogAsync.");

        var ownerWindow = BeginDialog(owner, platform);

        try
        {
            loop.RunNestedLoop(PlatformWindow!);
        }
        finally
        {
            EndDialog(owner, ownerWindow);
        }

        return Result<T>();
    }

    /// <summary>Show the dialog without blocking the calling code. Works
    /// on any platform, including those without a nested loop.</summary>
    public async Task<DialogResult<T>> ShowDialogAsync<T>(Form owner)
    {
        IPlatform platform = owner.Platform
            ?? throw new InvalidOperationException("The dialog owner is not bound to a platform yet.");

        var ownerWindow = BeginDialog(owner, platform);

        try
        {
            await _dialogClosed!.Task;
        }
        finally
        {
            EndDialog(owner, ownerWindow);
        }

        return Result<T>();
    }

    private TaskCompletionSource? _dialogClosed;

    private IPlatformWindow? BeginDialog(Form owner, IPlatform platform)
    {
        ValidateOwner(owner);
        if (_dialogClosed is not null || (!_isClosed && PlatformWindow is not null))
            throw new InvalidOperationException("The form already has a window or a pending dialog result.");

        var ownerWindow = owner.PlatformWindow;
        IsDialog = true;
        Platform = platform;

        _dialogAccepted = false;
        _dialogValue = null;

        // completion is awaited both synchronously and asynchronously: the source
        // is one — the window closing, wherever it came from
        _dialogClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // before the window: Win32 makes the dialog owned at creation, X11 marks it
        // transient for the owner and a dialog before mapping. Without an owner the
        // dialog was a window of its own and could fall behind the one it blocked
        SetOwner(owner);

        try
        {
            // and sized to its content, if it asks to be: the window is created at Size
            ApplySizeToContent();
            platform.CreateWindow(this);
        }
        catch
        {
            // A host can reject a second window, for example an embedded Apple view.
            SetOwner(null);
            IsDialog = false;
            _dialogClosed = null;
            throw;
        }

        // modality is a disabled owner, not a nested loop:
        // the first is needed everywhere, the second only on desktop platforms
        ownerWindow?.SetEnabled(false);

        Show();
        return ownerWindow;
    }

    // RequestClose runs while this dialog still belongs to the owner. By the
    // time the await resumes it has left the list and another dialog may have opened.
    private bool BlocksOwnerBesides(Form closing)
    {
        foreach (Form child in _ownedForms)
            if (!ReferenceEquals(child, closing) && child._dialogClosed is not null)
                return true;
        return false;
    }

    private void EndDialog(Form owner, IPlatformWindow? ownerWindow)
    {
        _dialogClosed = null;
        if (ownerWindow is null || owner._isClosed ||
            !ReferenceEquals(owner.PlatformWindow, ownerWindow) || owner.BlocksOwnerBesides(this)) return;

        ownerWindow.SetEnabled(true);
        ownerWindow.Activate();
    }

    internal DialogResult<T> Result<T>() =>
        _dialogAccepted && _dialogValue is T typed
            ? new DialogResult<T>(true, typed)
            : DialogResult<T>.Cancelled();

    /// <summary>Close the dialog with a result.</summary>
    public void Accept(object? value = null) => CloseWithResult(accepted: true, value);

    public void Cancel() => CloseWithResult(accepted: false, value: null);

    /// <summary>Close with a result. The result is set before <see cref="Closing"/>,
    /// so a handler sees what the dialog is closing with; if the handler keeps the
    /// dialog open, the result is taken back — the dialog is not closed, and a later
    /// close from the title bar must not return what was refused.</summary>
    private void CloseWithResult(bool accepted, object? value)
    {
        bool previousAccepted = _dialogAccepted;
        object? previousValue = _dialogValue;

        _dialogAccepted = accepted;
        _dialogValue = value;

        if (RequestClose(CloseReason.Code))
        {
            PlatformWindow?.Close();
            return;
        }

        _dialogAccepted = previousAccepted;
        _dialogValue = previousValue;
    }
}
