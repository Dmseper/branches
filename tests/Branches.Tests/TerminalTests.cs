using Avalonia.Layout;
using Branches.App.Models;
using Branches.App.Platform;
using Branches.App.Services;
using Branches.App.Terminal;
using Branches.App.ViewModels;

namespace Branches.Tests;

/// <summary>
/// Embedded terminal without processes: which shell and folder to launch, which shells are discovered, how the split
/// tree behaves, and what is persisted. These tests replace the OS and file system, so they do not run in parallel with similar tests.
/// </summary>
[Collection(nameof(PlatformCollection))]
public sealed class TerminalTests : IDisposable
{
    private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _environment = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _path = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _distros = [];
    private List<string> _etcShells = [];

    private static readonly TerminalProfile Pwsh = new("pwsh", TerminalProfileKind.Pwsh, @"C:\pwsh.exe", ["-NoLogo"]);
    private static readonly TerminalProfile Cmd = new("cmd", TerminalProfileKind.Cmd, @"C:\Windows\System32\cmd.exe", []);
    private static readonly TerminalProfile Ubuntu = TerminalProfile.ForWsl("Ubuntu");

    public TerminalTests()
    {
        OsPlatform.Override = OsPlatform.Kind.Windows;
        TerminalProfileDetector.FileExists = _files.Contains;
        TerminalProfileDetector.FindInPath = command => _path.GetValueOrDefault(command);
        TerminalProfileDetector.WslDistros = () => _distros;
        TerminalProfileDetector.GetEnvironment = name => _environment.GetValueOrDefault(name);
        TerminalProfileDetector.EtcShells = () => _etcShells;
        TerminalLaunchResolver.DirectoryExists = _directories.Contains;
    }

    public void Dispose()
    {
        OsPlatform.Override = null;
        TerminalProfileDetector.ResetHooks();
        TerminalLaunchResolver.ResetHooks();
    }

    // ---- Which shell and folder to launch ----

    /// <summary>A WSL repository opens with its distribution's shell in the Linux path, without setsid: the shell needs a terminal.</summary>
    [Fact]
    public void Resolve_WslRepository_OpensDistroShellInLinuxPath()
    {
        var folder = @"\\wsl.localhost\Ubuntu\home\me\repo";
        var profile = TerminalLaunchResolver.DefaultFor(folder, [Pwsh, Ubuntu], preferredId: "pwsh");
        var launch = TerminalLaunchResolver.Resolve(profile, folder);

        Assert.Equal("wsl:Ubuntu", profile.Id);
        Assert.Equal("wsl.exe", launch.Executable);
        Assert.Equal(["-d", "Ubuntu", "--cd", "/home/me/repo"], launch.Args);
        Assert.DoesNotContain("setsid", launch.Args);
        Assert.DoesNotContain("--exec", launch.Args);
        Assert.False(launch.FolderUnavailable);
    }

