using Branches.App.Git;
using Branches.App.Models;

namespace Branches.Tests;

public sealed class LogParserTests
{
    private static string Record(string hash, string parents, string author, string refs, string subject, long time = 1792583077) =>
        $"\u001e{hash}\u001f{parents}\u001f{author}\u001f{author.Replace(' ', '.')}@x\u001f{time}\u001f{refs}\u001f{subject}\n";

    [Fact]
    public void Commits_AreParsedWithParentsAuthorAndDate()
    {
        var output = Record("aaa", "bbb ccc", "Тест Автор", "", "Merge feature") + Record("bbb", "", "Dmitry", "", "initial");

        var commits = LogParser.Parse(output);

        Assert.Equal(2, commits.Count);
        Assert.Equal("aaa", commits[0].Hash);
        Assert.Equal(["bbb", "ccc"], commits[0].Parents);
        Assert.Equal("Тест Автор", commits[0].Author);
        Assert.Equal("Тест.Автор@x", commits[0].Email);
        Assert.Equal("Merge feature", commits[0].Subject);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1792583077), commits[0].AuthorDate);
        Assert.Empty(commits[1].Parents);
    }

    [Fact]
    public void SubjectsWithDelimiterLikeText_AreKeptIntact()
    {
        var output = Record("aaa", "", "A", "", "fix(RFS-1124): карточки | новости, \"кавычки\" и #хеш");

        Assert.Equal("fix(RFS-1124): карточки | новости, \"кавычки\" и #хеш", LogParser.Parse(output).Single().Subject);
    }

    [Fact]
    public void EmptyOutput_GivesNoCommits()
    {
        Assert.Empty(LogParser.Parse(""));
        Assert.Empty(LogParser.Parse("\n"));
    }

    [Fact]
    public void MalformedRecords_AreSkippedInsteadOfBreakingTheWholeLog()
    {
        var output = "\u001ebroken\u001frecord\n" + Record("ok", "", "A", "", "fine");

        Assert.Equal("ok", LogParser.Parse(output).Single().Hash);
    }

    [Fact]
    public void Decorations_AreSplitIntoKindsAndCurrentBranchIsMarked()
    {
        var refs = LogParser.ParseRefs("HEAD -> refs/heads/main, tag: refs/tags/v1, refs/remotes/origin/main, refs/heads/feature/x");

        Assert.Equal(
        [
            new CommitRef(RefKind.Head, "HEAD"),
            new CommitRef(RefKind.LocalBranch, "main", IsCurrent: true),
            new CommitRef(RefKind.Tag, "v1"),
            new CommitRef(RefKind.RemoteBranch, "origin/main"),
            new CommitRef(RefKind.LocalBranch, "feature/x")
        ], refs);
    }

    [Fact]
    public void DetachedHead_IsAHeadRefWithoutBranch()
    {
        var refs = LogParser.ParseRefs("HEAD, tag: refs/tags/v2");

        Assert.Equal([new CommitRef(RefKind.Head, "HEAD"), new CommitRef(RefKind.Tag, "v2")], refs);
    }

    [Theory]
    [InlineData("refs/remotes/origin/HEAD")]
    [InlineData("refs/stash")]
    [InlineData("refs/notes/commits")]
    [InlineData("")]
    public void ServiceRefs_AreHidden(string decoration)
    {
        Assert.Empty(LogParser.ParseRefs(decoration));
    }

    [Fact]
    public void RemoteBranchNamedLikeLocalOne_StaysRemote()
    {
        var refs = LogParser.ParseRefs("refs/remotes/origin/feature/one, refs/heads/origin/feature/one");

        Assert.Equal(RefKind.RemoteBranch, refs[0].Kind);
        Assert.Equal("origin/feature/one", refs[0].Name);
        Assert.Equal(RefKind.LocalBranch, refs[1].Kind);
    }

    [Fact]
    public void ShortHash_IsEightCharacters()
    {
        var commit = LogParser.Parse(Record("ba79f1ebcdef0123", "", "A", "", "s")).Single();

        Assert.Equal("ba79f1eb", commit.ShortHash);
    }

    [Fact]
    public void LogQuery_KnowsWhetherItFilters()
    {
        Assert.False(LogQuery.All.IsFiltered);
        Assert.True(new LogQuery(["HEAD"]).IsFiltered);
        Assert.True(new LogQuery([], Text: "fix").IsFiltered);
        Assert.True(new LogQuery([], Paths: ["src"]).IsFiltered);
        Assert.False(new LogQuery([], Text: "  ").IsFiltered);
    }
}
