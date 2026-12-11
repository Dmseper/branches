using Branches.App.Git;
using Branches.App.Models;

namespace Branches.Tests;

public sealed class WorkingStatusParserTests
{
    [Theory]
    [InlineData("1 X N... 100644 100644 100644 hH hI file.txt")]
    [InlineData("2 R N... 100644 100644 100644 hH hI R100 new.txt\0old.txt")]
    [InlineData("u U N... 100644 100644 100644 100644 h1 h2 h3 file.txt")]
    public void ShortStatusCodes_AreSkippedAndReadingContinues(string malformed)
    {
        var change = Assert.Single(WorkingStatusParser.Parse(malformed + "\0?  keep.txt \0"));

        Assert.Equal(" keep.txt ", change.Path);
    }

    [Fact]
    public void TruncatedRename_DoesNotProduceAChangeWithoutItsOriginalPath()
    {
        Assert.Empty(WorkingStatusParser.Parse("2 R. N... 100644 100644 100644 hH hI R100 new.txt\0"));
    }
}

public sealed class NameStatusParserTests
{
    [Fact]
    public void SimpleStatuses_AreParsed()
    {
        var files = NameStatusParser.Parse("A\0src/new.cs\0M\0src/old.cs\0D\0gone.txt\0");

        Assert.Equal(
        [
            new ChangedFile(ChangeKind.Added, "src/new.cs"),
            new ChangedFile(ChangeKind.Modified, "src/old.cs"),
            new ChangedFile(ChangeKind.Deleted, "gone.txt")
        ], files);
    }

    [Fact]
    public void RenameAndCopy_CarryBothPathsAndSimilarity()
    {
        var files = NameStatusParser.Parse("R087\0old/name.php\0new/name.php\0C100\0a.txt\0b.txt\0M\0x.cs\0");

        Assert.Equal(new ChangedFile(ChangeKind.Renamed, "new/name.php", "old/name.php", 87), files[0]);
        Assert.Equal(new ChangedFile(ChangeKind.Copied, "b.txt", "a.txt", 100), files[1]);
        Assert.Equal("x.cs", files[2].Path);
    }

    [Fact]
    public void UnicodeAndSpacesInPaths_AreKeptAsIs()
    {
        var files = NameStatusParser.Parse("M\0docs/Мой файл (копия).md\0");

        var file = Assert.Single(files);
        Assert.Equal("docs/Мой файл (копия).md", file.Path);
        Assert.Equal("Мой файл (копия).md", file.FileName);
        Assert.Equal("docs", file.Directory);
    }

    [Theory]
    [InlineData("T", ChangeKind.TypeChanged)]
    [InlineData("U", ChangeKind.Unmerged)]
    [InlineData("X", ChangeKind.Other)]
    public void RareStatuses_AreMapped(string status, ChangeKind expected)
    {
        Assert.Equal(expected, NameStatusParser.Parse($"{status}\0f\0").Single().Kind);
    }

    [Fact]
    public void FileInTheRoot_HasNoDirectory()
    {
        var file = NameStatusParser.Parse("M\0README.md\0").Single();

        Assert.Equal("", file.Directory);
        Assert.Equal("README.md", file.FileName);
    }

    [Fact]
    public void TruncatedOutput_DoesNotThrowAndKeepsWhatIsComplete()
    {
        var files = NameStatusParser.Parse("M\0ok.txt\0R090\0only-old.txt");

        Assert.Equal(["ok.txt"], files.Select(f => f.Path));
    }

    [Fact]
    public void EmptyOutput_GivesNoFiles()
    {
        Assert.Empty(NameStatusParser.Parse(""));
        Assert.Empty(NameStatusParser.Parse("\0\0"));
    }
}

public sealed class CommitDetailsParserTests
{
    private static string Output(string subject, string body, string parents = "p1") =>
        string.Join('\0', "h123456789", parents, "Дмитрий", "d@x", "1792583077", "Committer", "c@x", "1792583099", subject, body, "");