    /// <summary>
    /// wsl.exe parses the command line itself and does not recognize quoted options (it would launch '"-d"' as a command), so
    /// simple arguments remain unquoted; arguments with spaces and quotes follow CommandLineToArgvW rules.
    /// </summary>
    [Fact]
    public void WindowsArguments_QuoteOnlyWhatNeedsIt()
    {
        var launch = new TerminalLaunch(Ubuntu, "wsl.exe", ["-d", "Ubuntu", "--cd", "/home/me/my repo", "", "say \"hi\"", @"C:\dir with space\"], null, false);

        Assert.Equal(@"-d Ubuntu --cd ""/home/me/my repo"" """" ""say \""hi\"""" ""C:\dir with space\\""", launch.WindowsArguments);
    }

    /// <summary>A distribution missing from discovery (registry read failed) still opens using the name from the path.</summary>
    [Fact]
    public void DefaultFor_WslRepositoryOfUnknownDistro_CreatesProfileForIt()
    {
        var profile = TerminalLaunchResolver.DefaultFor(@"\\wsl$\Debian\srv\app", [Pwsh], null);

        Assert.True(profile.IsWsl);
        Assert.Equal("Debian", profile.Distro);
    }

    [Fact]
    public void DefaultFor_WindowsFolder_UsesPreferredProfileOrFirstNonWsl()
    {
        Assert.Equal("cmd", TerminalLaunchResolver.DefaultFor(@"C:\code\repo", [Ubuntu, Pwsh, Cmd], "cmd").Id);
        Assert.Equal("pwsh", TerminalLaunchResolver.DefaultFor(@"C:\code\repo", [Ubuntu, Pwsh, Cmd], "missing").Id);
    }

    [Fact]
    public void Resolve_WindowsProfileInWindowsFolder_StartsInThatFolder()
    {
        _directories.Add(@"C:\code\repo");
        var launch = TerminalLaunchResolver.Resolve(Pwsh, @"C:\code\repo");

        Assert.Equal(@"C:\pwsh.exe", launch.Executable);
        Assert.Equal(["-NoLogo"], launch.Args);
        Assert.Equal(@"C:\code\repo", launch.WorkingDirectory);
        Assert.False(launch.FolderUnavailable);
    }

    /// <summary>WSL shell for a Windows folder: wsl.exe translates the path to /mnt/c/… using the automount settings.</summary>
    [Fact]
    public void Resolve_WslProfileInWindowsFolder_PassesWindowsPathToCd()
    {
        _directories.Add(@"C:\code\repo");
        var launch = TerminalLaunchResolver.Resolve(Ubuntu, @"C:\code\repo");

        Assert.Equal(["-d", "Ubuntu", "--cd", @"C:\code\repo"], launch.Args);
        Assert.False(launch.FolderUnavailable);
    }

    [Fact]
    public void Resolve_WslProfileInOtherDistro_StartsAtHomeAndSaysSo()
    {
        var launch = TerminalLaunchResolver.Resolve(Ubuntu, @"\\wsl.localhost\Debian\home\me\repo");

        Assert.Equal(["-d", "Ubuntu", "--cd", "~"], launch.Args);
        Assert.True(launch.FolderUnavailable);
    }

    /// <summary>cmd cannot use a network folder as its current directory: it starts in the home folder and warns. PowerShell opens such folders.</summary>
    [Fact]
    public void Resolve_CmdInWslFolder_FallsBackToHome_PowerShellDoesNot()
    {
        var folder = @"\\wsl.localhost\Ubuntu\home\me\repo";

        var cmd = TerminalLaunchResolver.Resolve(Cmd, folder);
        var pwsh = TerminalLaunchResolver.Resolve(Pwsh, folder);

        Assert.True(cmd.FolderUnavailable);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), cmd.WorkingDirectory);
        Assert.False(pwsh.FolderUnavailable);
        Assert.Equal(folder, pwsh.WorkingDirectory);
    }

    [Fact]
    public void Resolve_MissingFolder_StartsAtHomeAndSaysSo()
    {
        var launch = TerminalLaunchResolver.Resolve(Pwsh, @"C:\deleted\repo");

        Assert.True(launch.FolderUnavailable);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), launch.WorkingDirectory);
    }

    // ---- Discovered shells ----

    [Fact]
    public void Detect_Windows_FindsShellsInPreferenceOrderWithWslDistros()
    {
        var programFiles = TestPaths.P(@"C:\Program Files");
        var windows = TestPaths.P(@"C:\Windows");
        var gitRoot = TestPaths.P(@"D:\Tools\Git");
        var pwsh = Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe");
        var bash = Path.Combine(gitRoot, "bin", "bash.exe");
        _environment["ProgramFiles"] = programFiles;
        _environment["SystemRoot"] = windows;
        _environment["ComSpec"] = Path.Combine(windows, "System32", "cmd.exe");
        _files.Add(pwsh);
        _files.Add(Path.Combine(windows, "System32", "WindowsPowerShell", "v1.0", "powershell.exe"));
        _path["git.exe"] = Path.Combine(gitRoot, "cmd", "git.exe");
        _files.Add(bash);
        _distros = ["Ubuntu", "Debian"];

        var profiles = TerminalProfileDetector.Detect();

        Assert.Equal(["pwsh", "powershell", "cmd", "gitbash", "wsl:Ubuntu", "wsl:Debian"], profiles.Select(p => p.Id));
        Assert.Equal(pwsh, profiles[0].Executable);
        Assert.Equal(bash, profiles[3].Executable);
        Assert.Equal(["-d", "Debian"], profiles[5].Args);
    }

    /// <summary>Without PowerShell 7 and Git, only the built-in Windows shells remain.</summary>
    [Fact]
    public void Detect_WindowsWithoutExtras_KeepsBuiltInShells()
    {
        var windows = TestPaths.P(@"C:\Windows");
        _environment["SystemRoot"] = windows;
        _files.Add(Path.Combine(windows, "System32", "WindowsPowerShell", "v1.0", "powershell.exe"));

        Assert.Equal(["powershell", "cmd"], TerminalProfileDetector.Detect().Select(p => p.Id));
    }

    [Fact]
    public void Detect_Linux_PrefersShellVariableAndSkipsDuplicateNames()
    {
        OsPlatform.Override = OsPlatform.Kind.Linux;
        _environment["SHELL"] = "/usr/bin/zsh";
        _etcShells = ["# /etc/shells", "/bin/sh", "/bin/bash", "/usr/bin/bash", "/usr/bin/zsh", "/bin/missing"];
        _files.UnionWith(["/bin/sh", "/bin/bash", "/usr/bin/bash", "/usr/bin/zsh"]);

        var profiles = TerminalProfileDetector.Detect();

        Assert.Equal(["shell:/usr/bin/zsh", "shell:/bin/sh", "shell:/bin/bash"], profiles.Select(p => p.Id));
        Assert.Equal(["-l"], profiles[0].Args);
        Assert.Equal("zsh", profiles[0].DisplayName);
    }

    // ---- Tabs and splits ----

    private TerminalPanelViewModel Panel(List<TerminalSettings> saved, string? folder = @"C:\code\repo")
    {
        _directories.Add(@"C:\code\repo");
        return new TerminalPanelViewModel(() => folder, s => saved.Add(s), () => [Pwsh, Cmd, Ubuntu]);
    }

    [Fact]
    public void Show_WithoutSavedTabs_OpensOneTabInCurrentRepository()
    {
        var panel = Panel([]);
        panel.Load(new TerminalSettings());

        panel.Toggle();

        var tab = Assert.Single(panel.Tabs);
        Assert.Same(tab, panel.SelectedTab);
        Assert.Equal(@"C:\code\repo", tab.ActivePane.Folder);
        Assert.Equal("pwsh", tab.ActivePane.Profile.Id);
    }

    /// <summary>
    /// A split in the same direction gains a child (sharing space with the original terminal); a split in the other direction is nested.
    /// The new terminal opens with the same shell in the same folder and becomes active.
    /// </summary>
    [Fact]
    public void Split_SameDirectionExtends_OtherDirectionNests()
    {
        var panel = Panel([]);
        var first = panel.NewTab(Ubuntu, @"\\wsl.localhost\Ubuntu\home\me");
        var tab = panel.SelectedTab!;

        var second = panel.Split(Orientation.Horizontal)!;
        var third = panel.Split(Orientation.Horizontal)!;
        var root = Assert.IsType<TerminalSplitNode>(tab.Root);
        Assert.Equal([first, second, third], root.Children);
        Assert.Equal([0.5, 0.25, 0.25], root.Ratios);
        Assert.Same(third, tab.ActivePane);
        Assert.Equal(Ubuntu, third.Profile);
        Assert.Equal(first.Folder, third.Folder);

        var below = panel.Split(Orientation.Vertical)!;
        var nested = Assert.IsType<TerminalSplitNode>(root.Children[2]);
        Assert.Equal(Orientation.Vertical, nested.Orientation);
        Assert.Equal([third, below], nested.Children);
        Assert.Equal([first, second, third, below], tab.Panes);
    }

    /// <summary>Closing a terminal collapses a single-child split and moves focus to its neighbor.</summary>
    [Fact]
    public void ClosePane_CollapsesSingleChildSplitsAndMovesFocusToNeighbour()
    {
        var panel = Panel([]);
        var first = panel.NewTab();
        var tab = panel.SelectedTab!;
        var right = panel.Split(Orientation.Horizontal)!;
        var below = panel.Split(Orientation.Vertical)!;
        var closed = new List<TerminalPaneViewModel>();
        below.Closed += () => closed.Add(below);

        panel.ClosePane(below);

        Assert.Equal([below], closed);
        var root = Assert.IsType<TerminalSplitNode>(tab.Root);
        Assert.Equal([first, right], root.Children);
        Assert.Same(root, right.Parent);
        Assert.Same(right, tab.ActivePane);
        Assert.Equal(1, root.Ratios.Sum(), 6);

        panel.ClosePane(right);
        Assert.Same(first, tab.Root);
        Assert.Null(first.Parent);
        Assert.False(tab.HasSplits);
    }

    /// <summary>Closing the last terminal closes its tab; closing the last tab hides the panel, as in IDEA.</summary>
    [Fact]
    public void ClosingLastPaneOfLastTab_ClosesTabAndHidesPanel()
    {
        var panel = Panel([]);
        var first = panel.NewTab();
        var second = panel.NewTab(Cmd);

        panel.ClosePane(second);
        Assert.Same(panel.Tabs[0], panel.SelectedTab);
        Assert.True(panel.IsVisible);

        panel.ClosePane(first);
        Assert.Empty(panel.Tabs);
        Assert.False(panel.IsVisible);
    }

    /// <summary>Exit code 0 closes the terminal (like exit in IDEA); an error leaves it open with a message and restart button.</summary>
    [Fact]
    public void ProcessExit_ZeroClosesPane_ErrorKeepsItWithCode()
    {
        var panel = Panel([]);
        var first = panel.NewTab();
        var second = panel.Split(Orientation.Horizontal)!;

        second.ReportExited(2);
        Assert.Equal(2, second.ExitCode);
        Assert.True(second.HasExited);
        Assert.Contains(second, panel.SelectedTab!.Panes);

        var restarted = 0;
        second.RestartRequested += () => restarted++;
        second.Restart();
        Assert.Equal(1, restarted);
        Assert.False(second.HasExited);

        first.ReportExited(0);
        Assert.Equal([second], panel.SelectedTab!.Panes);
    }

    [Fact]
    public void FocusNextPane_CyclesThroughPanes()
    {
        var panel = Panel([]);
        var first = panel.NewTab();
        var second = panel.Split(Orientation.Horizontal)!;

        panel.FocusNextPane();
        Assert.Same(first, panel.SelectedTab!.ActivePane);
        panel.FocusNextPane();
        Assert.Same(second, panel.SelectedTab!.ActivePane);
    }

    // ---- Saving and restoring ----

    /// <summary>The layout is saved as a tree with profiles, folders and proportions; restoring recreates the same tree.</summary>
    [Fact]
    public void Layout_SurvivesSaveAndRestore()
    {
        var saved = new List<TerminalSettings>();
        var panel = Panel(saved);
        panel.NewTab(Ubuntu, @"\\wsl.localhost\Ubuntu\home\me");
        panel.Split(Orientation.Vertical, Cmd);
        panel.NewTab();
        panel.SelectedTab = panel.Tabs[0];

        var state = saved[^1];
        Assert.True(state.Visible);
        Assert.Equal(0, state.SelectedTab);
        Assert.Equal(2, state.Tabs.Count);
        var split = state.Tabs[0].Root;
        Assert.False(split.Horizontal);
        Assert.Equal(["wsl:Ubuntu", "cmd"], split.Children.Select(c => c.ProfileId));

        var restored = Panel([]);
        restored.Load(state);
        Assert.True(restored.IsVisible);
        Assert.Equal(2, restored.Tabs.Count);
        var root = Assert.IsType<TerminalSplitNode>(restored.Tabs[0].Root);
        Assert.Equal(Orientation.Vertical, root.Orientation);
        Assert.Equal([Ubuntu, Cmd], restored.Tabs[0].Panes.Select(p => p.Profile));
        Assert.Equal(@"\\wsl.localhost\Ubuntu\home\me", restored.Tabs[0].Panes[1].Folder);
        Assert.Same(restored.Tabs[0], restored.SelectedTab);
    }

    /// <summary>A hidden panel does not launch shells or overwrite saved tabs until opened.</summary>
    [Fact]
    public void HiddenPanel_DoesNotRestoreTabsOrOverwriteThem()
    {
        var saved = new List<TerminalSettings>();
        var panel = Panel(saved);
        var settings = new TerminalSettings
        {
            Visible = false,
            Tabs = [new TerminalTabState { Root = new TerminalNodeState { ProfileId = "cmd", Folder = @"C:\code\repo" } }]
        };

        panel.Load(settings);
        panel.Height = 400;

        Assert.Empty(panel.Tabs);
        Assert.Single(saved[^1].Tabs);
        Assert.Equal(400, saved[^1].Height);
    }

    /// <summary>A profile that no longer exists (the distribution was removed) is replaced with one suitable for the folder.</summary>
    [Fact]
    public void Restore_UnknownProfile_FallsBackToDefaultForFolder()
    {
        var panel = Panel([]);
        panel.Load(new TerminalSettings
        {
            Visible = true,
            Tabs = [new TerminalTabState { Root = new TerminalNodeState { ProfileId = "wsl:Removed", Folder = @"C:\code\repo" } }]
        });

        Assert.Equal("pwsh", panel.Tabs[0].ActivePane.Profile.Id);
    }

    [Fact]
    public void Restore_RemovedDistribution_UsesDefaultShellAtHome()
    {
        var panel = Panel([]);
        panel.Load(new TerminalSettings
        {
            Visible = true,
            Tabs = [new TerminalTabState { Root = new TerminalNodeState
            {
                ProfileId = "wsl:Removed", Folder = @"\\wsl.localhost\Removed\home\user\repo"
            } }]
        });

        var pane = Assert.Single(panel.Tabs).ActivePane;
        Assert.Equal(Pwsh, pane.Profile);
        Assert.Null(pane.Folder);
    }

    [Fact]
    public void KeyBindings_TerminalCommandsHaveIdeaLikeDefaults()
    {
        var map = new KeyBindingMap();

        Assert.Equal("Alt+F12", map.Describe(KeyCommand.ToggleTerminal));
        Assert.True(KeyCommand.IsTerminalCommand(KeyCommand.SplitTerminalDown));
        Assert.False(KeyCommand.IsTerminalCommand(KeyCommand.Find));
        Assert.Empty(map.Problems);
    }
}
