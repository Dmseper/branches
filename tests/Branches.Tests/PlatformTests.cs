using System.Diagnostics;
using Avalonia.Input;
using Branches.App.Git;
using Branches.App.Ide;
using Branches.App.Models;
using Branches.App.Platform;
using Branches.App.Services;
using Branches.App.ViewModels;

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

    [Fact]
    public async Task SmartCheckout_CleansBothCaseDistinctFilesOnACaseSensitiveWorktree()
    {
        var root = TestGit.NewRoot("checkout-case-sensitive");
        try
        {
            var repo = TestGit.CreateRepository(root, "repo");
            var upper = Path.Combine(repo, "Icon");
            var lower = Path.Combine(repo, "icon");
            File.WriteAllText(upper, "upper base");
            Assert.SkipWhen(File.Exists(lower), "This test requires a case-sensitive filesystem.");
            File.WriteAllText(lower, "lower base");
            TestGit.Run(repo, "add", "--all");
            TestGit.Run(repo, "commit", "-m", "case-distinct files");
            File.WriteAllText(upper, "upper draft");
            File.WriteAllText(lower, "lower draft");
            OsPlatform.Override = OsPlatform.Kind.MacOS;

            await new GitService().CreateCheckoutShelfAsync(repo, "case-distinct files");

            Assert.Equal("upper base", File.ReadAllText(upper));
            Assert.Equal("lower base", File.ReadAllText(lower));
        }
        finally
        {
            OsPlatform.Override = null;
            TestGit.DeleteDirectory(root);
        }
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
    public void PathComparison_UsesTheDefaultLinuxAndWindowsPolicies()
    {
        OsPlatform.Override = OsPlatform.Kind.Linux;
        Assert.False(PathUtil.Comparer.Equals("/home/dev/Repo", "/home/dev/repo"));
        OsPlatform.Override = OsPlatform.Kind.Windows;
        Assert.True(PathUtil.Comparer.Equals(@"C:\Repo", @"c:\repo"));
    }

    [Fact]
    public async Task MacProjectDiscoveryAndSettingsKeepBothCaseDistinctRepositories()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Requires a Unix filesystem.");
        var root = TestGit.NewRoot("mac-case-sensitive-project");
        try
        {
            var upper = TestGit.CreateRepository(root, "Repo");
            Assert.SkipWhen(Directory.Exists(Path.Combine(root, "repo")), "Requires a case-sensitive filesystem.");
            var lower = TestGit.CreateRepository(root, "repo");
            TestGit.Run(upper, "branch", "-m", "upper");
            TestGit.Run(lower, "branch", "-m", "lower");
            OsPlatform.Override = OsPlatform.Kind.MacOS;

            var loader = new ProjectRepositoryLoader(new GitService());
            var settings = new AppSettings();
            var (paths, isProject) = await loader.ResolveMembersAsync(root, settings.ProjectExclusions);
            Assert.True(isProject);
            Assert.Equal([upper, lower], paths.Order(StringComparer.Ordinal).ToArray());
            var states = await loader.ReadStatesAsync(paths);
            Assert.Equal(["lower", "upper"], states.Select(entry => Assert.IsType<string>(entry.State?.CurrentBranch)).Order().ToArray());
            Assert.Equal("file.txt", PathUtil.RelativeWithin(upper, Path.Combine(upper, "file.txt")));
            Assert.Null(PathUtil.RelativeWithin(upper, Path.Combine(lower, "file.txt")));
            Assert.False(PathUtil.FileNameComparer(root).Equals("File.txt", "file.txt"));

            settings.ProjectExclusions[root] = new HashSet<string>(PathUtil.Comparer) { upper };
            settings.Favorites[upper] = ["upper"];
            settings.Favorites[lower] = ["lower"];
            settings.Editor.RepositoryIdes[upper] = "upper-editor";
            settings.Editor.RepositoryIdes[lower] = "lower-editor";
            var store = new JsonSettingsService(Path.Combine(root, "settings.json"));
            await store.SaveAsync(settings);
            var loaded = await store.LoadAsync();
            Assert.Equal("upper", Assert.Single(loaded.Favorites[upper]));
            Assert.Equal("lower", Assert.Single(loaded.Favorites[lower]));
            Assert.Equal("upper-editor", loaded.Editor.RepositoryIdes[upper]);
            Assert.Equal("lower-editor", loaded.Editor.RepositoryIdes[lower]);
            Assert.Equal(lower, Assert.Single((await loader.ResolveMembersAsync(root, loaded.ProjectExclusions)).Paths));
        }
        finally { TestGit.DeleteDirectory(root); }
    }

    [Fact]
    public void MacPathComparerChecksTheParentPolicyAtAVolumeBoundary()
    {
        var root = Path.GetPathRoot(Path.GetFullPath("."))!;
        var volumes = Path.Combine(root, "Volumes");
        var work = Path.Combine(volumes, "Work");
        var alternateWork = Path.Combine(volumes, "work");
        var mounted = true;
        var comparer = new MacPathComparer(directory =>
        {
            if (mounted && StringComparer.OrdinalIgnoreCase.Equals(directory, work)) return true;
            if (directory == volumes || directory == root) return false;
            return null;
        });

        var repo = Path.Combine(work, "Repo", "source");
        var alias = Path.Combine(alternateWork, "Repo", "source");
        var other = Path.Combine(alternateWork, "repo", "source");
        Assert.True(comparer.Equals(repo, alias));
        Assert.Equal(comparer.GetHashCode(repo), comparer.GetHashCode(alias));
        Assert.False(comparer.Equals(repo, other));
        mounted = false;
        Assert.False(comparer.Equals(other, repo));
        Assert.False(comparer.Equals(Path.Combine(work, "Missing", "Name"), Path.Combine(work, "Missing", "name")));
        Assert.True(comparer.Equals(Path.Combine(root, "Users", "Missing", "Name"), Path.Combine(root, "Users", "Missing", "name")));
    }

    [Fact]
    public void MacPathComparerKeepsSeparateSettingsBeforeAnExternalVolumeMounts()
    {
        var root = Path.GetPathRoot(Path.GetFullPath("."))!;
        var volumes = Path.Combine(root, "Volumes");
        var mounted = Path.Combine(volumes, "Work");
        bool? caseSensitive = null;
        var comparer = new MacPathComparer(directory => directory == mounted ? caseSensitive :
            directory == volumes || directory == root ? false : null);
        var upper = Path.Combine(mounted, "Repo");
        var lower = Path.Combine(mounted, "repo");

        var settings = new Dictionary<string, string>(comparer) { [upper] = "upper-editor", [lower] = "lower-editor" };
        Assert.Equal(2, settings.Count);
        Assert.Equal("upper-editor", settings[upper]);
        Assert.Equal("lower-editor", settings[lower]);

        caseSensitive = false;
        Assert.True(comparer.Equals(upper, lower));
        caseSensitive = null;
        Assert.True(comparer.Equals(upper, lower));
        caseSensitive = true;
        Assert.False(comparer.Equals(upper, lower));
    }

    [Fact]
    public void MacDefaultVolumeStillDeduplicatesAliases()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Requires a native macOS filesystem query.");
        var root = TestGit.NewRoot("mac-case-insensitive-project");
        try
        {
            var repo = TestGit.CreateRepository(root, "Repo");
            var alias = Path.Combine(root, "repo");
            Assert.SkipUnless(Directory.Exists(alias), "Requires a case-insensitive filesystem.");
            var idea = Directory.CreateDirectory(Path.Combine(root, ".idea"));
            File.WriteAllText(Path.Combine(idea.FullName, "vcs.xml"), """
                <project><mapping directory="$PROJECT_DIR$/repo" vcs="Git" /></project>
                """);

            Assert.Equal(repo, Assert.Single(ProjectDetector.FindRepositories(root)));
            Assert.True(PathUtil.Same(repo, alias));
            Assert.Equal("file.txt", PathUtil.RelativeWithin(repo, Path.Combine(alias, "file.txt")));
            Assert.True(PathUtil.FileNameComparer(repo).Equals("FILE.TXT", "file.txt"));
        }
        finally { TestGit.DeleteDirectory(root); }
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
    public void WindowsPathIdentity_MergesWslAliasesButPreservesLinuxCase()
    {
        OsPlatform.Override = OsPlatform.Kind.Windows;
        const string repo = @"\\wsl.localhost\Ubuntu\home\User\Repo";
        const string alias = "//WSL$/ubuntu/home/User/Repo/";
        const string other = @"\\wsl$\Ubuntu\home\User\repo";
        var paths = new HashSet<string>(PathUtil.Comparer) { repo, alias, other };

        Assert.Equal(2, paths.Count);
        Assert.Contains(alias, paths);
        Assert.Contains(other, paths);
        Assert.DoesNotContain(@"\\wsl$\Debian\home\User\Repo", paths);
    }

    [Fact]
    public void WindowsWslDescendants_UseExactLinuxPrefixes()
    {
        OsPlatform.Override = OsPlatform.Kind.Windows;
        const string root = @"\\wsl$\Ubuntu\home\User\Repo";

        Assert.Equal("Src/File.cs", PathUtil.RelativeWithin(root, @"\\wsl.localhost\ubuntu\home\User\Repo\Src\File.cs"));
        Assert.Equal("", PathUtil.RelativeWithin(root, @"\\wsl.localhost\Ubuntu\home\User\Repo"));
        Assert.Null(PathUtil.RelativeWithin(root, @"\\wsl.localhost\Ubuntu\home\User\repo\Src\File.cs"));
        Assert.Null(PathUtil.RelativeWithin(root, @"\\wsl$\Ubuntu\home\User\Repo2\File.cs"));
        Assert.Null(PathUtil.RelativeWithin(root, @"\\wsl$\Debian\home\User\Repo\File.cs"));
        Assert.False(PathUtil.FileNameComparer(root).Equals("File.cs", "file.cs"));
        Assert.True(PathUtil.FileNameComparer(@"C:\Repo").Equals("File.cs", "file.cs"));
    }

    [Fact]
    public void GitChangedFileTreesKeepCaseDistinctDirectoriesOnWindows()
    {
        OsPlatform.Override = OsPlatform.Kind.Windows;
        ChangedFile[] files = [new(ChangeKind.Added, "Src/one.txt"), new(ChangeKind.Added, "src/two.txt")];

        var root = Assert.Single(ChangedFilesTree.Build(files, "repo", flat: false));

        Assert.Equal(["Src", "src"], root.Children.Select(child => child.Title));
    }

    [Fact]
    public async Task WslProjectsCanRefreshWithoutNativeGit()
    {
        OsPlatform.Override = OsPlatform.Kind.Windows;
        var git = new FakeGitService { NativeGitAvailable = false };
        var model = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings()));
        var wsl = new RepositoryItemViewModel(@"\\wsl$\Ubuntu\home\user\Repo");
        var local = new RepositoryItemViewModel(FakeGitService.RepoPath);
        await model.InitializeAsync();
        model.Repositories.Add(wsl);
        model.Repositories.Add(local);

        await model.SelectRepositoryAsync(wsl);
        await model.RefreshAsync();

        Assert.False(model.HasError, model.ErrorDetails);
        Assert.Equal("main", model.CurrentBranchName);
        Assert.Contains($"state:{wsl.Path}", git.Calls);

        await model.SelectRepositoryAsync(local);
        await model.RefreshAsync();

        Assert.True(model.HasError);
        Assert.DoesNotContain($"state:{local.Path}", git.Calls);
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
