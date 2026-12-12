using System.ComponentModel;
using Branches.App.Ide;
using Branches.App.Models;

namespace Branches.Tests;

/// <summary>Environment for testing IDE discovery without a real file system.</summary>
internal sealed class FakeIdeEnvironment : IIdeEnvironment
{
    public Dictionary<string, string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ExistingFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> Directory { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? Variable(string name) => Variables.TryGetValue(name, out var value) ? value : null;
    public bool FileExists(string path) => ExistingFiles.Contains(path);

    public IReadOnlyList<string> Files(string directory, string pattern) =>
        Directory.TryGetValue(directory, out var entries) ? entries.Where(e => e.EndsWith(pattern.TrimStart('*'), StringComparison.OrdinalIgnoreCase)).ToList() : [];

    public IReadOnlyList<string> Directories(string directory) =>
        Directory.TryGetValue(directory, out var entries) ? entries.Where(e => !e.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)).ToList() : [];

    public string? ReadText(string path) => Texts.TryGetValue(path, out var text) ? text : null;
}

internal sealed class RecordingStarter : IProcessStarter
{
    public List<(string Executable, string[] Arguments)> Started { get; } = [];
    public Exception? Failure { get; set; }

    public void Start(string executable, IReadOnlyList<string> arguments)
    {
        if (Failure is not null) throw Failure;
        Started.Add((executable, arguments.ToArray()));
    }
}

public sealed class IdeCommandBuilderTests
{
    private const string Repo = @"C:\code\my repo";

    [WindowsFact]
    public void Tokenize_KeepsQuotedTextTogether_AndIgnoresRepeatedSpaces()
    {
        Assert.Equal(["--goto", "C:\\a b\\c.cs:1", "-x"], IdeCommandBuilder.Tokenize("  --goto   \"C:\\a b\\c.cs:1\"  -x "));
        Assert.Equal(["a\"b".Replace("\"", ""), "c"], IdeCommandBuilder.Tokenize("a\"b\" c").Select(t => t.Replace("\"", "")).ToList());
        Assert.Empty(IdeCommandBuilder.Tokenize("   "));
    }

    [WindowsFact]
    public void JetBrains_FileOpensInTheProjectAtTheLine()
    {
        var command = IdeCommandBuilder.Build(@"C:\idea\idea64.exe",
            IdeCommandBuilder.DefaultTemplate(IdeKind.JetBrains, false, false), new OpenRequest(Repo, "src/App.cs", 42, 7));

        Assert.Equal(@"C:\idea\idea64.exe", command.Executable);
        // Paths containing spaces remain a single argument: launch without a shell.
        Assert.Equal([Repo, "--line", "42", "--column", "7", @"C:\code\my repo\src\App.cs"], command.Arguments);
    }

    [WindowsFact]
    public void JetBrains_RepositoryIsJustTheFolder()
    {
        var command = IdeCommandBuilder.Build("idea64.exe", IdeCommandBuilder.DefaultTemplate(IdeKind.JetBrains, true, false), new OpenRequest(Repo));
        Assert.Equal([Repo], command.Arguments);
    }

    [WindowsFact]
    public void VsCode_WindowsFile_UsesGotoSyntax()
    {
        var command = IdeCommandBuilder.Build("Code.exe", IdeCommandBuilder.DefaultTemplate(IdeKind.VsCode, false, false), new OpenRequest(Repo, "a/b.txt", 3, 4));
        Assert.Equal([Repo, "-g", @"C:\code\my repo\a\b.txt:3:4"], command.Arguments);
    }

    [WindowsFact]
    public void VsCode_WslRepository_OpensThroughRemoteWithLinuxPaths()
    {
        const string wslRepo = @"\\wsl.localhost\Ubuntu\home\dmitry\projects\rfs";
        var file = IdeCommandBuilder.Build("Code.exe", IdeCommandBuilder.DefaultTemplate(IdeKind.VsCode, false, true), new OpenRequest(wslRepo, "web/index.php", 10));
        Assert.Equal(["--remote", "wsl+Ubuntu", "/home/dmitry/projects/rfs", "-g", "/home/dmitry/projects/rfs/web/index.php:10:1"], file.Arguments);

        var folder = IdeCommandBuilder.Build("Code.exe", IdeCommandBuilder.DefaultTemplate(IdeKind.VsCode, true, true), new OpenRequest(wslRepo));
        Assert.Equal(["--remote", "wsl+Ubuntu", "/home/dmitry/projects/rfs"], folder.Arguments);
    }

