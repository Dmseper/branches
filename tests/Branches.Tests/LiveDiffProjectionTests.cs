using System.Collections.Specialized;
using Avalonia.Headless.XUnit;
using Branches.App.Highlight;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

public sealed class LiveDiffProjectionTests
{
    private static readonly DiffRequest Request = new("HEAD", new ChangedFile(ChangeKind.Modified, "sample.cs"),
        FullFile: true, WorkingTree: true);
    private static readonly DiffRenderOptions Options = new(Languages.ForPath("sample.cs"), ShowWhitespace: true);

    [Fact]
    public void CharacterEditReusesUnchangedRowsInBothLayouts()
    {
        string[] before = ["int before;", "int value;", "int after;"];
        var initial = DiffRowBuilder.Project(Draft(before, "int before;\nint valueA;\nint after;\n"), Options);
        var next = DiffRowBuilder.Project(Draft(before, "int before;\nint valueB;\nint after;\n"), Options, initial);

        Assert.Same(initial.Unified[1], next.Unified[1]);
        Assert.Same(initial.Unified[4], next.Unified[4]);
        Assert.Same(initial.Split[1], next.Split[1]);
        Assert.Same(initial.Split[3], next.Split[3]);
        Assert.Equal("int valueB;", next.Split[2].RightText);
    }

    [AvaloniaFact]
    public async Task TypingInAWholeFileDiffReplacesOnlyChangedListItemsInBothLayouts()
    {
        var root = TestGit.NewRoot("working-diff-projection");
        try
        {
            const string path = "sample.cs";
            var repository = TestGit.CreateRepository(root, "repo");
            TestGit.Commit(repository, "file", "Dev", DateTime.Now, path, "int before;\nint value;\nint after;\n");
            File.WriteAllText(Path.Combine(repository, path), "int before;\nint valueA;\nint after;\n");
            var head = TestGit.TryRun(repository, "rev-parse", "HEAD").Stdout.Trim();
            var model = new DiffViewModel(new GitService(), repository, Request with { CommitHash = head }, "HEAD") { AllowWorkingFileEdit = true };
            await model.LoadAsync();
            Assert.True(model.CanEditWorkingFile);
            var previousUnified = Assert.Single(model.UnifiedRows, row => row.Line?.NewNumber == 3);
            var previousSplit = Assert.Single(model.SplitRows, row => row.Right?.Number == 3);

            var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var unifiedChanges = new List<NotifyCollectionChangedEventArgs>();
            var splitChanges = new List<NotifyCollectionChangedEventArgs>();
            model.UnifiedRows.CollectionChanged += (_, change) => unifiedChanges.Add(change);
            model.SplitRows.CollectionChanged += (_, change) =>
            {
                splitChanges.Add(change);
                published.TrySetResult();
            };
            model.WorkingText = "int before;\nint valueB;\nint after;\n";
            await published.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.Same(previousUnified, Assert.Single(model.UnifiedRows, row => row.Line?.NewNumber == 3));
            Assert.Same(previousSplit, Assert.Single(model.SplitRows, row => row.Right?.Number == 3));
            Assert.NotEmpty(unifiedChanges);
            Assert.All(unifiedChanges, change =>
            {
                Assert.Equal(NotifyCollectionChangedAction.Replace, change.Action);
                Assert.Equal(3, change.NewStartingIndex);
            });
            var splitChange = Assert.Single(splitChanges);
            Assert.Equal(NotifyCollectionChangedAction.Replace, splitChange.Action);
            Assert.Equal(2, splitChange.NewStartingIndex);
            Assert.Equal("int valueB;", Assert.Single(model.UnifiedRows, row => row.Line?.NewNumber == 2).LineText);
            Assert.Equal("int valueB;", Assert.Single(model.SplitRows, row => row.Right?.Number == 2).RightText);
        }
        finally { TestGit.DeleteDirectory(root); }
    }

