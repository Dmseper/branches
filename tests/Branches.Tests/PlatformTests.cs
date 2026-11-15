using System.Diagnostics;
using Avalonia.Input;
using Branches.App.Git;
using Branches.App.Ide;
using Branches.App.Models;
using Branches.App.Platform;
using Branches.App.Services;

namespace Branches.Tests;

/// <summary>Tests that replace the OS: the override is process-wide, so they do not run in parallel with other tests.</summary>
[CollectionDefinition(nameof(PlatformCollection), DisableParallelization = true)]
public sealed class PlatformCollection;

/// <summary>macOS and Linux behavior tested on any OS by overriding <see cref="OsPlatform.Override"/>.</summary>
[Collection(nameof(PlatformCollection))]
public sealed class PlatformTests : IDisposable
{
    private readonly List<ProcessStartInfo> _started = [];
    private readonly HashSet<string> _commands = [];

    public PlatformTests()
    {
        ShellLauncher.Start = _started.Add;
        ShellLauncher.CommandExists = _commands.Contains;
    }

    public void Dispose()
    {
        OsPlatform.Override = null;
        ShellLauncher.ResetHooks();
    }

    private void AssertStarted(int index, string program, params string[] arguments)
    {
        Assert.Equal(program, _started[index].FileName);
        Assert.Equal(arguments, _started[index].ArgumentList);
    }

    [Fact]
    public void PathComparison_IsCaseSensitiveOnlyOnLinux()
    {
        OsPlatform.Override = OsPlatform.Kind.Linux;
        Assert.False(PathUtil.Comparer.Equals("/home/dev/Repo", "/home/dev/repo"));
        OsPlatform.Override = OsPlatform.Kind.MacOS;
        Assert.True(PathUtil.Comparer.Equals("/Users/dev/Repo", "/Users/dev/repo"));
        OsPlatform.Override = OsPlatform.Kind.Windows;
        Assert.True(PathUtil.Comparer.Equals(@"C:\Repo", @"c:\repo"));
    }

    [Fact]
    public void WslPaths_AreRecognisedOnlyOnWindows()
    {
        OsPlatform.Override = OsPlatform.Kind.Linux;
        Assert.False(RepositoryLocation.Parse(@"\\wsl.localhost\Ubuntu\home\dev").IsWsl);
        OsPlatform.Override = OsPlatform.Kind.Windows;
        Assert.True(RepositoryLocation.Parse(@"\\wsl.localhost\Ubuntu\home\dev").IsWsl);
    }

    [Fact]
    public void Folder_Terminal_AndTextEditor_UseTheMacTools()
    {
        OsPlatform.Override = OsPlatform.Kind.MacOS;
        var folder = Path.GetTempPath();

        ShellLauncher.OpenFolder(folder);
        ShellLauncher.OpenInTerminal(folder);
        ShellLauncher.OpenTextFile("/Users/dev/settings.json");

        AssertStarted(0, "open", folder);
        AssertStarted(1, "open", "-a", "Terminal", folder);
        AssertStarted(2, "open", "-t", "/Users/dev/settings.json");
        Assert.All(_started, s => Assert.False(s.UseShellExecute));
    }

    [Fact]
    public void Linux_PicksAnInstalledTerminalAndEditor_OrExplainsWhatIsMissing()
    {
        OsPlatform.Override = OsPlatform.Kind.Linux;
        var folder = Path.GetTempPath();
        Environment.SetEnvironmentVariable("TERMINAL", null);

        Assert.Throws<InvalidOperationException>(() => ShellLauncher.OpenInTerminal(folder));
        Assert.Throws<InvalidOperationException>(() => ShellLauncher.OpenTextFile("/home/dev/a.json"));

        _commands.UnionWith(["konsole", "kate"]);
        ShellLauncher.OpenInTerminal(folder);
        ShellLauncher.OpenTextFile("/home/dev/a.json");
        ShellLauncher.OpenFolder(folder);

        AssertStarted(0, "konsole", "--workdir", folder);
        AssertStarted(1, "kate", "/home/dev/a.json");
        Assert.Equal("xdg-open", _started[2].FileName);
    }

    [Fact]
    public void Mac_FindsJetBrainsAppsToolboxScripts_AndVsCodeCommand()
    {
        OsPlatform.Override = OsPlatform.Kind.MacOS;
        var env = new FakeIdeEnvironment();
        env.Variables["HOME"] = "/Users/dev";
        var idea = Path.Combine("/Applications", "IntelliJ IDEA.app");
        var code = Path.Combine("/Applications", "Visual Studio Code.app");
        env.Directory["/Applications"] = [idea, code];
        env.ExistingFiles.Add(Path.Combine(idea, "Contents", "MacOS", "idea"));
        env.ExistingFiles.Add(Path.Combine(code, "Contents", "Resources", "app", "bin", "code"));
        var scripts = Path.Combine("/Users/dev", "Library", "Application Support", "JetBrains", "Toolbox", "scripts");
        env.Directory[scripts] = [Path.Combine(scripts, "rider"), Path.Combine(scripts, "notes.txt")];

        var found = new IdeDetector(env).Detect();

        Assert.Contains(found, i => i is { Id: "jetbrains:idea", Kind: IdeKind.JetBrains } && i.Executable.EndsWith("idea"));
        Assert.Contains(found, i => i is { Id: "jetbrains:rider" } && i.Executable == Path.Combine(scripts, "rider"));
        Assert.Contains(found, i => i is { Id: "vscode", Kind: IdeKind.VsCode } && i.Executable.EndsWith("code"));
        Assert.DoesNotContain(found, i => i.Kind is IdeKind.VisualStudio or IdeKind.NotepadPlusPlus);
    }

