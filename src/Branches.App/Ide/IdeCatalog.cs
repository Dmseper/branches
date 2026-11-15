using System.Text.RegularExpressions;

namespace Branches.App.Ide;

public enum IdeKind { JetBrains, VsCode, VisualStudio, NotepadPlusPlus, Custom }

/// <param name="Id">A stable settings identifier independent of the installation path and version.</param>
/// <param name="Executable">The executable path; for Toolbox scripts, the resolved path to the actual .exe.</param>
public sealed record IdeInfo(string Id, string Name, IdeKind Kind, string Executable);

/// <summary>Environment access for IDE discovery, abstracted to allow testing without a real file system.</summary>
public interface IIdeEnvironment
{
    string? Variable(string name);
    bool FileExists(string path);
    IReadOnlyList<string> Files(string directory, string pattern);
    IReadOnlyList<string> Directories(string directory);
    string? ReadText(string path);
}

public sealed class SystemIdeEnvironment : IIdeEnvironment
{
    public string? Variable(string name) => Environment.GetEnvironmentVariable(name);
    public bool FileExists(string path) => File.Exists(path);

    public IReadOnlyList<string> Files(string directory, string pattern)
    {
        try { return Directory.Exists(directory) ? Directory.GetFiles(directory, pattern) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public IReadOnlyList<string> Directories(string directory)
    {
        try { return Directory.Exists(directory) ? Directory.GetDirectories(directory) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public string? ReadText(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>
/// Discovers installed editors: JetBrains products through Toolbox scripts and standalone installations, VS Code, and Cursor;
/// also Visual Studio and Notepad++ on Windows. Search locations differ across Windows, macOS, and Linux.
/// </summary>
public sealed partial class IdeDetector(IIdeEnvironment environment)
{
    public IdeDetector() : this(new SystemIdeEnvironment()) { }

    /// <summary>Maps Toolbox scripts (idea.cmd, rider.cmd …) and executables in bin to display names.</summary>
    private static readonly (string Name, string Display)[] JetBrainsProducts =
    [
        ("idea", "IntelliJ IDEA"), ("ideac", "IntelliJ IDEA Community"), ("rider", "Rider"), ("webstorm", "WebStorm"),
        ("phpstorm", "PhpStorm"), ("pycharm", "PyCharm"), ("goland", "GoLand"), ("clion", "CLion"), ("rubymine", "RubyMine"),
        ("datagrip", "DataGrip"), ("rustrover", "RustRover"), ("dataspell", "DataSpell"), ("aqua", "Aqua"), ("studio", "Android Studio")
    ];

    /// <summary>The product directory in Linux snap packages (the command name under /snap/bin).</summary>
    private static readonly (string Name, string Snap)[] SnapNames =
    [
        ("idea", "intellij-idea-ultimate"), ("ideac", "intellij-idea-community"), ("pycharm", "pycharm-professional"),
        ("pycharm", "pycharm-community"), ("webstorm", "webstorm"), ("phpstorm", "phpstorm"), ("goland", "goland"), ("clion", "clion"),
        ("rider", "rider"), ("rubymine", "rubymine"), ("datagrip", "datagrip"), ("rustrover", "rustrover"), ("studio", "android-studio")
    ];

    public IReadOnlyList<IdeInfo> Detect()
    {
        var found = new List<IdeInfo>();
        switch (Platform.OsPlatform.Current)
        {
            case Platform.OsPlatform.Kind.MacOS:
                DetectMacToolbox(found);
                DetectMacApplications(found);
                break;
            case Platform.OsPlatform.Kind.Linux:
                DetectLinuxToolbox(found);
                DetectLinuxInstalls(found);
                break;
            default:
                DetectJetBrainsToolbox(found);
                DetectJetBrainsInstalls(found);
                DetectVsCodeFamily(found);
                DetectVisualStudio(found);
                DetectNotepadPlusPlus(found);
                break;
        }

        // The same editor may be discovered through both Toolbox and a standalone installation.
        return found
            .GroupBy(i => i.Executable, Services.PathUtil.Comparer)
            .Select(g => g.First())
            .GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
    }

    private string? Home => environment.Variable("HOME");

    /// <summary>Extensionless Toolbox scripts (idea, rider…): executable shell scripts that can be launched directly.</summary>
    private void DetectScripts(List<IdeInfo> found, string folder)
    {
        foreach (var script in environment.Files(folder, "*"))
        {
            var product = JetBrainsProducts.FirstOrDefault(p => p.Name == Path.GetFileName(script));
            if (product.Name is not null) found.Add(new IdeInfo("jetbrains:" + product.Name, product.Display, IdeKind.JetBrains, script));
        }
    }

    private void DetectMacToolbox(List<IdeInfo> found)
    {
        if (Home is { } home) DetectScripts(found, Path.Combine(home, "Library", "Application Support", "JetBrains", "Toolbox", "scripts"));
    }

    /// <summary>
    /// macOS applications: JetBrains products use the binary in <c>Contents/MacOS</c>; VS Code and Cursor use their command
    /// in <c>Contents/Resources/app/bin</c>, which supports -g file:line.
    /// </summary>
    private void DetectMacApplications(List<IdeInfo> found)
    {
        var roots = new List<string> { "/Applications" };
        if (Home is { } home)
        {
            roots.Add(Path.Combine(home, "Applications"));
            roots.Add(Path.Combine(home, "Applications", "JetBrains Toolbox"));
        }
        foreach (var root in roots)
        foreach (var app in environment.Directories(root).Where(d => d.EndsWith(".app", StringComparison.OrdinalIgnoreCase)))
        {
            var bundle = Path.GetFileNameWithoutExtension(app);
            foreach (var product in JetBrainsProducts)
            {
                var binary = Path.Combine(app, "Contents", "MacOS", product.Name);
                if (environment.FileExists(binary))
                    found.Add(new IdeInfo("jetbrains:" + product.Name, product.Display, IdeKind.JetBrains, binary));
            }
            (string Id, string Name, string Command)? code = bundle switch
            {
                "Visual Studio Code" => ("vscode", "Visual Studio Code", "code"),
                "Visual Studio Code - Insiders" => ("vscode-insiders", "VS Code Insiders", "code-insiders"),
                "Cursor" => ("cursor", "Cursor", "cursor"),
                _ => null
            };
            if (code is { } c && Path.Combine(app, "Contents", "Resources", "app", "bin", c.Command) is var cli && environment.FileExists(cli))
                found.Add(new IdeInfo(c.Id, c.Name, IdeKind.VsCode, cli));
        }
    }

    private void DetectLinuxToolbox(List<IdeInfo> found)
    {
        if (Home is { } home) DetectScripts(found, Path.Combine(home, ".local", "share", "JetBrains", "Toolbox", "scripts"));
    }

    /// <summary>Linux: snap packages, extracted JetBrains archives (/opt, ~/.local/share/JetBrains), and packaged VS Code/Cursor.</summary>
    private void DetectLinuxInstalls(List<IdeInfo> found)
    {
        foreach (var (name, snap) in SnapNames)
        {
            var product = JetBrainsProducts.First(p => p.Name == name);
            var command = Path.Combine("/snap/bin", snap);
            if (environment.FileExists(command)) found.Add(new IdeInfo("jetbrains:" + name, product.Display, IdeKind.JetBrains, command));
        }

        var roots = new List<string> { "/opt" };
        if (Home is { } home) roots.Add(Path.Combine(home, ".local", "share", "JetBrains"));
        foreach (var root in roots)
        foreach (var directory in environment.Directories(root))
        foreach (var product in JetBrainsProducts)
        foreach (var candidate in new[] { Path.Combine(directory, "bin", product.Name), Path.Combine(directory, "bin", product.Name + ".sh") })
        {
            if (!environment.FileExists(candidate)) continue;
            found.Add(new IdeInfo("jetbrains:" + product.Name, product.Display, IdeKind.JetBrains, candidate));
            break;
        }

        (string Id, string Name, string Path)[] code =
        [
            ("vscode", "Visual Studio Code", "/usr/bin/code"),
            ("vscode", "Visual Studio Code", "/snap/bin/code"),
            ("vscode", "Visual Studio Code", "/usr/share/code/bin/code"),
            ("vscode-insiders", "VS Code Insiders", "/usr/bin/code-insiders"),
            ("cursor", "Cursor", "/usr/bin/cursor"),
            ("cursor", "Cursor", "/opt/cursor/cursor")
        ];
        foreach (var (id, name, path) in code)
            if (environment.FileExists(path)) found.Add(new IdeInfo(id, name, IdeKind.VsCode, path));
    }

    private void DetectJetBrainsToolbox(List<IdeInfo> found)
    {
        var local = environment.Variable("LOCALAPPDATA");
        if (local is null) return;

        foreach (var script in environment.Files(Path.Combine(local, "JetBrains", "Toolbox", "scripts"), "*.cmd"))
        {
            var name = Path.GetFileNameWithoutExtension(script).ToLowerInvariant();
            var product = JetBrainsProducts.FirstOrDefault(p => p.Name == name);
            if (product.Name is null) continue;

            // A Toolbox script wraps a command such as '"C:\...\idea64.exe" %*': resolve the executable to avoid running .cmd through a shell.
            var executable = ResolveScriptTarget(script) ?? script;
            found.Add(new IdeInfo("jetbrains:" + product.Name, product.Display, IdeKind.JetBrains, executable));
        }
    }

    private void DetectJetBrainsInstalls(List<IdeInfo> found)
    {
        foreach (var root in new[] { environment.Variable("ProgramFiles"), environment.Variable("ProgramW6432") }
                     .Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var directory in environment.Directories(Path.Combine(root!, "JetBrains")))
            foreach (var product in JetBrainsProducts)
            {
                var exe = Path.Combine(directory, "bin", product.Name + "64.exe");
                if (environment.FileExists(exe)) found.Add(new IdeInfo("jetbrains:" + product.Name, product.Display, IdeKind.JetBrains, exe));
            }
        }
    }

    private void DetectVsCodeFamily(List<IdeInfo> found)
    {
        var local = environment.Variable("LOCALAPPDATA");
        var programFiles = environment.Variable("ProgramFiles");
        (string Id, string Name, string? Path)[] candidates =
        [
            ("vscode", "Visual Studio Code", local is null ? null : Path.Combine(local, "Programs", "Microsoft VS Code", "Code.exe")),
            ("vscode", "Visual Studio Code", programFiles is null ? null : Path.Combine(programFiles, "Microsoft VS Code", "Code.exe")),
            ("vscode-insiders", "VS Code Insiders", local is null ? null : Path.Combine(local, "Programs", "Microsoft VS Code Insiders", "Code - Insiders.exe")),
            ("cursor", "Cursor", local is null ? null : Path.Combine(local, "Programs", "cursor", "Cursor.exe"))
        ];
        foreach (var (id, name, path) in candidates)
            if (path is not null && environment.FileExists(path)) found.Add(new IdeInfo(id, name, IdeKind.VsCode, path));
    }

    private void DetectVisualStudio(List<IdeInfo> found)
    {
        foreach (var root in new[] { environment.Variable("ProgramFiles"), environment.Variable("ProgramFiles(x86)") }
                     .Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var year in environment.Directories(Path.Combine(root!, "Microsoft Visual Studio")))
            foreach (var edition in environment.Directories(year))
            {
                var exe = Path.Combine(edition, "Common7", "IDE", "devenv.exe");
                if (environment.FileExists(exe))
                    found.Add(new IdeInfo("visualstudio:" + Path.GetFileName(year), $"Visual Studio {Path.GetFileName(year)}", IdeKind.VisualStudio, exe));
            }
        }
    }

    private void DetectNotepadPlusPlus(List<IdeInfo> found)
    {
        foreach (var root in new[] { environment.Variable("ProgramFiles"), environment.Variable("ProgramFiles(x86)") }.Where(r => !string.IsNullOrEmpty(r)))
        {
            var exe = Path.Combine(root!, "Notepad++", "notepad++.exe");
            if (environment.FileExists(exe)) found.Add(new IdeInfo("notepad++", "Notepad++", IdeKind.NotepadPlusPlus, exe));
        }
    }

    private string? ResolveScriptTarget(string script)
    {
        var text = environment.ReadText(script);
        if (text is null) return null;
        var match = QuotedExecutable().Match(text);
        return match.Success && environment.FileExists(match.Groups[1].Value) ? match.Groups[1].Value : null;
    }

    [GeneratedRegex("\"([^\"]+\\.exe)\"", RegexOptions.IgnoreCase)]
    private static partial Regex QuotedExecutable();
}