    [WindowsFact]
    public void VisualStudioAndNotepadPlusPlus_Templates()
    {
        var vs = IdeCommandBuilder.Build("devenv.exe", IdeCommandBuilder.DefaultTemplate(IdeKind.VisualStudio, false, false), new OpenRequest(Repo, "a.cs"));
        Assert.Equal(["/Edit", @"C:\code\my repo\a.cs"], vs.Arguments);

        var np = IdeCommandBuilder.Build("notepad++.exe", IdeCommandBuilder.DefaultTemplate(IdeKind.NotepadPlusPlus, false, false), new OpenRequest(Repo, "a.cs", 9, 2));
        Assert.Equal(["-n9", "-c2", @"C:\code\my repo\a.cs"], np.Arguments);
    }

    [WindowsFact]
    public void LineAndColumn_NeverDropBelowOne()
    {
        var command = IdeCommandBuilder.Build("x", "{line}:{column}", new OpenRequest(Repo, "a.cs", 0, -5));
        Assert.Equal(["1:1"], command.Arguments);
    }

    [WindowsFact]
    public void CustomTemplate_SubstitutesEveryPlaceholder()
    {
        var command = IdeCommandBuilder.Build("sub.exe", "--repo \"{repo}\" {relative} {file}:{line}:{column} {distro}", new OpenRequest(Repo, "x/y.cs", 5, 6));
        Assert.Equal(["--repo", Repo, "x/y.cs", @"C:\code\my repo\x\y.cs:5:6"], command.Arguments);
    }

    [WindowsTheory]
    [InlineData("evil & calc.cs")]
    [InlineData("a;b|c>d.txt")]
    [InlineData("%PATH%.txt")]
    [InlineData("quote\"inside.txt")]
    public void HostilePathCharacters_StayInsideASingleArgument(string name)
    {
        var command = IdeCommandBuilder.Build("ide.exe", "{file}", new OpenRequest(@"C:\r", name));
        Assert.Single(command.Arguments);
        Assert.EndsWith(name, command.Arguments[0]);
    }
}

public sealed class IdeLauncherTests
{
    [WindowsFact]
    public void ExecutableIsStartedDirectly_WithoutAShell()
    {
        var starter = new RecordingStarter();
        new IdeLauncher(starter).Launch(new IdeCommand(@"C:\ide\ide.exe", ["a b", "c"]));
        var (executable, arguments) = Assert.Single(starter.Started);
        Assert.Equal(@"C:\ide\ide.exe", executable);
        Assert.Equal(["a b", "c"], arguments);
    }

    [WindowsFact]
    public void BatchScripts_GoThroughCmdWithSafeArguments()
    {
        var starter = new RecordingStarter();
        new IdeLauncher(starter).Launch(new IdeCommand(@"C:\Toolbox\idea.cmd", [@"C:\my repo\a.cs", "--line", "3"]));
        Assert.Equal("cmd.exe", starter.Started[0].Executable);
        Assert.Equal(["/d", "/c", "call", @"C:\Toolbox\idea.cmd", @"C:\my repo\a.cs", "--line", "3"], starter.Started[0].Arguments);
    }

    [WindowsTheory]
    [InlineData("a&b.cs")]
    [InlineData("a|b.cs")]
    [InlineData("a>b.cs")]
    [InlineData("a^b.cs")]
    [InlineData("%TEMP%.cs")]
    [InlineData("a!b.cs")]
    [InlineData("a\"b.cs")]
    [InlineData("a\nb.cs")]
    public void BatchScripts_RefuseArgumentsWithShellMetacharacters(string argument)
    {
        var starter = new RecordingStarter();
        var launcher = new IdeLauncher(starter);
        var error = Assert.Throws<InvalidOperationException>(() => launcher.Launch(new IdeCommand(@"C:\x\run.bat", [argument])));
        Assert.Contains("небезопасно", error.Message);
        Assert.Empty(starter.Started);
    }

