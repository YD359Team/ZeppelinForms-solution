using Android.App;
using Android.Content.PM;
using Android.OS;
using ZeppelinForms.Android;
using ZeppelinForms.Theming;
using ZF_SharedLib;

namespace ZF_Android;

[Activity(
    Label = "ZF Android",
    MainLauncher = true, 
    WindowSoftInputMode = Android.Views.SoftInput.AdjustResize,
    // без этого поворот экрана и смена плотности пересоздают активность,
    // а с ней и всё дерево форм — состояние примера терялось бы каждый раз.
    // Размер приедет сам, через ZeppelinView.OnSizeChanged
    ConfigurationChanges = ConfigChanges.Orientation
        | ConfigChanges.ScreenSize
        | ConfigChanges.ScreenLayout
        | ConfigChanges.Density)]
public sealed class MainActivity : Activity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        AndroidApp.Run(this, () => new ExampleMainForm(showStartup: true), assets: ["Laughing.png", "styles.zss"], theme: Themes.FluentLight);
    }
}