    [Fact]
    public void Fields_AreParsed()
    {
        var details = CommitDetailsParser.Parse(Output("feat: тема", "тело\n\nвторой абзац\n"), [], 0)!;

        Assert.Equal("h123456789", details.Hash);
        Assert.Equal("h1234567", details.ShortHash);
        Assert.Equal("feat: тема", details.Subject);
        Assert.Equal("тело\n\nвторой абзац", details.Body);
        Assert.Equal("Дмитрий", details.Author);
        Assert.Equal("d@x", details.Email);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1792583077), details.AuthorDate);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1792583099), details.CommitDate);
        Assert.Equal("Committer", details.Committer);
        Assert.False(details.IsMerge);
    }

    [Fact]
    public void MergeCommit_HasSeveralParents()
    {
        var details = CommitDetailsParser.Parse(Output("Merge", "", "aaa bbb"), [], 1)!;

        Assert.True(details.IsMerge);
        Assert.Equal(["aaa", "bbb"], details.Parents);
        Assert.Equal(1, details.ParentIndex);
    }

    [Fact]
    public void RootCommit_HasNoParents()
    {
        Assert.Empty(CommitDetailsParser.Parse(Output("root", "", ""), [], 0)!.Parents);
    }

    [Fact]
    public void EmptyBody_IsAnEmptyString()
    {
        Assert.Equal("", CommitDetailsParser.Parse(Output("s", ""), [], 0)!.Body);
    }

    [Fact]
    public void BodyMayContainTheFieldSeparatorLookalikes_AndKeepsEverythingAfterTheSubject()
    {
        var details = CommitDetailsParser.Parse(Output("s", "a | b, c; d\ne"), [], 0)!;

        Assert.Equal("a | b, c; d\ne", details.Body);
    }

    [Fact]
    public void GarbageInput_GivesNull()
    {
        Assert.Null(CommitDetailsParser.Parse("", [], 0));
        Assert.Null(CommitDetailsParser.Parse("only\0two\0", [], 0));
    }

    [Fact]
    public void FilesArePassedThrough()
    {
        var files = new[] { new ChangedFile(ChangeKind.Added, "a") };

        Assert.Same(files, CommitDetailsParser.Parse(Output("s", ""), files, 0)!.Files);
    }
}

public sealed class UnifiedDiffParserTests
{
    private const string Modified = """
        diff --git a/src/a.cs b/src/a.cs
        index 1111111..2222222 100644
        --- a/src/a.cs
        +++ b/src/a.cs
        @@ -10,4 +10,5 @@ class Foo
         keep one
        -old line
        +new line
        +extra line
         keep two
        """;

    [Fact]
    public void Modification_HasLineNumbersOnBothSides()
    {
        var document = UnifiedDiffParser.Parse(Modified);

        var hunk = Assert.Single(document.Hunks);
        Assert.Equal("@@ -10,4 +10,5 @@ class Foo", hunk.Header);
        Assert.Equal(
        [
            new DiffLine(DiffLineKind.Context, 10, 10, "keep one"),
            new DiffLine(DiffLineKind.Removed, 11, null, "old line"),
            new DiffLine(DiffLineKind.Added, null, 11, "new line"),
            new DiffLine(DiffLineKind.Added, null, 12, "extra line"),
            new DiffLine(DiffLineKind.Context, 12, 13, "keep two")
        ], hunk.Lines);
        Assert.Equal(2, document.Added);
        Assert.Equal(1, document.Removed);
    }

    [Fact]
    public void NewFile_NumbersLinesFromOneAndHasNoOldNumbers()
    {
        var document = UnifiedDiffParser.Parse("diff --git a/n b/n\nnew file mode 100644\nindex 0000000..1111111\n--- /dev/null\n+++ b/n\n@@ -0,0 +1,2 @@\n+first\n+second\n");

        Assert.Equal([1, 2], document.Hunks[0].Lines.Select(l => l.NewNumber));
        Assert.All(document.Hunks[0].Lines, l => Assert.Null(l.OldNumber));
    }

    [Fact]
    public void DeletedFile_HasOnlyRemovedLines()
    {
        var document = UnifiedDiffParser.Parse("diff --git a/n b/n\ndeleted file mode 100644\n--- a/n\n+++ /dev/null\n@@ -1,2 +0,0 @@\n-one\n-two\n");

        Assert.All(document.Hunks[0].Lines, l => Assert.Equal(DiffLineKind.Removed, l.Kind));
        Assert.Equal(2, document.Removed);
        Assert.Equal(0, document.Added);
    }

    [Fact]
    public void SeveralHunks_RestartNumbering()
    {
        var document = UnifiedDiffParser.Parse("--- a/f\n+++ b/f\n@@ -1,2 +1,2 @@\n a\n-b\n+B\n@@ -50,2 +50,2 @@\n x\n-y\n+Y\n");

        Assert.Equal(2, document.Hunks.Count);
        Assert.Equal(50, document.Hunks[1].OldStart);
        Assert.Equal(50, document.Hunks[1].NewStart);
        Assert.Equal(50, document.Hunks[1].Lines[0].OldNumber);
    }

