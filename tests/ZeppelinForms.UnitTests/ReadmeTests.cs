using Xunit;
using ZeppelinForms.Forms.Controls.Base;

namespace ZeppelinForms.UnitTests;

public sealed class ReadmeTests
{
    [Fact]
    public void TheControlCatalogListsEachConcreteCoreControlOnce()
    {
        using var stream = typeof(ReadmeTests).Assembly.GetManifestResourceStream("ZeppelinForms.Readme")!;
        using var reader = new StreamReader(stream);
        string readme = reader.ReadToEnd();
        const string start = "<!-- controls:start -->";
        const string end = "<!-- controls:end -->";
        int from = readme.IndexOf(start, StringComparison.Ordinal);
        int to = readme.IndexOf(end, StringComparison.Ordinal);
        Assert.True(from >= 0 && to > from, "Missing README control catalog markers.");

        string[] documented = readme[(from + start.Length)..to].Split('`')
            .Where((_, index) => index % 2 == 1).ToArray();
        string[] controls = typeof(UIElement).Assembly.GetExportedTypes()
            .Where(type => !type.IsAbstract && type.IsSubclassOf(typeof(UIElement)))
            .Select(type => type.Name).ToArray();

        Assert.Distinct(documented);
        Assert.Empty(controls.Except(documented));
        Assert.Empty(documented.Except(controls));
    }
}