    [WindowsFact]
    public void StartFailures_BecomeFriendlyErrors()
    {
        var starter = new RecordingStarter { Failure = new Win32Exception("не найден") };
        var launcher = new IdeLauncher(starter);
        var error = Assert.Throws<InvalidOperationException>(() => launcher.Launch(new IdeCommand("missing.exe", [])));
        Assert.Contains("missing.exe", error.Message);

        starter.Failure = new FileNotFoundException();
        Assert.Contains("не найден", Assert.Throws<InvalidOperationException>(() => launcher.Launch(new IdeCommand("gone.exe", []))).Message);
    }
}

public sealed class IdeDetectorTests
{
    private const string Local = @"C:\Users\d\AppData\Local";
    private const string Programs = @"C:\Program Files";

    private static FakeIdeEnvironment NewEnvironment()
    {
        var env = new FakeIdeEnvironment();
        env.Variables["LOCALAPPDATA"] = Local;
        env.Variables["ProgramFiles"] = Programs;
        return env;
    }

    [WindowsFact]
    public void ToolboxScripts_ResolveToTheRealExecutable()
    {
        var env = NewEnvironment();
        var scripts = Path.Combine(Local, "JetBrains", "Toolbox", "scripts");
        var idea = Path.Combine(scripts, "idea.cmd");
        env.Directory[scripts] = [idea, Path.Combine(scripts, "mystery.cmd")];
        env.Texts[idea] = "@echo off\r\n\"C:\\Toolbox\\apps\\IDEA\\bin\\idea64.exe\" %*";
        env.ExistingFiles.Add(@"C:\Toolbox\apps\IDEA\bin\idea64.exe");

        var found = new IdeDetector(env).Detect();

        var single = Assert.Single(found);
        Assert.Equal("jetbrains:idea", single.Id);
        Assert.Equal("IntelliJ IDEA", single.Name);
        Assert.Equal(IdeKind.JetBrains, single.Kind);
        Assert.Equal(@"C:\Toolbox\apps\IDEA\bin\idea64.exe", single.Executable);
    }

    [WindowsFact]
    public void ToolboxScript_WithMissingTarget_FallsBackToTheScript()
    {
        var env = NewEnvironment();
        var scripts = Path.Combine(Local, "JetBrains", "Toolbox", "scripts");
        var rider = Path.Combine(scripts, "rider.cmd");
        env.Directory[scripts] = [rider];
        env.Texts[rider] = "\"C:\\gone\\rider64.exe\" %*";

        var found = Assert.Single(new IdeDetector(env).Detect());
        Assert.Equal(rider, found.Executable);
    }

    [WindowsFact]
    public void ProgramFilesInstalls_VsCodeFamily_VisualStudio_AndNotepadPlusPlus()
    {
        var env = NewEnvironment();
        var jetBrains = Path.Combine(Programs, "JetBrains");
        var pycharm = Path.Combine(jetBrains, "PyCharm 2025.1");
        env.Directory[jetBrains] = [pycharm];
        env.ExistingFiles.Add(Path.Combine(pycharm, "bin", "pycharm64.exe"));

        env.ExistingFiles.Add(Path.Combine(Local, "Programs", "Microsoft VS Code", "Code.exe"));
        env.ExistingFiles.Add(Path.Combine(Local, "Programs", "cursor", "Cursor.exe"));

        var vsRoot = Path.Combine(Programs, "Microsoft Visual Studio");
        var year = Path.Combine(vsRoot, "2022");
        var edition = Path.Combine(year, "Community");
        env.Directory[vsRoot] = [year];
        env.Directory[year] = [edition];
        env.ExistingFiles.Add(Path.Combine(edition, "Common7", "IDE", "devenv.exe"));

        env.ExistingFiles.Add(Path.Combine(Programs, "Notepad++", "notepad++.exe"));

        var found = new IdeDetector(env).Detect().ToDictionary(i => i.Id);

        Assert.Equal(IdeKind.JetBrains, found["jetbrains:pycharm"].Kind);
        Assert.Equal(IdeKind.VsCode, found["vscode"].Kind);
        Assert.Equal(IdeKind.VsCode, found["cursor"].Kind);
        Assert.Equal(IdeKind.VisualStudio, found["visualstudio:2022"].Kind);
        Assert.Equal("Visual Studio 2022", found["visualstudio:2022"].Name);
        Assert.Equal(IdeKind.NotepadPlusPlus, found["notepad++"].Kind);
    }