    [Fact]
    public void Linux_FindsSnapsTarballsToolbox_AndPackagedVsCode()
    {
        OsPlatform.Override = OsPlatform.Kind.Linux;
        var env = new FakeIdeEnvironment();
        env.Variables["HOME"] = "/home/dev";
        env.ExistingFiles.Add(Path.Combine("/snap/bin", "pycharm-community"));
        var opt = Path.Combine("/opt", "goland-2026.1");
        env.Directory["/opt"] = [opt];
        env.ExistingFiles.Add(Path.Combine(opt, "bin", "goland.sh"));
        var scripts = Path.Combine("/home/dev", ".local", "share", "JetBrains", "Toolbox", "scripts");
        env.Directory[scripts] = [Path.Combine(scripts, "idea")];
        env.ExistingFiles.Add("/usr/bin/code");

        var found = new IdeDetector(env).Detect();

        Assert.Contains(found, i => i.Id == "jetbrains:pycharm");
        Assert.Contains(found, i => i.Id == "jetbrains:goland" && i.Executable.EndsWith("goland.sh"));
        Assert.Contains(found, i => i.Id == "jetbrains:idea");
        Assert.Contains(found, i => i is { Id: "vscode", Executable: "/usr/bin/code" });
    }

    [Fact]
    public void Mac_AppBundleIsStartedThroughOpen()
    {
        OsPlatform.Override = OsPlatform.Kind.MacOS;
        var starter = new RecordingStarter();
        new IdeLauncher(starter).Launch(new IdeCommand("/Applications/Sublime Text.app", ["/repo/a.txt"]));
        Assert.Equal("open", starter.Started[0].Executable);
        Assert.Equal(["-na", "/Applications/Sublime Text.app", "--args", "/repo/a.txt"], starter.Started[0].Arguments);
    }

    [Fact]
    public void Mac_ShortcutsUseCommand_AndAreShownWithSymbols()
    {
        OsPlatform.Override = OsPlatform.Kind.MacOS;
        Assert.Equal("Meta+Shift+K", KeyCommand.All.Single(c => c.Id == KeyCommand.Push).Default);
        Assert.Equal("⇧⌘K", KeyBindingMap.Pretty("Meta+Shift+K"));
        Assert.Equal("⌘,", KeyBindingMap.Pretty("Meta+OemComma"));
        Assert.Equal(KeyModifiers.Meta, OsPlatform.CommandModifier);
        var map = new KeyBindingMap();
        Assert.Equal("⇧⌘K", map.Describe(KeyCommand.Push));
        Assert.Empty(map.Problems);

        OsPlatform.Override = OsPlatform.Kind.Linux;
        Assert.Equal("Ctrl+Shift+K", KeyCommand.All.Single(c => c.Id == KeyCommand.Push).Default);
    }

    [Fact]
    public void Mac_GitIsSearchedInHomebrewToo_AndTheXcodeStubIsRecognised()
    {
        Assert.Equal("/usr/bin:/bin:/opt/homebrew/bin:/usr/local/bin", NativeGitRunner.ExtendPath("/usr/bin:/bin", ["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin"]));
        Assert.True(NativeGitRunner.IsXcodeStub(new GitResult(false, "", "xcrun: error: invalid active developer path (/Library/Developer/CommandLineTools)", 1)));
        Assert.False(NativeGitRunner.IsXcodeStub(new GitResult(true, "git version 2.50.0", "", 0)));

        OsPlatform.Override = OsPlatform.Kind.MacOS;
        Assert.Contains("brew install git", NativeGitRunner.NotFoundMessage());
        OsPlatform.Override = OsPlatform.Kind.Linux;
        Assert.Contains("apt install git", NativeGitRunner.NotFoundMessage());
    }

    [Fact]
    public void Canonical_ResolvesSymlinkedFolders()
    {
        if (OperatingSystem.IsWindows()) return; // Directory symlinks require privileges on Windows; tested on Linux and macOS.
        var root = Directory.CreateTempSubdirectory("branches-link").FullName;
        try
        {
            var real = Directory.CreateDirectory(Path.Combine(root, "real")).FullName;
            Directory.CreateDirectory(Path.Combine(real, "repo"));
            var link = Path.Combine(root, "link");
            Directory.CreateSymbolicLink(link, real);

            Assert.Equal(Path.Combine(PathUtil.Canonical(real), "repo"), PathUtil.Canonical(Path.Combine(link, "repo")));
            Assert.True(PathUtil.SameLocation(Path.Combine(link, "repo"), Path.Combine(real, "repo")));

            // The link target may also traverse a symlink in a parent directory.
            var nested = Path.Combine(root, "nested");
            Directory.CreateSymbolicLink(nested, Path.Combine(link, "repo"));
            Assert.Equal(PathUtil.Canonical(Path.Combine(real, "repo")), PathUtil.Canonical(nested));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
