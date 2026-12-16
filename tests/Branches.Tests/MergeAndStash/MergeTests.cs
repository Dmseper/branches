using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>Three-way merge: parsing merge-file output, saving with real git (CRLF, BOM), resolving by side, window model.</summary>
public sealed class MergeTests : IDisposable
{
    private const string Diff3 =
        "head\n" +
        "<<<<<<< ours\n" +
        "mine 1\n" +
        "mine 2\n" +
        "||||||| base\n" +
        "original\n" +
        "=======\n" +
        "their 1\n" +
        ">>>>>>> theirs\n" +
        "middle\n" +
        "<<<<<<< ours\n" +
        "a\n" +
        "||||||| base\n" +
        "=======\n" +
        "b\n" +
        ">>>>>>> theirs\n" +
        "tail\n";

    private readonly string _root = TestGit.NewRoot("branches-merge");

    public void Dispose()
    {
        try { TestGit.DeleteDirectory(_root); }
        catch (IOException) { }
    }

    [Fact]
    public void Parse_SplitsStableLinesAndConflicts_WithAllThreeSides()
    {
        var document = MergeDocument.Parse(Diff3);

        Assert.Equal(5, document.Chunks.Count);
        Assert.Equal(["head"], document.Chunks[0].Lines);
        var first = document.Chunks[1];
        Assert.True(first.IsConflict);
        Assert.Equal(["mine 1", "mine 2"], first.Ours);
        Assert.Equal(["original"], first.Base);
        Assert.Equal(["their 1"], first.Theirs);
        Assert.Equal(["middle"], document.Chunks[2].Lines);
        Assert.Empty(document.Chunks[3].Base);
        Assert.Equal(["tail"], document.Chunks[4].Lines);
        Assert.Equal(2, document.UnresolvedCount);
        Assert.True(document.EndsWithNewline);
    }

    [Fact]
    public void Result_IsNullUntilEverythingIsResolved_ThenUsesRequestedLineEnding()
    {
        var document = MergeDocument.Parse(Diff3);
        var conflicts = document.Conflicts.ToList();

        conflicts[0].Resolution = MergeResolution.TheirsThenOurs;
        Assert.Null(document.Result("\n"));

        conflicts[1].Resolution = MergeResolution.Custom;
        conflicts[1].CustomText = "x\r\ny";

        Assert.Equal("head\r\ntheir 1\r\nmine 1\r\nmine 2\r\nmiddle\r\nx\r\ny\r\ntail\r\n", document.Result("\r\n"));
    }

    [Theory]
    [InlineData(MergeResolution.Ours, "head\nmine 1\nmine 2\nmiddle\na\ntail")]
    [InlineData(MergeResolution.Theirs, "head\ntheir 1\nmiddle\nb\ntail")]
    [InlineData(MergeResolution.OursThenTheirs, "head\nmine 1\nmine 2\ntheir 1\nmiddle\na\nb\ntail")]
    public void Result_ForEachResolution_KeepsMissingFinalNewline(MergeResolution resolution, string expected)
    {
        var document = MergeDocument.Parse(Diff3.TrimEnd('\n'));
        foreach (var conflict in document.Conflicts) conflict.Resolution = resolution;

        Assert.False(document.EndsWithNewline);
        Assert.Equal(expected, document.Result("\n"));
    }

    [Fact]
    public void Parse_WithoutBaseSection_AndUnclosedMarker_KeepsTextAsIs()
    {
        var twoWay = MergeDocument.Parse("<<<<<<< ours\nx\n=======\ny\n>>>>>>> theirs\n");
        var conflict = Assert.Single(twoWay.Conflicts);
        Assert.Equal(["x"], conflict.Ours);
        Assert.Empty(conflict.Base);
        Assert.Equal(["y"], conflict.Theirs);

        var text = "<<<<<<< not a conflict\nplain\n";
        var unclosed = MergeDocument.Parse(text);
        Assert.Equal(0, unclosed.UnresolvedCount);
        Assert.Equal(text, unclosed.Result("\n"));
    }

    // --- Real git ---