    [WindowsFact]
    public void SameEditorFoundTwice_IsListedOnce()
    {
        var env = NewEnvironment();
        env.Variables["ProgramW6432"] = Programs;
        var jetBrains = Path.Combine(Programs, "JetBrains");
        var idea = Path.Combine(jetBrains, "IntelliJ IDEA");
        env.Directory[jetBrains] = [idea];
        env.ExistingFiles.Add(Path.Combine(idea, "bin", "idea64.exe"));

        Assert.Single(new IdeDetector(env).Detect());
    }

    [WindowsFact]
    public void NothingInstalled_FindsNothing_EvenWithoutEnvironmentVariables()
    {
        Assert.Empty(new IdeDetector(NewEnvironment()).Detect());
        Assert.Empty(new IdeDetector(new FakeIdeEnvironment()).Detect());
    }
}

public sealed class EditorServiceTests
{
    private const string Repo = @"C:\code\repo";

    private sealed class Fixture
    {
        public EditorSettings Settings { get; } = new();
        public RecordingStarter Starter { get; } = new();
        public FakeIdeEnvironment Environment { get; } = new();
        public int Changes { get; private set; }
        public EditorService Service { get; }

        public Fixture(params (string Id, string Name, string Path)[] installed)
        {
            Environment.Variables["ProgramFiles"] = @"C:\Program Files";
            Environment.Variables["LOCALAPPDATA"] = @"C:\Local";
            foreach (var (_, _, path) in installed) Environment.ExistingFiles.Add(path);
            Service = new EditorService(() => Settings, () => Changes++, new IdeDetector(Environment), new IdeLauncher(Starter));
        }
    }

    private static Fixture WithVsCodeAndNotepadPlusPlus()
    {
        var fixture = new Fixture();
        fixture.Environment.ExistingFiles.Add(@"C:\Local\Programs\Microsoft VS Code\Code.exe");
        fixture.Environment.ExistingFiles.Add(@"C:\Program Files\Notepad++\notepad++.exe");
        return fixture;
    }

    [WindowsFact]
    public void NoEditorSelected_FilesOpenInNotepad_NotThroughFileAssociation()
    {
        var fixture = WithVsCodeAndNotepadPlusPlus();
        fixture.Service.OpenFile(Repo, "src/App.cs", 12);

        var (executable, arguments) = Assert.Single(fixture.Starter.Started);
        Assert.Equal("notepad.exe", executable);
        Assert.Equal([@"C:\code\repo\src\App.cs"], arguments);
        Assert.Equal("Блокнот", fixture.Service.DescribeEditor(Repo));
    }

    [WindowsFact]
    public void DefaultEditor_OpensFileWithItsTemplate()
    {
        var fixture = WithVsCodeAndNotepadPlusPlus();
        fixture.Service.SetDefault("vscode");
        fixture.Service.OpenFile(Repo, "src/App.cs", 12, 3);

        var (executable, arguments) = Assert.Single(fixture.Starter.Started);
        Assert.Equal(@"C:\Local\Programs\Microsoft VS Code\Code.exe", executable);
        Assert.Equal([Repo, "-g", @"C:\code\repo\src\App.cs:12:3"], arguments);
        Assert.Equal(1, fixture.Changes);
    }

    [WindowsFact]
    public void RepositoryOverride_WinsOverTheDefault_AndCanBeRemoved()
    {
        var fixture = WithVsCodeAndNotepadPlusPlus();
        fixture.Service.SetDefault("vscode");
        fixture.Service.SetRepositoryOverride(Repo, "notepad++");

        Assert.Equal("Notepad++", fixture.Service.Resolve(Repo)!.Name);
        Assert.Equal("Visual Studio Code", fixture.Service.Resolve(@"C:\other")!.Name);
        Assert.Equal("notepad++", fixture.Service.RepositoryOverride(Repo));

        fixture.Service.SetRepositoryOverride(Repo, null);
        Assert.Equal("Visual Studio Code", fixture.Service.Resolve(Repo)!.Name);
    }

