using Android.App;
using Android.OS;
using Android.Util;
using Android.Views;
using Android.Views.InputMethods;
using ZeppelinForms.Android;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls.Text;

namespace ZeppelinForms.Smoke;

[Activity(Name = "com.yd359.zeppelinforms.smoke.SmokeActivity", MainLauncher = true, Exported = true)]
public sealed class SmokeActivity : Activity
{
    private const string Tag = "ZfSmoke";
    private static int s_generation;
    private static int s_mainClosed;
    private static int s_dialogClosed;
    private static Task? s_dialog;
    private static IInputConnection? s_oldConnection;

    private TextBox _editor = null!;
    private Form _main = null!;
    private AndroidPlatform _platform = null!;
    private bool _started;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Log.Info(Tag, "Creating activity");
        base.OnCreate(savedInstanceState);
        _platform = AndroidApp.Run(this, () => _main = new Form { Content = _editor = new TextBox() });
        _main.Closed += (_, _) => Log.Info(Tag, $"Main closed {++s_mainClosed}");
        Log.Info(Tag, "Waiting for window focus");
    }

    protected override void OnResume()
    {
        base.OnResume();
        Window!.DecorView.Post(WaitForFocus);
    }

    private void WaitForFocus()
    {
        // Android may preserve the focused window across recreation. In that
        // case there is no focus transition for the new activity to observe.
        if (_started || IsDestroyed || IsFinishing) return;
        if (!HasWindowFocus)
        {
            Window!.DecorView.PostDelayed(WaitForFocus, 100);
            return;
        }

        _started = true;
        RunChecks();
    }

    private async void RunChecks()
    {
        try
        {
            int generation = ++s_generation;
            Log.Info(Tag, $"Activity {generation}");
            if (s_dialog is not null)
            {
                await s_dialog.WaitAsync(TimeSpan.FromSeconds(10));
                Check(s_mainClosed == generation - 1 && s_dialogClosed == generation - 1, "close counts");
                using var late = new Java.Lang.String("late");
                Check(!s_oldConnection!.CommitText(late, 1), "old connection accepted text");
                s_oldConnection.Dispose();
                s_oldConnection = null;
            }

            Check(Form.OpenForms.Count == 1 && Form.OpenForms[0] == _main, "unexpected open forms");
            Check(string.IsNullOrEmpty(_editor.Text), "stale text");
            Log.Info(Tag, "Connecting editor");
            using var connection = Connect(_editor);
            using var word = new Java.Lang.String("Привет🙂");
            Check(connection.CommitText(word, 1) && _editor.Text == word.ToString(), "multi-character commit");

            Log.Info(Tag, "Checking clipboard");
            var clipboard = new AndroidClipboard(this);
            string marker = $"generation-{generation}";
            Check(clipboard.TrySetText(marker) && clipboard.GetText() == marker, "clipboard");

            if (generation == 3)
            {
                _platform.Exit();
                Check(IsFinishing && s_mainClosed == 3 && Form.OpenForms.Count == 0, "explicit exit");
                Log.Info(Tag, "PASS");
                return;
            }

            Log.Info(Tag, "Opening dialog");
            var field = new TextBox();
            var dialog = new Form { Content = field };
            dialog.Closed += (_, _) => Log.Info(Tag, $"Dialog closed {++s_dialogClosed}");
            s_dialog = dialog.ShowDialogAsync<bool>(_main);
            Check(!s_dialog.IsCompleted && Form.OpenForms.Count == 2, "dialog did not open");
            s_oldConnection = Connect(field);
            Log.Info(Tag, "Requesting recreation");
            Recreate();
        }
        catch (Exception error)
        {
            Log.Error(Tag, $"FAIL {error}");
        }
    }

    private IInputConnection Connect(TextBox field)
    {
        Check(field.Focus(), "editor focus");
        var content = FindViewById<ViewGroup>(global::Android.Resource.Id.Content)!;
        var view = (ZeppelinView)content.GetChildAt(0)!;
        using var info = new EditorInfo();
        return view.OnCreateInputConnection(info) ?? throw new InvalidOperationException("No input connection");
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}