    private string Repository()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        return repo;
    }

    private static void WriteBytes(string repo, string file, string text, bool bom) =>
        File.WriteAllBytes(Path.Combine(repo, file), [.. bom ? new byte[] { 0xEF, 0xBB, 0xBF } : [], .. Encoding.UTF8.GetBytes(text)]);

    /// <summary>Branches main and other edit a file differently; main merges other and stops on a conflict.</summary>
    private static void Conflict(string repo, string file, string baseText, string ours, string theirs, bool bom = false)
    {
        WriteBytes(repo, file, baseText, bom);
        TestGit.Run(repo, "add", file);
        TestGit.Run(repo, "commit", "-m", "base");
        TestGit.Run(repo, "switch", "-c", "other");
        WriteBytes(repo, file, theirs, bom);
        TestGit.Run(repo, "commit", "-am", "theirs");
        TestGit.Run(repo, "switch", "main");
        WriteBytes(repo, file, ours, bom);
        TestGit.Run(repo, "commit", "-am", "ours");
        Assert.NotEqual(0, TestGit.TryRun(repo, "merge", "other").Exit);
    }

    private static string Unmerged(string repo) => TestGit.TryRun(repo, "diff", "--name-only", "--diff-filter=U").Stdout.Trim();

    [Theory]
    [InlineData(false, "working edit")]
    [InlineData(true, "working edit")]
    [InlineData(false, "new conflict")]
    [InlineData(true, "new conflict")]
    [InlineData(false, "new working file")]
    [InlineData(true, "new working file")]
    public async Task MergeDialogKeepsItsDraftAndRejectsNewerChanges(bool useWholeSide, string change)
    {
        var repo = Repository();
        const string file = "code.cs";
        Conflict(repo, file, "base\n", "ours\n", "theirs\n");
        var path = Path.Combine(repo, file);
        var previouslyReviewed = await File.ReadAllBytesAsync(path);
        if (change == "new working file") File.Delete(path);
        var resolved = false;
        var editor = new MergeViewModel(new GitService(), repo, file, () => { resolved = true; return Task.CompletedTask; });
        await editor.LoadAsync();
        var draft = Assert.Single(editor.Conflicts);
        draft.Resolve(MergeResolution.Ours);
        Assert.True(editor.CanSave);

        if (change == "new conflict")
        {
            TestGit.Run(repo, "merge", "--abort");
            TestGit.Run(repo, "switch", "-c", "next-other", "other");
            await File.WriteAllTextAsync(path, "another incoming change\n");
            TestGit.Run(repo, "commit", "-am", "new conflicting version");
            TestGit.Run(repo, "switch", "main");
            Assert.NotEqual(0, TestGit.TryRun(repo, "merge", "next-other").Exit);
            // The new conflict changed the index stages even if the working bytes are identical.
            await File.WriteAllBytesAsync(path, previouslyReviewed);
        }
        else await File.WriteAllTextAsync(path, "external edits\n");

        var disk = await File.ReadAllBytesAsync(path);
        var index = TestGit.TryRun(repo, "ls-files", "--unmerged", "--", file).Stdout;
        Assert.NotEmpty(index);

        var result = useWholeSide ? await editor.ResolveWithSideAsync(ours: false) : await editor.SaveAsync();

        Assert.False(result);
        Assert.False(resolved);
        Assert.Equal(L.T("merge.conflictChanged"), editor.Error);
        Assert.True(editor.CanSave);
        Assert.True(draft.IsResolved);
        Assert.Equal(disk, await File.ReadAllBytesAsync(path));
        Assert.Equal(index, TestGit.TryRun(repo, "ls-files", "--unmerged", "--", file).Stdout);
    }

    [Fact]
    public async Task MergeDialogPreservesAWorkingDirectoryThatObstructsTheSelectedFile()
    {
        var repo = Repository();
        const string file = "code.cs";
        Conflict(repo, file, "base\n", "ours\n", "theirs\n");
        var directory = Path.Combine(repo, file);
        File.Delete(directory);
        Directory.CreateDirectory(directory);
        var child = Path.Combine(directory, "local.txt");
        await File.WriteAllTextAsync(child, "before opening");
        var editor = new MergeViewModel(new GitService(), repo, file);
        await editor.LoadAsync();
        Assert.True(editor.SideOnly);
        await File.WriteAllTextAsync(child, "after opening");

        Assert.False(await editor.ResolveWithSideAsync(ours: true));

        Assert.Equal("after opening", await File.ReadAllTextAsync(child));
        Assert.Equal(file, Unmerged(repo));
        Assert.Equal(L.T("merge.pathObstructed", file), editor.Error);
    }

    [Fact]
    public async Task MergeSideKeepsAnUnrelatedFileInPlaceOfTheConflictParentDirectory()
    {
        var repo = Repository();
        const string file = "nested/code.cs";
        var parent = Path.Combine(repo, "nested");
        Directory.CreateDirectory(parent);
        Conflict(repo, file, "base\n", "ours\n", "theirs\n");
        Directory.Delete(parent, recursive: true);
        await File.WriteAllTextAsync(parent, "local file");
        var editor = new MergeViewModel(new GitService(), repo, file);
        await editor.LoadAsync();
        Assert.True(editor.SideOnly);

        Assert.False(await editor.ResolveWithSideAsync(ours: false));

        Assert.Equal("local file", await File.ReadAllTextAsync(parent));
        Assert.Equal(file, Unmerged(repo));
        Assert.Equal(L.T("merge.pathObstructed", "nested"), editor.Error);
    }

    [Fact]
    public async Task MergeSideChecksASymbolicParentBeforeItsChildren()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fixture uses Unix symbolic links.");
        var repo = Repository();
        const string file = "nested/code.cs";
        var parent = Path.Combine(repo, "nested");
        Directory.CreateDirectory(parent);
        Conflict(repo, file, "base\n", "ours\n", "theirs\n");
        Directory.Delete(parent, recursive: true);
        var other = Path.Combine(_root, "linked-directory");
        Directory.CreateDirectory(other);
        var child = Path.Combine(other, "code.cs");
        File.CreateSymbolicLink(child, "unrelated");
        Directory.CreateSymbolicLink(parent, other);
        var editor = new MergeViewModel(new GitService(), repo, file);
        await editor.LoadAsync();
        Assert.True(editor.SideOnly);

        Assert.False(await editor.ResolveWithSideAsync(ours: false));

        Assert.Equal(other, new DirectoryInfo(parent).LinkTarget);
        Assert.Equal("unrelated", new FileInfo(child).LinkTarget);
        Assert.Equal(file, Unmerged(repo));
        Assert.Equal(L.T("merge.pathObstructed", "nested"), editor.Error);
    }

    [AvaloniaTheory]
    [InlineData(760, 400)]
    [InlineData(1320, 800)]
    public async Task StaleMergeSaveShowsAnErrorAndKeepsTheDraftWindowOpen(int width, int height)
    {
        var repo = Repository();
        const string file = "code.cs";
        Conflict(repo, file, "base\n", "ours\n", "theirs\n");
        var editor = new MergeViewModel(new GitService(), repo, file);
        var window = new MergeWindow(editor) { Width = width, Height = height };
        window.Show();
        try
        {
            await WaitForAsync(() => !editor.IsLoading && editor.Conflicts.Count == 1);
            editor.Conflicts.Single().Resolve(MergeResolution.Custom, "draft to keep");
            var path = Path.Combine(repo, file);
            await File.WriteAllTextAsync(path, "updated outside Branches\n");
            var save = window.FindControl<Button>("SaveButton")!;
            Assert.True(save.IsEnabled);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            await WaitForAsync(() => editor.HasError);
            DesignSystemTests.Settle(window);
            Assert.True(window.IsVisible);
            var error = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible &&
                text.Text == L.T("merge.conflictChanged"));
            var rows = window.FindControl<ListBox>("RowsList")!;
            Assert.True(error.TranslatePoint(new(0, error.Bounds.Height), window)!.Value.Y <= rows.TranslatePoint(new(0, 0), window)!.Value.Y);
            var reset = Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible &&
                Equals(button.Content, L.T("merge.reset")));
            var header = reset.FindAncestorOfType<Border>()!;
            Assert.True(reset.TranslatePoint(new(reset.Bounds.Width, 0), header)!.Value.X <= header.Bounds.Width);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible &&
                text.Text == "draft to keep");
            Assert.Equal("updated outside Branches\n", await File.ReadAllTextAsync(path));
            Assert.Equal(file, Unmerged(repo));
            DesignSnapshots.Save(window, "merge", $"stale-resolution-{width}.png");
        }
        finally { window.Close(); }

        static async Task WaitForAsync(Func<bool> condition)
        {
            for (var attempt = 0; attempt < 300 && !condition(); attempt++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }
            Assert.True(condition());
        }
    }

    [Fact]
    public async Task CrlfFileWithBom_MergesNonConflictingChanges_AndIsSavedWithTheSameEncoding()
    {
        var repo = Repository();
        Conflict(repo, "code.cs",
            "one\r\ntwo\r\nthree\r\nfour\r\nfive\r\n",
            "one\r\nTWO ours\r\nthree\r\nfour\r\nfive\r\n",
            "one\r\nTWO theirs\r\nthree\r\nfour\r\nFIVE theirs\r\n", bom: true);
        var git = new GitService();

        var data = await git.GetMergeConflictAsync(repo, "code.cs");
        Assert.True(data.CanMergeText);
        Assert.True(data.HasBom);
        Assert.Equal("\r\n", data.LineEnding);
        Assert.False(data.Ours!.StartsWith('﻿'));

        var document = MergeDocument.Parse(data.Merged);
        var conflict = Assert.Single(document.Conflicts);
        Assert.Equal(["TWO ours"], conflict.Ours);
        Assert.Equal(["two"], conflict.Base);
        Assert.Equal(["TWO theirs"], conflict.Theirs);
        // The other side's non-conflicting edit is already applied.
        Assert.Contains("FIVE theirs", document.Chunks.Last().Lines);

        conflict.Resolution = MergeResolution.OursThenTheirs;
        await git.SaveMergeResultAsync(repo, "code.cs", document.Result(data.LineEnding)!, data.HasBom, expected: data);

        var bytes = File.ReadAllBytes(Path.Combine(repo, "code.cs"));
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal("one\r\nTWO ours\r\nTWO theirs\r\nthree\r\nfour\r\nFIVE theirs\r\n", Encoding.UTF8.GetString(bytes[3..]));
        Assert.Equal("", Unmerged(repo));
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(repo, ".git"), "branches-merge-*"));
    }

    [Fact]
    public async Task DeletedOnOurSide_IsSideOnly_AndKeepingOursRemovesTheFile()
    {
        var repo = Repository();
        File.WriteAllText(Path.Combine(repo, "gone.txt"), "base\n");
        TestGit.Run(repo, "add", "gone.txt");
        TestGit.Run(repo, "commit", "-m", "base");
        TestGit.Run(repo, "switch", "-c", "other");
        File.WriteAllText(Path.Combine(repo, "gone.txt"), "changed\n");
        TestGit.Run(repo, "commit", "-am", "theirs");
        TestGit.Run(repo, "switch", "main");
        TestGit.Run(repo, "rm", "-q", "gone.txt");
        TestGit.Run(repo, "commit", "-m", "ours");
        Assert.NotEqual(0, TestGit.TryRun(repo, "merge", "other").Exit);
        var git = new GitService();

        var data = await git.GetMergeConflictAsync(repo, "gone.txt");
        Assert.Null(data.Ours);
        Assert.Equal("changed\n", data.Theirs);
        Assert.False(data.CanMergeText);

        await git.ResolveWithSideAsync(repo, "gone.txt", ours: true);

        Assert.False(File.Exists(Path.Combine(repo, "gone.txt")));
        Assert.Equal("", Unmerged(repo));
    }

    [Fact]
    public async Task BinaryConflict_TakingTheirs_WritesTheirBytes()
    {
        var repo = Repository();
        Conflict(repo, "image.bin", "base\0", "ours\0", "theirs\0");
        var git = new GitService();

        var data = await git.GetMergeConflictAsync(repo, "image.bin");
        Assert.True(data.IsBinary);
        Assert.False(data.CanMergeText);

        await git.ResolveWithSideAsync(repo, "image.bin", ours: false);

        Assert.Equal("theirs\0", File.ReadAllText(Path.Combine(repo, "image.bin")));
        Assert.Equal("", Unmerged(repo));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MergeDialogStagesTheSelectedSubmoduleCommit(bool takeOurs)
    {
        var source = TestGit.CreateRepository(_root, "submodule-source");
        TestGit.Run(source, "switch", "-c", "ours");
        TestGit.Commit(source, "ours", "A", DateTime.Now, "file.txt", "our version");
        var ours = TestGit.TryRun(source, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Run(source, "switch", "-c", "theirs", "main");
        TestGit.Commit(source, "theirs", "A", DateTime.Now, "file.txt", "their version");
        var theirs = TestGit.TryRun(source, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Run(source, "switch", "main");

        var repo = Repository();
        const string file = "deps/lib, shared";
        TestGit.Run(repo, "-c", "protocol.file.allow=always", "submodule", "add", "--", source, file);
        TestGit.Run(repo, "commit", "-m", "base submodule");
        var submodule = Path.Combine(repo, file);
        TestGit.Run(repo, "switch", "-c", "incoming");
        UpdateSubmodule(theirs);
        TestGit.Run(repo, "switch", "main");
        UpdateSubmodule(ours);
        Assert.NotEqual(0, TestGit.TryRun(repo, "merge", "incoming").Exit);
        // Make the checked-out working revision differ from the requested side.
        var working = takeOurs ? theirs : ours;
        TestGit.Run(submodule, "switch", "--detach", working);
        var editor = new MergeViewModel(new GitService(), repo, file);
        await editor.LoadAsync();
        Assert.True(editor.SideOnly);

        Assert.True(await editor.ResolveWithSideAsync(takeOurs), editor.Error);

        Assert.Equal(takeOurs ? ours : theirs, TestGit.TryRun(repo, "rev-parse", ":" + file).Stdout.Trim());
        Assert.Equal(working, TestGit.TryRun(submodule, "rev-parse", "HEAD").Stdout.Trim());
        Assert.Empty(Unmerged(repo));

        void UpdateSubmodule(string commit)
        {
            TestGit.Run(submodule, "switch", "--detach", commit);
            TestGit.Run(repo, "add", "--", file);
            TestGit.Run(repo, "commit", "-m", "update submodule");
        }
    }

    [Fact]
    public async Task ResolveWithSide_DoesNotRemoveAFileThatHasAlreadyBeenResolved()
    {
        var repo = Repository();
        Conflict(repo, "code.cs", "base\n", "ours\n", "theirs\n");
        TestGit.Run(repo, "add", "code.cs");
        var file = Path.Combine(repo, "code.cs");
        var preserved = await File.ReadAllTextAsync(file);
        var git = new GitService();

        await Assert.ThrowsAsync<InvalidOperationException>(() => git.ResolveWithSideAsync(repo, "code.cs", ours: true));

        Assert.Equal(preserved, await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task ConflictList_PreservesALiteralBackslashOnUnix()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A backslash is a path separator on Windows.");
        var repo = Repository();
        const string file = "release\\notes.txt";
        Conflict(repo, file, "base\n", "ours\n", "theirs\n");
        var git = new GitService();

        var conflicted = Assert.Single(await git.GetConflictedFilesAsync(repo));
        Assert.Equal(file, conflicted);
        await git.ResolveWithSideAsync(repo, conflicted, ours: false);

        Assert.Equal("theirs\n", await File.ReadAllTextAsync(Path.Combine(repo, file)));
        Assert.Empty(await git.GetConflictedFilesAsync(repo));
    }

    [Fact]
    public async Task SymlinkConflict_OffersWholeSidesAndPreservesTheLinkedFile()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fixture uses Unix symbolic links.");
        var repo = Repository();
        var link = Path.Combine(repo, "link.txt");
        var git = new GitService();
        foreach (var side in new[] { "base", "ours", "theirs" })
            await File.WriteAllTextAsync(Path.Combine(repo, side + ".txt"), side + " text\n");
        File.CreateSymbolicLink(link, "base.txt");
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "base link");
        TestGit.Run(repo, "switch", "-c", "other");
        CommitLink("theirs");
        TestGit.Run(repo, "switch", "main");
        CommitLink("ours");
        Assert.NotEqual(0, TestGit.TryRun(repo, "merge", "other").Exit);

        var data = await git.GetMergeConflictAsync(repo, "link.txt");
        Assert.False(data.CanMergeText);
        await Assert.ThrowsAsync<InvalidOperationException>(() => git.SaveMergeResultAsync(repo, "link.txt", "draft text", withBom: false));
        await git.ResolveWithSideAsync(repo, "link.txt", ours: false);

        Assert.Equal("theirs.txt", new FileInfo(link).LinkTarget);
        Assert.Equal("ours text\n", await File.ReadAllTextAsync(Path.Combine(repo, "ours.txt")));
        Assert.Equal("theirs text\n", await File.ReadAllTextAsync(Path.Combine(repo, "theirs.txt")));

        void CommitLink(string side)
        {
            File.Delete(link);
            File.CreateSymbolicLink(link, side + ".txt");
            TestGit.Run(repo, "add", "link.txt");
            TestGit.Run(repo, "commit", "-m", side + " link");
        }
    }

    // --- Window model ---

    private static FakeGitService Fake(MergeConflictData data) => new() { MergeFor = _ => data };

    [Fact]
    public async Task ViewModel_SavesOnlyWhenAllConflictsAreResolved_AndReportsBack()
    {
        var git = Fake(new MergeConflictData("a.txt", "", "", "", Diff3, false, "\r\n", false));
        var resolved = 0;
        var viewModel = new MergeViewModel(git, FakeGitService.RepoPath, "a.txt", () => { resolved++; return Task.CompletedTask; });

        await viewModel.LoadAsync();

        Assert.False(viewModel.SideOnly);
        Assert.Equal(2, viewModel.Conflicts.Count);
        Assert.Equal(5, viewModel.Rows.Count);
        Assert.Equal(2, viewModel.UnresolvedCount);
        Assert.False(viewModel.CanSave);
        Assert.False(await viewModel.SaveAsync());

        viewModel.Conflicts[0].Model.AcceptTheirsCommand.Execute(null);
        Assert.Equal(1, viewModel.UnresolvedCount);
        Assert.Equal("their 1", viewModel.Conflicts[0].Model.ResultText);
        Assert.True(viewModel.Conflicts[0].Model.ShowResult);

        viewModel.AcceptAllOursCommand.Execute(null);
        Assert.Equal(MergeResolution.Theirs, viewModel.Conflicts[0].Resolution);
        Assert.Equal(MergeResolution.Ours, viewModel.Conflicts[1].Resolution);
        Assert.True(viewModel.CanSave);

        Assert.True(await viewModel.SaveAsync());
        Assert.Contains("merge-save:a.txt:head\r\ntheir 1\r\nmiddle\r\na\r\ntail\r\n", git.Calls);
        Assert.Equal(1, resolved);
    }

    [Fact]
    public async Task ViewModel_ManualEdit_StartsFromOurs_AndResetReturnsTheConflict()
    {
        var viewModel = new MergeViewModel(Fake(new MergeConflictData("a.txt", "", "", "", Diff3, false, "\n", false)), FakeGitService.RepoPath, "a.txt");
        await viewModel.LoadAsync();
        var state = viewModel.Conflicts[0].Model;

        state.EditCommand.Execute(null);
        Assert.True(state.IsEditing);
        Assert.Equal("mine 1\nmine 2", state.ResultText);
        Assert.Equal(2, viewModel.UnresolvedCount);

        state.ResultText = "combined";
        state.ApplyEditCommand.Execute(null);
        Assert.Equal(MergeResolution.Custom, viewModel.Conflicts[0].Resolution);
        Assert.Equal(1, viewModel.UnresolvedCount);

        state.ResetCommand.Execute(null);
        Assert.False(state.IsResolved);
        Assert.Equal(2, viewModel.UnresolvedCount);
    }

    [Fact]
    public async Task ViewModel_Navigation_SkipsResolvedConflicts_AndWrapsAround()
    {
        var viewModel = new MergeViewModel(Fake(new MergeConflictData("a.txt", "", "", "", Diff3, false, "\n", false)), FakeGitService.RepoPath, "a.txt");
        await viewModel.LoadAsync();
        var (first, second) = (viewModel.Conflicts[0], viewModel.Conflicts[1]);

        Assert.Same(first, viewModel.NextConflict(-1));
        Assert.Same(second, viewModel.NextConflict(viewModel.Rows.IndexOf(first)));
        Assert.Same(first, viewModel.NextConflict(viewModel.Rows.IndexOf(second)));
        Assert.Same(second, viewModel.PreviousConflict(viewModel.Rows.IndexOf(first)));

        first.Resolve(MergeResolution.Ours);
        Assert.Same(second, viewModel.NextConflict(-1));
        second.Resolve(MergeResolution.Theirs);
        Assert.Null(viewModel.NextConflict(-1));
        Assert.Null(viewModel.PreviousConflict(viewModel.Rows.Count));

        await viewModel.LoadAsync();
        var updates = 0;
        viewModel.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(viewModel.UnresolvedCount)) updates++; };
        viewModel.AcceptAllTheirsCommand.Execute(null);
        Assert.Equal(1, updates);
        Assert.True(viewModel.CanSave);
        Assert.All(viewModel.Conflicts, conflict => Assert.Equal(MergeResolution.Theirs, conflict.Resolution));
    }

    [Fact]
    public async Task ConflictBanner_MergeButton_OpensTheEditor_AndSavingRefreshesTheBanner()
    {
        var repo = FakeGitService.RepoPath;
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path) with { Operation = RepositoryOperation.Merge },
            ConflictedFiles = ["src/a.cs"],
            MergeFor = file => new MergeConflictData(file, "", "x\n", "y\n", "<<<<<<< ours\nx\n=======\ny\n>>>>>>> theirs\n", false, "\n", false)
        };
        var settings = new AppSettings { Repositories = [repo], SelectedRepository = repo };
        var main = new MainWindowViewModel(git, new MemorySettingsService(settings));
        await main.InitializeAsync();
        MergeViewModel? opened = null;
        main.MergeEditor = merge => { opened = merge; return Task.CompletedTask; };

        var item = Assert.Single(main.ConflictedFiles);
        Assert.True(item.MergeCommand.CanExecute(null));
        item.MergeCommand.Execute(null);

        Assert.NotNull(opened);
        Assert.Equal("src/a.cs", opened.File);
        Assert.Equal(repo, opened.RepositoryPath);

        await opened.LoadAsync();
        git.ConflictedFiles = [];
        opened.AcceptAllTheirsCommand.Execute(null);
        Assert.True(await opened.SaveAsync());

        Assert.Contains("merge-save:src/a.cs:y\n", git.Calls);
        Assert.Empty(main.ConflictedFiles);
        Assert.Contains("src/a.cs", main.StatusText);
    }

    [Fact]
    public async Task ViewModel_DeletedOnTheirSide_OffersOnlyWholeFileChoice()
    {
        var git = Fake(new MergeConflictData("a.txt", "base", "ours", null, "", false, "\n", false));
        var viewModel = new MergeViewModel(git, FakeGitService.RepoPath, "a.txt");

        await viewModel.LoadAsync();

        Assert.True(viewModel.SideOnly);
        Assert.Empty(viewModel.Rows);
        Assert.False(viewModel.CanSave);
        Assert.Equal(Branches.App.Localization.L.T("merge.deletedTheirs"), viewModel.SideOnlyText);

        Assert.True(await viewModel.ResolveWithSideAsync(ours: false));
        Assert.Contains("merge-side:a.txt:theirs", git.Calls);
    }
}
