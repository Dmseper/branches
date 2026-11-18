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
        File.WriteAllText(Path.Combine(repo, ".gitignore"), "build/\n*.tmp\n");
        File.WriteAllText(Path.Combine(repo, "new.txt"), "new");
        File.WriteAllText(Path.Combine(repo, "scratch.tmp"), "hidden");
        var service = new ProjectFilesService();
        var entries = await service.GetChildrenAsync(repo, "", false);
        Assert.Contains(entries, e => e.RelativePath == "empty" && e.IsDirectory);
        Assert.Contains(entries, e => e.RelativePath == "new.txt");
        Assert.DoesNotContain(entries, e => e.RelativePath is ".git" or "build" or "scratch.tmp");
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
    public async Task DirectorySymlinksAreVisibleButNeverSearched()
    {
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(_root);
        Directory.CreateSymbolicLink(Path.Combine(_root, "loop"), _root);
        var service = new ProjectFilesService();
        Assert.Contains(await service.GetChildrenAsync(_root, "", false), e => e.IsDirectory && e.IsLink);
        await foreach (var item in service.SearchAsync(_root, "anything", false)) Assert.Null(item.Entry);
    }
}
