using System.IO;
using System.Runtime.InteropServices;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.Shell;

namespace ZeppelinForms.VisualStudio;

/// <summary>Which project is being edited, and where its build puts the assembly.</summary>
internal static class ProjectOutput
{
    /// <summary>The built assembly of the active document's project — or of the project
    /// selected in Solution Explorer, or of the startup project. Null — none of them.</summary>
    public static string? ForActiveProject(DTE2 dte)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        Project? project = ActiveProject(dte);

        return project is null ? null : AssemblyPath(project);
    }

    private static Project? ActiveProject(DTE2 dte)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        Project? document = Try(() =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return dte.ActiveDocument?.ProjectItem?.ContainingProject;
        });
        if (document is not null && HasFile(document)) return document;

        Project? selection = Try(() =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return dte.ActiveSolutionProjects is Array { Length: > 0 } selected
                ? selected.GetValue(selected.GetLowerBound(0)) as Project : null;
        });
        if (selection is not null && HasFile(selection)) return selection;

        Project? startup = Try(() =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (dte.Solution.SolutionBuild.StartupProjects is Array { Length: > 0 } projects &&
                projects.GetValue(projects.GetLowerBound(0)) is string name)
                return dte.Solution.Item(name);
            return null;
        });
        if (startup is not null && HasFile(startup)) return startup;

        return null;
    }

    /// <summary>A real project, not a solution folder or "Miscellaneous Files".</summary>
    private static bool HasFile(Project project)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? file = Try(() =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return project.FullName;
        });
        return !string.IsNullOrEmpty(file) && File.Exists(file);
    }

    /// <summary>The output assembly by the project's active configuration; when that
    /// can't be read — a project system without the properties, a multi-targeting
    /// project — the newest assembly of that name under bin.</summary>
    public static string? AssemblyPath(Project project)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        // A project can unload between selection and reading the active configuration.
        string? file = Try(() =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return project.FullName;
        });
        if (string.IsNullOrEmpty(file) || Path.GetDirectoryName(file) is not { Length: > 0 } directory)
            return null;

        Properties? properties = Try(() =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return project.Properties;
        });
        string? assemblyName = Property(properties, "AssemblyName");
        string? outputPath = Try(() =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return Property(project.ConfigurationManager?.ActiveConfiguration?.Properties, "OutputPath");
        });
        string? fileName = Property(properties, "OutputFileName");

        if (outputPath is not null && fileName is not null)
        {
            string candidate = Path.GetFullPath(Path.Combine(directory, outputPath, fileName));

            // an application on .NET is built into Name.dll; Name.exe next to it is
            // only the launcher
            if (candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                string managed = Path.ChangeExtension(candidate, ".dll");
                if (File.Exists(managed)) candidate = managed;
            }

            if (File.Exists(candidate)) return candidate;
        }

        if (assemblyName is null) return null;

        string bin = Path.Combine(directory, "bin");

        if (!Directory.Exists(bin)) return Path.Combine(bin, assemblyName + ".dll");

        return Directory.EnumerateFiles(bin, assemblyName + ".dll", SearchOption.AllDirectories)
                   .Where(f => !f.Contains(Path.DirectorySeparatorChar + "ref" + Path.DirectorySeparatorChar))
                   .OrderByDescending(File.GetLastWriteTimeUtc)
                   .FirstOrDefault()
               ?? Path.Combine(bin, assemblyName + ".dll");
    }

    private static string? Property(Properties? properties, string name)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        return Try(() =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return properties?.Item(name)?.Value as string;
        }) is { Length: > 0 } value ? value : null;
    }

    /// <summary>DTE answers a missing property or a half-loaded project with an
    /// exception rather than a null.</summary>
    private static T? Try<T>(Func<T?> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception e) when (e is COMException or InvalidComObjectException or ArgumentException or NotImplementedException or InvalidCastException)
        {
            return null;
        }
    }
}