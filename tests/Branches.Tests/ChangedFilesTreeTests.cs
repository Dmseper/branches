using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.ViewModels;

namespace Branches.Tests;

public sealed class ChangedFilesTreeTests
{
    private static ChangedFile F(string path, ChangeKind kind = ChangeKind.Modified, string? old = null) => new(kind, path, old);

    private static IEnumerable<FileNodeViewModel> Flatten(IEnumerable<FileNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Children)) yield return child;
        }
    }

    [Fact]
    public void SingleChainOfFolders_IsShownAsOneCompressedRow()
    {
        var root = ChangedFilesTree.Build([F("web/_assets/src/scss/_news.scss")], "rfs", flat: false).Single();

        var folder = Assert.Single(root.Children);
        Assert.Equal("web/_assets/src/scss", folder.Title);
        Assert.Equal("_news.scss", Assert.Single(folder.Children).Title);
    }

    [Fact]
    public void FoldersWithFilesAreNotCompressedAcrossThem()
    {
        var root = ChangedFilesTree.Build([F("a/one.txt"), F("a/b/two.txt")], "r", flat: false).Single();

        var a = Assert.Single(root.Children);
        Assert.Equal("a", a.Title);
        Assert.Equal(["b", "one.txt"], a.Children.Select(c => c.Title)); // Directories precede files.
    }

    [Fact]
    public void Root_CountsAllFiles_AndFoldersCountTheirOwn()
    {
        var root = ChangedFilesTree.Build([F("a/1"), F("a/2"), F("b/3"), F("top")], "repo", flat: false).Single();

        Assert.Equal("repo", root.Title);
        Assert.Equal(4, root.FileCount);
        Assert.Equal("4 файла", root.CountText);
        Assert.Equal(2, root.Children.Single(c => c.Title == "a").FileCount);
        Assert.Equal("1 файл", root.Children.Single(c => c.Title == "b").CountText);
        Assert.Contains(root.Children, c => c is { IsFile: true, Title: "top" });
    }

    [Fact]
    public void FoldersAndFiles_AreSortedIgnoringCase()
    {
        var root = ChangedFilesTree.Build([F("zeta.txt"), F("Alpha.txt"), F("beta/x"), F("Gamma/y")], "r", flat: false).Single();

        Assert.Equal(["beta", "Gamma", "Alpha.txt", "zeta.txt"], root.Children.Select(c => c.Title));
    }

    [Fact]
    public void FilesInTheRepositoryRoot_SitDirectlyUnderTheRootNode()
    {
        var root = ChangedFilesTree.Build([F("README.md"), F("LICENSE")], "r", flat: false).Single();

        Assert.All(root.Children, c => Assert.True(c.IsFile));
    }

    [Fact]
    public void RenamedFile_ShowsItsOldNameAndATooltipWithBothPaths()
    {
        var root = ChangedFilesTree.Build([F("new/name.cs", ChangeKind.Renamed, "old/name.cs")], "r", flat: false).Single();

        var file = Flatten(root.Children).Single(n => n.IsFile);
        Assert.Equal("← old/name.cs", file.SecondaryText);
        Assert.Equal("old/name.cs → new/name.cs", file.ToolTipText);
        Assert.True(file.IsRenamed);
        Assert.False(file.IsModified);
    }

    [Theory]
    [InlineData(ChangeKind.Added, true, false, false)]
    [InlineData(ChangeKind.Deleted, false, true, false)]
    [InlineData(ChangeKind.Modified, false, false, true)]
    [InlineData(ChangeKind.TypeChanged, false, false, true)]
    public void StatusFlags_MatchTheKind(ChangeKind kind, bool added, bool deleted, bool modified)
    {
        var node = new FileNodeViewModel("f", F("f", kind));

        Assert.Equal(added, node.IsAdded);
        Assert.Equal(deleted, node.IsDeleted);
        Assert.Equal(modified, node.IsModified);
    }

    [Fact]
    public void FlatMode_ListsFilesWithTheirFolderAsSecondaryText()
    {
        var nodes = ChangedFilesTree.Build([F("src/b.cs"), F("README.md"), F("a/deep/c.cs")], "r", flat: true);

        Assert.Equal(["c.cs", "README.md", "b.cs"], nodes.Select(n => n.Title));
        Assert.Equal("a/deep", nodes[0].SecondaryText);
        Assert.Null(nodes[1].SecondaryText);
        Assert.All(nodes, n => Assert.True(n.IsFile));
    }

    [Fact]
    public void NoFiles_GiveAnEmptyTree()
    {
        Assert.Empty(ChangedFilesTree.Build([], "r", flat: false));
        Assert.Empty(ChangedFilesTree.Build([], "r", flat: true));
    }

    [Fact]
    public void SmallChangeSets_AreFullyExpanded()
    {
        var root = ChangedFilesTree.Build([F("a/b/1"), F("a/c/2")], "r", flat: false).Single();

        Assert.All(Flatten([root]).Where(n => n.IsDirectory), n => Assert.True(n.IsExpanded));
    }

    [Fact]
    public void HugeChangeSets_CollapseSubfolders_ButKeepTheRootOpen()
    {
        var files = Enumerable.Range(0, ChangedFilesTree.ExpandAllLimit + 1).Select(i => F($"dir{i % 7}/sub{i % 3}/f{i}.txt")).ToList();

        var root = ChangedFilesTree.Build(files, "r", flat: false).Single();

        Assert.True(root.IsExpanded);
        Assert.All(root.Children, c => Assert.False(c.IsExpanded));
    }

    [Fact]
    public void UnicodeNames_AreKept()
    {
        var root = ChangedFilesTree.Build([F("документы/Мой файл (копия).md")], "репо", flat: false).Single();

        Assert.Equal("документы", root.Children.Single().Title);
        Assert.Equal("Мой файл (копия).md", root.Children.Single().Children.Single().Title);
    }

    [Theory]
    [InlineData(0, "0 файлов")]
    [InlineData(1, "1 файл")]
    [InlineData(2, "2 файла")]
    [InlineData(4, "4 файла")]
    [InlineData(5, "5 файлов")]
    [InlineData(11, "11 файлов")]
    [InlineData(12, "12 файлов")]
    [InlineData(14, "14 файлов")]
    [InlineData(21, "21 файл")]
    [InlineData(22, "22 файла")]
    [InlineData(25, "25 файлов")]
    [InlineData(101, "101 файл")]
    [InlineData(111, "111 файлов")]
    [InlineData(112, "112 файлов")]
    public void RussianPlurals_FollowTheRules(int count, string expected)
    {
        Assert.Equal(expected, L.Files(count));
    }
}
