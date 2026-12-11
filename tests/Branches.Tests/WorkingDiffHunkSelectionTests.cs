using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class WorkingDiffHunkSelectionTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("working-diff-hunk-selection");

    public void Dispose() => TestGit.DeleteDirectory(_root);

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CommitDiffCanSelectCanonicalHunksWhenGitConvertsWorkingText(bool split)
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        var path = Path.Combine(repo, "file.txt");
        var lines = Enumerable.Range(1, 40).Select(number => $"line {number}").ToArray();
        lines[0] = "$Id$";
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "file.txt ident\n");
        File.WriteAllText(path, string.Join('\n', lines) + "\n");
        TestGit.Run(repo, "add", "--", ".gitattributes", "file.txt");
        TestGit.Run(repo, "commit", "-m", "ident fixture");
        File.Delete(path);
        TestGit.Run(repo, "checkout-index", "-f", "--", "file.txt");
        var working = File.ReadAllText(path).Split('\n');
        Assert.StartsWith("$Id: ", working[0]);
        working[1] = "first change";
        working[35] = "second change";
        File.WriteAllText(path, string.Join('\n', working));

        var model = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [repo],
            SelectedRepository = repo
        }));
        var owner = new MainWindow(model);
        owner.Show();
        try
        {
            await UntilAsync(() => model.BranchTree.Count > 0);
            model.ShowCommitPanel();
            await model.CommitPanel.RefreshAsync();
            var file = Assert.Single(model.CommitPanel.AllFiles);
            owner.OpenWorkingDiff(file);
            var window = Assert.Single(owner.OwnedWindows.OfType<DiffWindow>());
            window.Width = 800;
            window.Height = 500;
            var diff = Assert.IsType<DiffViewModel>(window.DataContext);
            diff.SideBySide = split;
            await UntilAsync(() => !diff.IsLoading && diff.Document is not null);
            DesignSystemTests.Settle(window);

            var list = window.FindControl<ListBox>(split ? "SplitList" : "UnifiedList")!;
            var toggles = list.GetVisualDescendants().OfType<CheckBox>().Where(checkBox => checkBox.IsEffectivelyVisible).ToList();
            Assert.Equal(2, toggles.Count);
            Assert.NotNull(diff.Document!.PatchFingerprint);
            Assert.False(diff.CanEditWorkingFile);
            var point = toggles[0].TranslatePoint(new Point(toggles[0].Bounds.Width / 2, toggles[0].Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.Equal(new[] { 1 }, model.CommitPanel.PartialOf(file));
            DesignSnapshots.Save(window, "files", split ? "working-ident-hunks-split.png" : "working-ident-hunks-unified.png");

            model.CommitPanel.Message = "Include only the second hunk";
            await owner.CommitAsync(push: false);
            lines[35] = "second change";
            Assert.Equal(string.Join('\n', lines) + "\n", TestGit.TryRun(repo, "show", "HEAD:file.txt").Stdout);
            Assert.Equal(string.Join('\n', working), File.ReadAllText(path));
        }
        finally { owner.Close(); }
    }

    private static async Task UntilAsync(Func<bool> ready)
    {
        for (var attempt = 0; attempt < 300 && !ready(); attempt++) await Task.Delay(10);
        Assert.True(ready());
    }
}