    [Fact]
    public void ShiftedRowsReuseRunsAfterTheMultilineCommentEnds()
    {
        string[] before = ["int before;", "int second;", "closing */ int third;", "\tint tail;"];
        var initial = DiffRowBuilder.Project(Draft(before, "int before;\nint second;\nclosing */ int third;\n\tint tail;\n"), Options);
        var document = Draft(before, "/* open\r\ninserted\rint second;\nclosing */ int third;\n\tint tail;\n");
        var next = DiffRowBuilder.Project(document, Options, initial);

        var insideComment = Assert.Single(next.Split, row => row.Right?.Number == 3);
        Assert.Collection(insideComment.RightRuns, run => Assert.Equal(new TextRun("int·second;", SpanKind.Comment), run));
        var tail = Assert.Single(next.Split, row => row.Right?.Number == 5);
        Assert.Equal(4, tail.Left?.Number);
        Assert.False(tail.HasNoNewlineMarkerRight);
        Assert.False(tail.HasNoNewlineMarkerLeft);
        Assert.Same(initial.Split[4].RightRuns, tail.RightRuns);
        AssertMatchesFresh(document, Options, next);

        document = Draft(before, "/* open\r\ninserted\rint second;\nclosing */ int third;\n\tint tail;");
        var withoutSeparator = DiffRowBuilder.Project(document, Options, next);
        var withoutNewline = Assert.Single(withoutSeparator.Split, row => row.Right?.Number == 5);
        Assert.True(withoutNewline.HasNoNewlineMarkerRight);
        Assert.False(withoutNewline.HasNoNewlineMarkerLeft);
        AssertMatchesFresh(document, Options, withoutSeparator);
    }

    [Fact]
    public void SuccessiveDraftsMatchFreshProjectionWhenOptionsAndBaseChange()
    {
        string[] firstBase = ["int before;", "int second;", "closing */ int third;", "\tint tail;"];
        string[] secondBase = ["/* base comment", "int second;", "closing */ int third;", "    int tail;"];
        var ignored = Request with { CommitHash = "other", IgnoreWhitespace = true };
        const string current = "int before;\nint second;\nclosing */ int third;\n\tint tail;\n";
        var document = Draft(firstBase, "/* open\nint second;\nclosing */ int third;\n\tint tail;\n");
        var previous = DiffRowBuilder.Project(document, Options);

        document = LiveWorkingDiff.Build(secondBase, true, current, ignored, default);
        var projected = DiffRowBuilder.Project(document, Options, previous);
        AssertMatchesFresh(document, Options, projected);
        var tail = Assert.Single(projected.Split, row => row.Left?.Number == 4);
        Assert.Equal("    int tail;", tail.LeftText);
        Assert.Equal("\tint tail;", tail.RightText);

        var unstyled = new DiffRenderOptions(null, ShowWhitespace: false);
        projected = DiffRowBuilder.Project(document, unstyled, projected);
        AssertMatchesFresh(document, unstyled, projected);

        document = LiveWorkingDiff.Build(secondBase, true, "", ignored with { FullFile = false }, default);
        projected = DiffRowBuilder.Project(document, unstyled, projected);
        AssertMatchesFresh(document, unstyled, projected);
        Assert.Equal(4, projected.Split.Count(row => row.LeftRemoved));
    }

    private static DiffDocument Draft(string[] before, string text) => LiveWorkingDiff.Build(before, true, text, Request, default);

    private static void AssertMatchesFresh(DiffDocument document, DiffRenderOptions options, DiffRowBuilder.Projection projected)
    {
        var (unified, split) = DiffRowBuilder.Both(document, options);
        Assert.Equal(unified.Count, projected.Unified.Count);
        Assert.Equal(split.Count, projected.Split.Count);
        for (var i = 0; i < unified.Count; i++)
        {
            Assert.Equal(unified[i] with { Runs = null }, projected.Unified[i] with { Runs = null });
            Assert.Equal(unified[i].LineRuns, projected.Unified[i].LineRuns);
        }
        for (var i = 0; i < split.Count; i++)
        {
            Assert.Equal(split[i].HunkHeader, projected.Split[i].HunkHeader);
            Assert.Equal(WithoutRuns(split[i].Left), WithoutRuns(projected.Split[i].Left));
            Assert.Equal(WithoutRuns(split[i].Right), WithoutRuns(projected.Split[i].Right));
            Assert.Equal(split[i].LeftRuns, projected.Split[i].LeftRuns);
            Assert.Equal(split[i].RightRuns, projected.Split[i].RightRuns);
        }

        static DiffCell? WithoutRuns(DiffCell? cell) => cell is null ? null : cell with { Runs = null };
    }
}
