using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class ProjectFilesServiceTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("project-files");
    public void Dispose() => TestGit.DeleteDirectory(_root);

    [Fact]
    public async Task ChildrenIncludeEmptyDirectoriesAndUntrackedFiles_ButHideGitAndIgnored()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        Directory.CreateDirectory(Path.Combine(repo, "empty"));
        Directory.CreateDirectory(Path.Combine(repo, "build"));
        File.WriteAllText(Path.Combine(repo, "build", "generated.txt"), "generated");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), "build/\n*.tmp\n.env*\n!.env.example\n");
        Directory.CreateDirectory(Path.Combine(repo, ".env.cache"));
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        File.WriteAllText(Path.Combine(repo, "src", ".env.local"), "MODE=local");
        File.WriteAllText(Path.Combine(repo, ".env.example"), "MODE=");
        File.WriteAllText(Path.Combine(repo, ".environment"), "hidden");
        File.WriteAllText(Path.Combine(repo, "new.txt"), "new");
        File.WriteAllText(Path.Combine(repo, "scratch.tmp"), "hidden");
        var service = new ProjectFilesService();
        var entries = await service.GetChildrenAsync(repo, "", false);
        Assert.Contains(entries, e => e.RelativePath == "empty" && e.IsDirectory);
        Assert.Contains(entries, e => e.RelativePath == "new.txt");
        Assert.DoesNotContain(entries, e => e.RelativePath is ".git" or "build" or "scratch.tmp" or ".env.cache" or ".environment");
        var matches = new List<string>();
        await foreach (var item in service.SearchAsync(repo, ".env", false))
            matches.Add(Assert.IsType<ProjectFileEntry>(item.Entry).RelativePath);
        Assert.Equal([".env.example", "src/.env.local"], matches);
        var all = await service.GetChildrenAsync(repo, "", true);
        Assert.Contains(all, e => e.RelativePath == "build");
        Assert.DoesNotContain(all, e => e.RelativePath == ".git");
    }

    [Fact]
    public async Task TrackedDescendantsSurviveIgnoredParent_AndNestedRepositoryHasItsOwnRules()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        Directory.CreateDirectory(Path.Combine(repo, "output"));
        File.WriteAllText(Path.Combine(repo, "output", "keep.txt"), "tracked");
        TestGit.Run(repo, "add", "output/keep.txt");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), "output/\n*.tmp\n");
        File.WriteAllText(Path.Combine(repo, "output", "drop.txt"), "ignored");
        var nested = TestGit.CreateRepository(repo, "nested");
        File.WriteAllText(Path.Combine(nested, "own.tmp"), "visible");
        var service = new ProjectFilesService();
        Assert.Contains(await service.GetChildrenAsync(repo, "", false), e => e.RelativePath == "output");
        Assert.Equal(["output/keep.txt"], (await service.GetChildrenAsync(repo, "output", false)).Select(e => e.RelativePath));
        Assert.Contains(await service.GetChildrenAsync(repo, "nested", false), e => e.RelativePath == "nested/own.tmp");
    }

    [Fact]
    public async Task CancelingOneListingDoesNotCancelTheSharedTrackedFilesRead()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), "*.tmp\n");
        File.WriteAllText(Path.Combine(repo, "hidden.tmp"), "ignored");
        var runner = new PausedTrackedFiles();
        var files = new ProjectFilesService(_ => runner);
        using var cancel = new CancellationTokenSource();
        var canceled = files.GetChildrenAsync(repo, "", false, cancel.Token);
        await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var wanted = files.GetChildrenAsync(repo, "", false);
        try
        {
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { runner.Release.TrySetResult(); }

        var entries = await wanted.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(entries, file => file.RelativePath == "file.txt");
        Assert.DoesNotContain(entries, file => file.RelativePath == "hidden.tmp");
        Assert.Equal(1, runner.CallCount);

        files.Invalidate();
        await files.GetChildrenAsync(repo, "", false);
        Assert.Equal(2, runner.CallCount);
    }

    [Fact]
    public async Task SearchMatchesOnlyFilename_CaseInsensitively_AndIncludesNewlineNames()
    {
        Directory.CreateDirectory(Path.Combine(_root, "needle-folder"));
        File.WriteAllText(Path.Combine(_root, "needle-folder", "other.txt"), "needle");
        File.WriteAllText(Path.Combine(_root, "Needle.cs"), "text");
        if (!OperatingSystem.IsWindows()) File.WriteAllText(Path.Combine(_root, "needle\nname.txt"), "text");
        var service = new ProjectFilesService();
        var results = new List<string>();
        await foreach (var item in service.SearchAsync(_root, "NEEDLE", false))
            if (item.Entry is { } entry) results.Add(entry.RelativePath);
        Assert.Contains("Needle.cs", results);
        Assert.DoesNotContain("needle-folder/other.txt", results);
        if (!OperatingSystem.IsWindows()) Assert.Contains("needle\nname.txt", results);
    }

    [Fact]
    public async Task WorkingTextHasBoundedReads_AndDetectsBinaryAndEmptyFiles()
    {
        Directory.CreateDirectory(_root);
        var service = new ProjectFilesService();
        File.WriteAllText(Path.Combine(_root, "a.txt"), "one\r\ntwo\n");
        Assert.Equal(["one", "two"], (await service.ReadTextAsync(_root, "a.txt")).Lines);
        File.WriteAllBytes(Path.Combine(_root, "binary.dat"), [1, 0, 2]);
        Assert.True((await service.ReadTextAsync(_root, "binary.dat")).IsBinary);
        File.WriteAllText(Path.Combine(_root, "empty.txt"), "");
        Assert.Empty((await service.ReadTextAsync(_root, "empty.txt")).Lines);
        File.WriteAllText(Path.Combine(_root, "large.txt"), new string('x', 3_000_001));
        Assert.True((await service.ReadTextAsync(_root, "large.txt")).IsTooLarge);
        await Assert.ThrowsAnyAsync<IOException>(() => service.ReadTextAsync(_root, "missing.txt"));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ReadTextAsync(_root, "../outside.txt"));
    }

    [Fact]
    public async Task EveryDirectoryListsFoldersFirstAndSortsNamesIgnoringCase()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Zfolder"));
        Directory.CreateDirectory(Path.Combine(_root, "afolder"));
        foreach (var file in new[] { "z.txt", "Alpha.txt", "beta.txt" }) File.WriteAllText(Path.Combine(_root, file), "text");
        var entries = await new ProjectFilesService().GetChildrenAsync(_root, "", false);
        Assert.Equal(["afolder", "Zfolder", "Alpha.txt", "beta.txt", "z.txt"], entries.Select(e => e.Name));
    }

    [Fact]
    public async Task FolderCopyAndMoveIncludeHiddenFilesAndEmptyDirectoriesWithoutReplacingAnything()
    {
        Directory.CreateDirectory(Path.Combine(_root, "original", "empty"));
        File.WriteAllText(Path.Combine(_root, "original", ".env"), "test");
        await new ProjectFileOperation(_root, ProjectFileAction.Copy, new("original", true), "copy").ExecuteAsync();
        Assert.True(Directory.Exists(Path.Combine(_root, "copy", "empty")));
        Assert.Equal("test", File.ReadAllText(Path.Combine(_root, "copy", ".env")));
        await new ProjectFileOperation(_root, ProjectFileAction.Move, new("copy", true), "renamed").ExecuteAsync();
        Assert.False(Directory.Exists(Path.Combine(_root, "copy")));
        var target = Path.Combine(_root, "renamed", ".env");
        File.WriteAllText(target, "keep");
        foreach (var action in new[] { ProjectFileAction.Copy, ProjectFileAction.Move, ProjectFileAction.NewFile })
            await Assert.ThrowsAsync<IOException>(() => new ProjectFileOperation(_root, action,
                new("original/.env", false), "renamed/.env").ExecuteAsync());
        Assert.Equal("keep", File.ReadAllText(target));
        Assert.Equal("test", File.ReadAllText(Path.Combine(_root, "original", ".env")));
    }

    [Fact]
    public async Task ProjectEditsProtectRootsNestedRepositoriesAndLinkTargets()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        foreach (var path in new[] { "", "../outside", ".git/new", "src/../new", "src/.git" })
            await Assert.ThrowsAsync<IOException>(() => new ProjectFileOperation(repo, ProjectFileAction.NewFile, null, path).ExecuteAsync());
        foreach (var action in new[] { ProjectFileAction.Move, ProjectFileAction.Copy })
        {
            await Assert.ThrowsAsync<IOException>(() => new ProjectFileOperation(repo, action, new("src", true), "src/sub").ExecuteAsync());
            await Assert.ThrowsAsync<IOException>(() => new ProjectFileOperation(_root, action, new("repo", true), "other").ExecuteAsync());
            await Assert.ThrowsAsync<IOException>(() => new ProjectFileOperation(repo, action, new("", true), "other").ExecuteAsync());
        }
        Assert.True(File.Exists(Path.Combine(repo, ".git", "HEAD")));
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateSymbolicLink(Path.Combine(repo, "src", "link"), _root);
        await Assert.ThrowsAsync<IOException>(() => new ProjectFileOperation(repo, ProjectFileAction.NewFolder, null, "src/link/outside").ExecuteAsync());
        await Assert.ThrowsAsync<IOException>(() => new ProjectFileOperation(repo, ProjectFileAction.Copy, new("src", true), "copy").ExecuteAsync());
        Assert.False(Directory.Exists(Path.Combine(_root, "outside")));
        Assert.False(Directory.Exists(Path.Combine(repo, "copy")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(repo, ".branches-copy-*"));
    }

    [Fact]
    public async Task DirectorySymlinksAreVisibleButNeverSearched()
    {
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(_root);
        Directory.CreateSymbolicLink(Path.Combine(_root, "loop"), _root);
        var service = new ProjectFilesService();
        Assert.Contains(await service.GetChildrenAsync(_root, "", false), e => e.IsDirectory && e.IsLink);
        await foreach (var item in service.SearchAsync(_root, "anything", false)) Assert.Null(item.Entry);
    }

    private sealed class PausedTrackedFiles : IGitRunner
    {
        private readonly NativeGitRunner _git = new();
        private int _calls;
        public int CallCount => Volatile.Read(ref _calls);
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<GitResult> RunAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken cancellationToken, int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null)
        {
            if (args[0] == "ls-files")
            {
                Interlocked.Increment(ref _calls);
                Started.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return await _git.RunAsync(workingDirectory, args, timeout, cancellationToken, outputLimit, indexFile, outputLines);
        }

        public Task<GitResult> RunWithInputAsync(string workingDirectory, IReadOnlyList<string> args, string input, TimeSpan timeout,
            CancellationToken cancellationToken, int? outputLimit = null, string? indexFile = null) =>
            _git.RunWithInputAsync(workingDirectory, args, input, timeout, cancellationToken, outputLimit, indexFile);

        public Task<BinaryGitResult> RunBinaryAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken cancellationToken, int outputLimit, string? indexFile = null) => throw new NotSupportedException();
    }
}
