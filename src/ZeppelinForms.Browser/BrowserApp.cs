using ZeppelinForms.Drawing;
using ZeppelinForms.Forms;
using ZeppelinForms.Theming;

namespace ZeppelinForms.Browser;

/// <summary>
/// Starting an application in a browser in one line. Gathers together what
/// otherwise has to be repeated in every Program.cs: downloading resources into
/// the file system, creating the platform, substituting the font and catching
/// an initialization failure.
/// </summary>
public static class BrowserApp
{
    /// <param name="mainForm">Exactly a factory, not a ready form: the form's
    /// constructor already measures text, and the measurer appears only after the
    /// platform is created. A ready object would be built before the call —
    /// in the arguments.</param>
    /// <param name="font">The path to the font file — also its address on the server.
    /// null leaves Font.Default as is, and text will be drawn with the fallback
    /// typeface: a browser has no fonts of its own for Skia. The characters the font
    /// lacks — Hebrew, Arabic, CJK in a Latin font — come from <see cref="FontFallbacks"/>,
    /// whose files are downloaded with it: add them before calling this.</param>
    /// <param name="preload">Other files that will be needed synchronously:
    /// pictures for Image.LoadAsset and anything else from disk.</param>
    /// <param name="fontFamily">The family name. By default it is taken
    /// from the file name — "Inter-Regular.ttf" gives "Inter".</param>
    /// <param name="theme">The theme to start with — App.StartupTheme;
    /// null keeps the current one.</param>
    public static Task RunAsync(
        Func<Form> mainForm,
        string? font = null,
        IEnumerable<string>? preload = null,
        string? fontFamily = null,
        float fontSize = 14f,
        string canvasId = "zf-canvas",
        Theme? theme = null) =>
        RunWithPlatformAsync(() => BrowserPlatform.Create(canvasId), mainForm, font, preload, fontFamily, fontSize, theme);

    /// <summary>Create the selected platform after fonts and images are ready.</summary>
    public static async Task RunWithPlatformAsync(
        Func<BrowserPlatform> platformFactory, Func<Form> mainForm, string? font = null,
        IEnumerable<string>? preload = null, string? fontFamily = null,
        float fontSize = 14f, Theme? theme = null)
    {
        try
        {
            List<string> files = [];

            if (font is not null)
                files.Add(font);

            if (preload is not null)
                files.AddRange(preload);

            // the fallback fonts are read when a character is missing from the font,
            // synchronously, in the middle of drawing: they are downloaded up front too.
            // A browser has no fonts of its own, so they are all there is beyond the one
            files.AddRange(FontFallbacks.Paths);

            // downloaded before the platform is created: it registers the text
            // measurer, and that one goes for the font on the very first access
            if (files.Count > 0)
                await BrowserPlatform.PreloadAsync([.. files]);

            BrowserPlatform platform = platformFactory();

            if (font is not null)
            {
                Font.Default = new Font(fontFamily ?? FamilyFromPath(font), fontSize)
                    .WithFile(font);
            }

            // the form is built only now: the text measurer
            // and the default font are already in place
            App app = new(platform) { MainForm = mainForm() };
            app.Run();
        }
        catch (Exception exception)
        {
            // without this an initialization failure is visible only in the browser
            // Console, while the page stays white and hints at nothing
            Console.WriteLine($"ZeppelinForms: startup failed. {exception}");
            throw;
        }
    }

    /// <summary>"/fonts/Inter-Regular.ttf" -> "Inter". The family name is needed
    /// only to compare typefaces inside the cache: the font itself is taken
    /// by path, and no system lookup happens.</summary>
    private static string FamilyFromPath(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        int dash = name.IndexOf('-');

        return dash > 0 ? name[..dash] : name;
    }
}