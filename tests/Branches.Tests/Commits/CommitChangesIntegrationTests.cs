using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

public sealed class CommitChangesIntegrationTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("Branches.Changes.Tests");
    private readonly GitService _git = new();

    private static string Head(string repo, string rev = "HEAD") => TestGit.TryRun(repo, "rev-parse", rev).Stdout.Trim();

    private string NewRepo(string name = "repo")
    {
        var repo = Path.Combine(_root, name);
        Directory.CreateDirectory(repo);
        TestGit.Run(repo, "init", "-b", "main");
        TestGit.Run(repo, "config", "user.email", "t@example.invalid");
        TestGit.Run(repo, "config", "user.name", "T");
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        return repo;
    }

    private static void CommitFiles(string repo, string message, params (string Path, string Content)[] files)
    {
        foreach (var (path, content) in files)
        {
            var full = Path.Combine(repo, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }
        TestGit.Run(repo, "add", "-A");
        TestGit.Run(repo, "commit", "-m", message);
    }

    [Fact]
    public async Task Details_HaveMessageAuthorDatesAndChangedFiles()
    {
        var repo = NewRepo();
        CommitFiles(repo, "first", ("a.txt", "1"), ("src/b.cs", "b"));
        CommitFiles(repo, "second: заголовок\n\nТело сообщения\nвторая строка", ("a.txt", "2"), ("src/c.cs", "c"));
        File.Delete(Path.Combine(repo, "src", "b.cs"));
        TestGit.Run(repo, "add", "-A");
        TestGit.Run(repo, "commit", "-m", "third");

        var details = await _git.GetCommitDetailsAsync(repo, Head(repo, "HEAD~1"));

        Assert.Equal("second: заголовок", details.Subject);
        Assert.Equal("Тело сообщения\nвторая строка", details.Body.Replace("\r\n", "\n"));
        Assert.Equal("T", details.Author);
        Assert.Equal("t@example.invalid", details.Email);
        Assert.Single(details.Parents);
        Assert.Equal(
        [
            new ChangedFile(ChangeKind.Modified, "a.txt"),
            new ChangedFile(ChangeKind.Added, "src/c.cs")
        ], details.Files);

        var deleted = await _git.GetCommitDetailsAsync(repo, Head(repo));
        Assert.Equal([new ChangedFile(ChangeKind.Deleted, "src/b.cs")], deleted.Files);
    }

    [Fact]
    public async Task RootCommit_ListsEverythingAsAdded()
    {
        var repo = NewRepo();
        CommitFiles(repo, "root", ("a.txt", "1"), ("dir/b.txt", "2"));

        var details = await _git.GetCommitDetailsAsync(repo, Head(repo));

        Assert.Empty(details.Parents);
        Assert.All(details.Files, f => Assert.Equal(ChangeKind.Added, f.Kind));
        Assert.Equal(["a.txt", "dir/b.txt"], details.Files.Select(f => f.Path));
    }

    [Fact]
    public async Task Rename_IsDetectedWithBothPaths()
    {
        var repo = NewRepo();
        var text = string.Join('\n', Enumerable.Range(0, 30).Select(i => $"line {i} of the file")) + "\n";
        CommitFiles(repo, "add", ("old/name.txt", text));
        TestGit.Run(repo, "mv", "old/name.txt", "old/renamed.txt");
        TestGit.Run(repo, "commit", "-m", "rename");

        var file = (await _git.GetCommitDetailsAsync(repo, Head(repo))).Files.Single();

        Assert.Equal(ChangeKind.Renamed, file.Kind);
        Assert.Equal("old/name.txt", file.OldPath);
        Assert.Equal("old/renamed.txt", file.Path);
        Assert.Equal(100, file.Similarity);
    }

    [Fact]
    public async Task UnicodeAndSpacesInPaths_SurviveWithoutEscaping()
    {
        var repo = NewRepo();
        CommitFiles(repo, "unicode", ("docs/Мой файл (копия).md", "текст"));

        var file = (await _git.GetCommitDetailsAsync(repo, Head(repo))).Files.Single();

        Assert.Equal("docs/Мой файл (копия).md", file.Path);
    }

    [Fact]
    public async Task MergeCommit_ShowsChangesAgainstTheChosenParent()
    {
        var repo = NewRepo();
        CommitFiles(repo, "base", ("base.txt", "b"));
        TestGit.Run(repo, "switch", "-c", "feature");
        CommitFiles(repo, "feature work", ("feature.txt", "f"));
        TestGit.Run(repo, "switch", "main");
        CommitFiles(repo, "main work", ("main.txt", "m"));
        TestGit.Run(repo, "merge", "--no-ff", "feature", "-m", "merge");
        var merge = Head(repo);

        var againstMain = await _git.GetCommitDetailsAsync(repo, merge, parentIndex: 0);
        var againstFeature = await _git.GetCommitDetailsAsync(repo, merge, parentIndex: 1);

        Assert.True(againstMain.IsMerge);
        Assert.Equal(["feature.txt"], againstMain.Files.Select(f => f.Path));   // What the merge brought into main.
        Assert.Equal(["main.txt"], againstFeature.Files.Select(f => f.Path));   // What it brought into feature.
        Assert.Equal(1, againstFeature.ParentIndex);
    }

    [Fact]
    public async Task ParentIndexBeyondTheParents_IsClamped()
    {
        var repo = NewRepo();
        CommitFiles(repo, "one", ("a", "1"));
        CommitFiles(repo, "two", ("a", "2"));

        var details = await _git.GetCommitDetailsAsync(repo, Head(repo), parentIndex: 7);

        Assert.Equal(0, details.ParentIndex);
        Assert.Single(details.Files);
    }

    [Fact]
    public async Task ShortHash_IsAccepted()
    {
        var repo = NewRepo();
        CommitFiles(repo, "one", ("a", "1"));

        var details = await _git.GetCommitDetailsAsync(repo, Head(repo)[..8]);

        Assert.Equal(Head(repo), details.Hash);
    }

    [Theory]
    [InlineData("--output=x")]
    [InlineData("HEAD")]
    [InlineData("zzzz")]
    [InlineData("abc")]
    [InlineData("-n1")]
    [InlineData("")]
    public async Task NonHashInput_IsRejectedBeforeReachingGit(string input)
    {
        var repo = NewRepo();
        CommitFiles(repo, "one", ("a", "1"));

        await Assert.ThrowsAsync<ArgumentException>(() => _git.GetCommitDetailsAsync(repo, input));
        await Assert.ThrowsAsync<ArgumentException>(() => _git.GetContainingRefsAsync(repo, input));
        await Assert.ThrowsAsync<ArgumentException>(() => _git.GetDiffAsync(repo, new DiffRequest(input, new ChangedFile(ChangeKind.Modified, "a"))));
    }

    [Fact]
    public async Task UnknownCommit_FailsWithAGitError()
    {
        var repo = NewRepo();
        CommitFiles(repo, "one", ("a", "1"));

        await Assert.ThrowsAsync<GitOperationException>(() => _git.GetCommitDetailsAsync(repo, "deadbeefdeadbeef"));
    }

    [Fact]
    public async Task ContainingRefs_ListsBranchesTagsAreNotIncludedAndRemotesAre()
    {
        var repo = NewRepo();
        CommitFiles(repo, "one", ("a", "1"));
        var first = Head(repo);
        TestGit.Run(repo, "tag", "v1");
        TestGit.Run(repo, "branch", "topic");
        CommitFiles(repo, "two", ("a", "2"));
        TestGit.Run(repo, "update-ref", "refs/remotes/origin/main", Head(repo));
        TestGit.Run(repo, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");

        var onFirst = await _git.GetContainingRefsAsync(repo, first);
        var onSecond = await _git.GetContainingRefsAsync(repo, Head(repo));

        Assert.Equal(["main", "origin/main", "topic"], onFirst.Order());
        Assert.Equal(["main", "origin/main"], onSecond.Order());
        Assert.DoesNotContain(onFirst, r => r.EndsWith("/HEAD"));
    }

    [Fact]
    public async Task Diff_OfAModifiedFile_HasHunksWithNumbers()
    {
        var repo = NewRepo();
        CommitFiles(repo, "one", ("a.txt", "one\ntwo\nthree\nfour\nfive\n"));
        CommitFiles(repo, "two", ("a.txt", "one\ntwo\nTHREE\nfour\nfive\nsix\n"));

        var document = await _git.GetDiffAsync(repo, new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Modified, "a.txt")));

        var hunk = Assert.Single(document.Hunks);
        Assert.Contains(new DiffLine(DiffLineKind.Removed, 3, null, "three"), hunk.Lines);
        Assert.Contains(new DiffLine(DiffLineKind.Added, null, 3, "THREE"), hunk.Lines);
        Assert.Contains(new DiffLine(DiffLineKind.Added, null, 6, "six"), hunk.Lines);
        Assert.Equal(2, document.Added);
        Assert.Equal(1, document.Removed);
    }

    [Fact]
    public async Task Diff_OfTheRootCommit_ShowsTheFileAsAdded()
    {
        var repo = NewRepo();
        CommitFiles(repo, "root", ("a.txt", "x\ny\n"));

        var document = await _git.GetDiffAsync(repo, new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Added, "a.txt")));

        Assert.Equal(["x", "y"], document.Hunks.Single().Lines.Select(l => l.Text));
        Assert.All(document.Hunks.Single().Lines, l => Assert.Equal(DiffLineKind.Added, l.Kind));
    }

    [Fact]
    public async Task Diff_OfADeletedFile_ShowsRemovedLines()
    {
        var repo = NewRepo();
        CommitFiles(repo, "one", ("a.txt", "x\ny\n"));
        File.Delete(Path.Combine(repo, "a.txt"));
        TestGit.Run(repo, "add", "-A");
        TestGit.Run(repo, "commit", "-m", "delete");

        var document = await _git.GetDiffAsync(repo, new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Deleted, "a.txt")));

        Assert.Equal(2, document.Removed);
        Assert.Equal(0, document.Added);
    }

    [Fact]
    public async Task Diff_OfARenamedFile_IsFoundWhenBothPathsAreGiven()
    {
        var repo = NewRepo();
        var text = string.Join('\n', Enumerable.Range(0, 30).Select(i => $"line {i} of the file")) + "\n";
        CommitFiles(repo, "add", ("a.txt", text));
        TestGit.Run(repo, "mv", "a.txt", "b.txt");
        File.WriteAllText(Path.Combine(repo, "b.txt"), text.Replace("line 10 ", "LINE 10 "));
        TestGit.Run(repo, "add", "-A");
        TestGit.Run(repo, "commit", "-m", "rename and edit");
        var file = (await _git.GetCommitDetailsAsync(repo, Head(repo))).Files.Single();

        var document = await _git.GetDiffAsync(repo, new DiffRequest(Head(repo), file));

        Assert.Equal(ChangeKind.Renamed, file.Kind);
        Assert.Equal(1, document.Added);
        Assert.Equal(1, document.Removed);   // Rather than treating the entire file as deleted and recreated.
    }

    [Fact]
    public async Task Diff_OfABinaryFile_IsFlagged()
    {
        var repo = NewRepo();
        CommitFiles(repo, "one", ("text.txt", "x"));
        File.WriteAllBytes(Path.Combine(repo, "image.bin"), [0, 1, 2, 0, 255, 0, 3, 0]);
        TestGit.Run(repo, "add", "-A");
        TestGit.Run(repo, "commit", "-m", "binary");

        var document = await _git.GetDiffAsync(repo, new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Added, "image.bin")));

        Assert.True(document.IsBinary);
        Assert.Empty(document.Hunks);
    }

    [Fact]
    public async Task Diff_WithIgnoredWhitespace_HidesIndentationOnlyChanges()
    {
        var repo = NewRepo();
        CommitFiles(repo, "one", ("a.txt", "if (x)\n{\n  call();\n}\n"));
        CommitFiles(repo, "two", ("a.txt", "if (x)\n{\n      call();\n}\n"));
        var request = new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Modified, "a.txt"));

        var normal = await _git.GetDiffAsync(repo, request);
        var ignored = await _git.GetDiffAsync(repo, request with { IgnoreWhitespace = true });

        Assert.Equal(1, normal.Added);
        Assert.True(ignored.IsEmpty);
    }

    [Fact]
    public async Task Diff_IgnoredWhitespaceUsesOldPathAtTheExplicitBase()
    {
        var repo = NewRepo();
        var common = string.Concat(Enumerable.Repeat("a long unchanged line\n", 30));
        CommitFiles(repo, "original", ("old.txt", common + "\tcontext\nold\n"));
        var basis = Head(repo);
        TestGit.Run(repo, "mv", "old.txt", "renamed.txt");
        TestGit.Run(repo, "commit", "-m", "rename");
        CommitFiles(repo, "edit renamed file", ("renamed.txt", common + "    context\nnew\n"));
        var head = Head(repo);
        var file = new ChangedFile(ChangeKind.Renamed, "renamed.txt", "old.txt");

        var document = await _git.GetDiffAsync(repo, new DiffRequest(head, file, IgnoreWhitespace: true, BaseRevision: basis));
        var context = Assert.Single(DiffRowBuilder.SideBySide(document), row => row.Left?.Number == 31);
        Assert.Equal("\tcontext", context.LeftText);
        Assert.Equal("    context", context.RightText);
    }

    [Fact]
    public async Task Diff_IgnoredWhitespaceKeepsShortDiffsFromLateInLargeFiles()
    {
        var repo = NewRepo();
        var prefix = string.Concat(Enumerable.Repeat(new string('x', 64) + "\n", 50_000));
        CommitFiles(repo, "large original", ("large.txt", prefix + "\tcontext\nold\n"));
        var head = Head(repo);
        File.WriteAllText(Path.Combine(repo, "large.txt"), prefix + "    context\nnew\n");
        var file = new ChangedFile(ChangeKind.Modified, "large.txt");

        var document = await _git.GetDiffAsync(repo, new DiffRequest(head, file, IgnoreWhitespace: true, WorkingTree: true));
        var context = Assert.Single(DiffRowBuilder.SideBySide(document), row => row.Left?.Number == 50_001);
        Assert.Equal("\tcontext", context.LeftText);
        Assert.Equal("    context", context.RightText);
    }

    [Fact]
    public async Task Diff_IgnoredWhitespaceRetainsOldBomAndMissingFinalNewline()
    {
        var repo = NewRepo();
        CommitFiles(repo, "old", ("file.txt", "\uFEFF\tstart\nold\n\tend"));
        CommitFiles(repo, "new", ("file.txt", "\uFEFF    start\nnew\n    end\n"));
        var file = new ChangedFile(ChangeKind.Modified, "file.txt");
        var document = await _git.GetDiffAsync(repo, new DiffRequest(Head(repo), file, IgnoreWhitespace: true));
        var rows = DiffRowBuilder.SideBySide(document);

        Assert.Equal("\uFEFF\tstart", rows[1].LeftText);
        Assert.Equal("\uFEFF    start", rows[1].RightText);
        Assert.True(rows[3].HasNoNewlineMarkerLeft);
        Assert.False(rows[3].HasNoNewlineMarkerRight);
    }

    [Fact]
    public async Task Diff_IgnoredWhitespaceReadsTextConvertedContextWhenGitUsesTheDriver()
    {
        var repo = NewRepo();
        TestGit.Run(repo, "config", "diff.display.textconv", "tr a-z A-Z <");
        CommitFiles(repo, "old", (".gitattributes", "*.txt diff=display\n"), ("file.txt", "\tcontext\nold\n"));
        var head = Head(repo);
        File.WriteAllText(Path.Combine(repo, "file.txt"), "    context\nnew\n");
        var file = new ChangedFile(ChangeKind.Modified, "file.txt");

        var document = await _git.GetDiffAsync(repo, new DiffRequest(head, file, IgnoreWhitespace: true, WorkingTree: true));
        var context = Assert.Single(DiffRowBuilder.SideBySide(document), row => row.Left?.Number == 1);
        Assert.Equal("\tCONTEXT", context.LeftText);
        Assert.Equal("    CONTEXT", context.RightText);
    }

    [Fact]
    public async Task Diff_FullFile_ShowsContextFarFromTheChange()
    {
        var repo = NewRepo();
        var lines = Enumerable.Range(1, 200).Select(i => $"line {i}").ToList();
        CommitFiles(repo, "one", ("a.txt", string.Join('\n', lines) + "\n"));
        lines[99] = "CHANGED";
        CommitFiles(repo, "two", ("a.txt", string.Join('\n', lines) + "\n"));
        var request = new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Modified, "a.txt"));

        var short3 = await _git.GetDiffAsync(repo, request);
        var full = await _git.GetDiffAsync(repo, request with { FullFile = true });

        Assert.True(short3.Hunks.Single().Lines.Count < 20);
        Assert.Equal(201, full.Hunks.Single().Lines.Count);
        Assert.Equal(1, full.Hunks.Single().Lines[0].NewNumber);
    }

    [Fact]
    public async Task Diff_OfAMergeCommit_UsesTheChosenParent()
    {
        var repo = NewRepo();
        CommitFiles(repo, "base", ("shared.txt", "base\n"));
        TestGit.Run(repo, "switch", "-c", "feature");
        CommitFiles(repo, "feature work", ("feature.txt", "f\n"));
        TestGit.Run(repo, "switch", "main");
        CommitFiles(repo, "main work", ("main.txt", "m\n"));
        TestGit.Run(repo, "merge", "--no-ff", "feature", "-m", "merge");

        var fromMain = await _git.GetDiffAsync(repo, new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Added, "feature.txt"), ParentIndex: 0));
        var fromFeature = await _git.GetDiffAsync(repo, new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Added, "main.txt"), ParentIndex: 1));

        Assert.Equal(["f"], fromMain.Hunks.Single().Lines.Select(l => l.Text));
        Assert.Equal(["m"], fromFeature.Hunks.Single().Lines.Select(l => l.Text));
    }

    [Fact]
    public async Task Diff_OptionLikePath_IsTreatedAsAPathNotAsAnOption()
    {
        var repo = NewRepo();
        CommitFiles(repo, "one", ("a.txt", "x\n"));
        var marker = Path.Combine(repo, "pwned.txt");

        var document = await _git.GetDiffAsync(repo, new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Modified, "--output=" + marker)));

        Assert.True(document.IsEmpty);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Diff_OfAFileWithoutTrailingNewline_MarksTheLine()
    {
        var repo = NewRepo();
        CommitFiles(repo, "one", ("a.txt", "x\ny"));
        CommitFiles(repo, "two", ("a.txt", "x\nY"));

        var document = await _git.GetDiffAsync(repo, new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Modified, "a.txt")));

        Assert.All(document.Hunks.Single().Lines.Where(l => l.Kind != DiffLineKind.Context), l => Assert.True(l.NoNewlineAtEnd));
    }

    [Fact]
    public async Task Diff_ThatIsTooLarge_IsReplacedByAMarker()
    {
        var repo = NewRepo();
        var big = string.Join('\n', Enumerable.Range(0, 120_000).Select(i => $"this is a long line number {i} padded with some filler text"));
        CommitFiles(repo, "big", ("big.txt", big));

        var document = await _git.GetDiffAsync(repo, new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Added, "big.txt")));

        Assert.True(document.IsTooLarge);
        Assert.Empty(document.Hunks);
        Assert.False(document.IsEmpty);
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