    [WindowsFact]
    public void CustomCommand_UsesItsOwnTemplate_AndBlankValuesFallBack()
    {
        var fixture = new Fixture();
        fixture.Service.SetDefault(EditorSettings.CustomId);
        Assert.Null(fixture.Service.Resolve(Repo));

        fixture.Service.SetCustom(@"  C:\Tools\sublime.exe  ", "{file}:{line}");
        fixture.Service.OpenFile(Repo, "a.txt", 7);
        var (executable, arguments) = Assert.Single(fixture.Starter.Started);
        Assert.Equal(@"C:\Tools\sublime.exe", executable);
        Assert.Equal([@"C:\code\repo\a.txt:7"], arguments);

        fixture.Service.SetCustom(@"C:\Tools\sublime.exe", "   ");
        Assert.Equal("{file}", fixture.Settings.CustomArguments);
    }

    [Fact]
    public void CustomCommand_PreservesPlaceholderTextInFilePaths()
    {
        const string fileName = "My {line} {column} {repo}.cs";
        var repo = Path.Combine(Path.GetTempPath(), "literal {column} repo");
        var fixture = new Fixture();
        fixture.Service.SetDefault(EditorSettings.CustomId);
        fixture.Service.SetCustom("example-editor", "--goto \"{file}:{line}:{column}\" {relative} {unknown}");

        fixture.Service.OpenFile(repo, fileName, 7, 3);

        var (executable, arguments) = Assert.Single(fixture.Starter.Started);
        Assert.Equal("example-editor", executable);
        Assert.Equal(["--goto", Path.Combine(repo, fileName) + ":7:3", fileName, "{unknown}"], arguments);
    }

    [WindowsFact]
    public void SelectedEditorThatDisappeared_ActsAsNothingSelected()
    {
        var fixture = WithVsCodeAndNotepadPlusPlus();
        fixture.Settings.DefaultIdeId = "jetbrains:idea";
        Assert.Null(fixture.Service.Resolve(Repo));
        fixture.Service.OpenFile(Repo, "a.cs");
        Assert.Equal("notepad.exe", fixture.Starter.Started[0].Executable);
    }

    [WindowsFact]
    public void OpenRepository_NeedsAnEditorThatKnowsFolders()
    {
        var fixture = WithVsCodeAndNotepadPlusPlus();
        Assert.Throws<InvalidOperationException>(() => fixture.Service.OpenRepository(Repo));

        fixture.Service.SetDefault("notepad++");
        Assert.False(fixture.Service.CanOpenRepository(Repo));
        Assert.Throws<InvalidOperationException>(() => fixture.Service.OpenRepository(Repo));

        fixture.Service.SetDefault("vscode");
        Assert.True(fixture.Service.CanOpenRepository(Repo));
        fixture.Service.OpenRepository(Repo);
        Assert.Equal([Repo], fixture.Starter.Started[^1].Arguments);
    }

    [WindowsFact]
    public void Choices_ListNotSelected_Detected_AndCustom_AndRedetectRefreshesThem()
    {
        var fixture = WithVsCodeAndNotepadPlusPlus();
        var defaults = fixture.Service.DefaultChoices();
        Assert.Equal(EditorService.NotSelectedName, defaults[0].Name);
        Assert.Equal(EditorSettings.CustomId, defaults[^1].Id);
        Assert.Equal(2, defaults.Count(c => c.Id is not null and not "custom"));
        Assert.Equal(EditorService.InheritName, fixture.Service.RepositoryChoices()[0].Name);

        fixture.Environment.ExistingFiles.Add(@"C:\Local\Programs\cursor\Cursor.exe");
        Assert.Equal(2, fixture.Service.Detected.Count);
        fixture.Service.Redetect();
        Assert.Equal(3, fixture.Service.Detected.Count);
    }
}