    [Fact]
    public void NoNewlineMarker_IsAttachedToThePreviousLine()
    {
        var document = UnifiedDiffParser.Parse("--- a/f\n+++ b/f\n@@ -1 +1 @@\n-old\n\\ No newline at end of file\n+new\n");

        var lines = document.Hunks[0].Lines;
        Assert.True(lines[0].NoNewlineAtEnd);
        Assert.False(lines[1].NoNewlineAtEnd);
        Assert.Equal(2, lines.Count);
    }

    [Fact]
    public void BinaryFiles_AreFlaggedWithoutHunks()
    {
        var document = UnifiedDiffParser.Parse("diff --git a/i.png b/i.png\nindex 111..222 100644\nBinary files a/i.png and b/i.png differ\n");

        Assert.True(document.IsBinary);
        Assert.Empty(document.Hunks);
        Assert.False(document.IsEmpty);
    }

    [Fact]
    public void WindowsLineEndings_AreTrimmedFromTheText()
    {
        var document = UnifiedDiffParser.Parse("--- a/f\r\n+++ b/f\r\n@@ -1 +1 @@\r\n-old\r\n+new\r\n");

        Assert.Equal(["old", "new"], document.Hunks[0].Lines.Select(l => l.Text));
    }

    [Fact]
    public void BlankContextLine_WithOrWithoutItsLeadingSpace_StaysContext()
    {
        var document = UnifiedDiffParser.Parse("--- a/f\n+++ b/f\n@@ -1,3 +1,3 @@\n a\n \n-c\n+C\n");
        var withoutSpace = UnifiedDiffParser.Parse("--- a/f\n+++ b/f\n@@ -1,3 +1,3 @@\n a\n\n-c\n+C\n");

        Assert.Equal(DiffLineKind.Context, document.Hunks[0].Lines[1].Kind);
        Assert.Equal("", document.Hunks[0].Lines[1].Text);
        Assert.Equal(4, withoutSpace.Hunks[0].Lines.Count);
        Assert.Equal(DiffLineKind.Context, withoutSpace.Hunks[0].Lines[1].Kind);
    }

    [Fact]
    public void ContentLookingLikeFileHeaders_InsideAHunk_IsStillContent()
    {
        // A deleted line '-- comment' looks like '--- comment'; an added '++ x' looks like '+++ x'.
        var document = UnifiedDiffParser.Parse("--- a/f\n+++ b/f\n@@ -1,2 +1,2 @@\n--- комментарий\n+++ x\n ctx\n");

        var lines = document.Hunks[0].Lines;
        Assert.Equal(new DiffLine(DiffLineKind.Removed, 1, null, "-- комментарий"), lines[0]);
        Assert.Equal(new DiffLine(DiffLineKind.Added, null, 1, "++ x"), lines[1]);
    }

    [Fact]
    public void PureRename_HasNoHunksAndIsEmpty()
    {
        var document = UnifiedDiffParser.Parse("diff --git a/a b/b\nsimilarity index 100%\nrename from a\nrename to b\n");

        Assert.True(document.IsEmpty);
        Assert.False(document.IsBinary);
    }

    [Fact]
    public void HunkHeaderWithoutCounts_IsUnderstood()
    {
        var document = UnifiedDiffParser.Parse("--- a/f\n+++ b/f\n@@ -7 +7 @@\n-a\n+b\n");

        Assert.Equal(7, document.Hunks[0].OldStart);
        Assert.Equal(7, document.Hunks[0].Lines[1].NewNumber);
    }

    [Fact]
    public void OnlyTheFirstFileIsParsed()
    {
        var document = UnifiedDiffParser.Parse("diff --git a/one b/one\n--- a/one\n+++ b/one\n@@ -1 +1 @@\n-a\n+b\ndiff --git a/two b/two\n--- a/two\n+++ b/two\n@@ -1 +1 @@\n-x\n+y\n");

        Assert.Equal(["a", "b"], document.Hunks.Single().Lines.Select(l => l.Text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n")]
    public void EmptyInput_IsAnEmptyDocument(string text)
    {
        Assert.True(UnifiedDiffParser.Parse(text).IsEmpty);
    }

    [Fact]
    public void Indentation_AndTabsInContent_ArePreserved()
    {
        var document = UnifiedDiffParser.Parse("--- a/f\n+++ b/f\n@@ -1 +1 @@\n-\told\n+    new\n");

        Assert.Equal(["\told", "    new"], document.Hunks[0].Lines.Select(l => l.Text));
    }

    [Fact]
    public void TrailingNewlineOfTheOutput_DoesNotCreateAPhantomLine()
    {
        var withNewline = UnifiedDiffParser.Parse(Modified + "\n");
        var without = UnifiedDiffParser.Parse(Modified);

        Assert.Equal(without.Hunks[0].Lines.Count, withNewline.Hunks[0].Lines.Count);
    }
}
