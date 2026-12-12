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

[Collection(nameof(LanguageCollection))]
public sealed class ContextMenuInteractionTests
{
    private static async Task<(MainWindow Window, MainWindowViewModel Model)> Open(bool compact = false, FakeGitService? git = null)
    {
        git ??= new FakeGitService { StateFor = path => FakeGitService.DefaultState(path,
            new BranchInfo("release/v1", BranchKind.Tag), new BranchInfo("scratch", BranchKind.Local)) };
        var vm = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings
        {
            Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath,
            Appearance = new AppearanceSettings { Compact = compact, ReduceMotion = true }
        }));
        var window = new MainWindow(vm) { Width = 1024, Height = 640 };
        window.Show();
        for (var i = 0; i < 300 && (vm.BranchTree.Count == 0 || vm.Log.Rows.Count == 0 || vm.IsBusy); i++)
        { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
        Assert.NotEmpty(vm.BranchTree); Assert.NotEmpty(vm.Log.Rows);
        ThemeService.ApplyDensity(compact); DesignSystemTests.Settle(window);
        return (window, vm);
    }

    private static IEnumerable<BranchNodeViewModel> Flatten(IEnumerable<BranchNodeViewModel> nodes) =>
        nodes.SelectMany(n => new[] { n }.Concat(Flatten(n.Children)));

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FoldersSectionsHeadAndEmptySelectionNeverOpenBranchMenu(bool compact)
    {
        var (window, vm) = await Open(compact);
        var tree = window.BranchTreeContent.FindControl<TreeView>("BranchTree")!;
        var menu = window.BranchTreeContent.FindControl<ContextMenu>("BranchMenu")!;
        try
        {
            var groups = Flatten(vm.BranchTree).Where(n => n.IsGroup).ToArray();
            Assert.Contains(groups, n => n.Key == "L/feature");
            Assert.Contains(groups, n => n.IsHead);
            foreach (var node in groups.Prepend(null))
            {
                vm.SelectedBranch = node;
                tree.RaiseEvent(new ContextRequestedEventArgs()); DesignSystemTests.Settle(window);
                DesignSnapshots.Save(window, "interactions", $"branch-group-{node?.Key.Replace('/', '-') ?? "none"}-{compact}.png");
                Assert.False(menu.IsOpen, $"Branch actions opened for {node?.Key ?? "empty selection"}");
                menu.Close();
            }
        }
        finally { menu.Close(); window.Close(); ThemeService.ApplyDensity(false); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RightClickOnFolderDoesNotOfferActionsForPreviouslySelectedBranch(bool compact)
    {
        var (window, vm) = await Open(compact);
        try
        {
            var folder = Flatten(vm.BranchTree).Single(n => n.Key == "L/feature");
            vm.SelectedBranch = Flatten(vm.BranchTree).First(n => n.IsLocal && n.IsCurrent);
            var expanded = folder.IsExpanded;
            RightClick(window, folder);
            DesignSnapshots.Save(window, "interactions", $"folder-right-click-{compact}.png");
            Assert.Same(folder, vm.SelectedBranch);
            Assert.Equal(expanded, folder.IsExpanded);
            Assert.False(window.BranchTreeContent.FindControl<ContextMenu>("BranchMenu")!.IsOpen);
        }
        finally { window.Close(); ThemeService.ApplyDensity(false); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RightClickOnBranchUsesClickedBranchAndRestoresHiddenActions(bool compact)
    {
        var (window, vm) = await Open(compact);
        try
        {
            var nodes = Flatten(vm.BranchTree).ToArray();
            nodes.Single(n => n.Key == "L/feature").IsExpanded = true;
            var menu = window.BranchTreeContent.FindControl<ContextMenu>("BranchMenu")!;
            foreach (var node in new[] { nodes.First(n => n.IsLocal && n.IsCurrent), nodes.First(n => n.IsLocal && n.Branch?.Name == "feature/one") })
            {
                vm.SelectedBranch = nodes.Single(n => n.Key == "L/feature");
                RightClick(window, node);
                Assert.Same(node, vm.SelectedBranch);
                Assert.True(menu.IsOpen);
                Assert.True(window.BranchTreeContent.FindControl<MenuItem>("CreateFromItem")!.IsVisible);
                Assert.Equal(!node.IsCurrent, window.BranchTreeContent.FindControl<MenuItem>("CheckoutItem")!.IsEnabled);
                Assert.Equal(!node.IsCurrent, window.BranchTreeContent.FindControl<MenuItem>("DeleteItem")!.IsEnabled);
                AssertValidMenu(menu);
                menu.Close();
            }
        }
        finally { window.Close(); ThemeService.ApplyDensity(false); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryBranchKindHasReadableActionsAndSeparatorsBetweenGroups(bool compact)
    {
        var (window, vm) = await Open(compact);
        var menu = window.BranchTreeContent.FindControl<ContextMenu>("BranchMenu")!;
        try
        {
            foreach (var node in Flatten(vm.BranchTree).Where(n => n.IsBranch).ToArray())
            {
                vm.SelectedBranch = node;
                window.BranchTreeContent.FindControl<TreeView>("BranchTree")!.RaiseEvent(new ContextRequestedEventArgs()); DesignSystemTests.Settle(window);
                Assert.True(menu.IsOpen, node.Key);
                AssertValidMenu(menu);
                AssertValidMenuItems(window.BuildBranchFlyout(node).Items.OfType<Control>());
                menu.Close();
            }
        }
        finally { menu.Close(); window.Close(); ThemeService.ApplyDensity(false); }
    }

    [AvaloniaTheory]
    [InlineData("Log")]
    [InlineData("Files")]
    [InlineData("Changes")]
    [InlineData("Stash")]
    [InlineData("Shelf")]
    public async Task EmptySelectionsDoNotOpenObjectActionMenus(string kind)
    {
        var (window, vm) = await Open();
        try
        {
            Control scope = kind switch
            {
                "Files" => window.CommitDetailsContent,
                "Log" => window.CommitLogContent,
                _ => window
            };
            if (kind == "Changes") { vm.ShowCommitPanel(); scope = window.FindControl<CommitPanelView>("CommitPanelView")!; }
            if (kind is "Stash" or "Shelf") { vm.ToggleLeftPanel(LeftPanelMode.Stash); scope = window.FindControl<StashPanelView>("StashPanelView")!; }
            vm.Log.SelectedRow = null; vm.Log.SetSelection([]); vm.Details.SelectedFile = null;
            DesignSystemTests.Settle(window);
            var targetName = kind switch { "Log" => "LogList", "Files" => "FilesTree", "Changes" => "ChangesTree", _ => kind + "List" };
            var target = scope.FindControl<Control>(targetName)!;
            Assert.True(target.IsEffectivelyVisible, targetName);
            var menu = scope.FindControl<ContextMenu>(kind + "Menu")!;
            target.RaiseEvent(new ContextRequestedEventArgs()); DesignSystemTests.Settle(window);
            Assert.False(menu.IsOpen, $"{kind} offered object actions without a target");
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("Log", "LogCopyHashItem")]
    [InlineData("Files", "ShowDiffItem")]
    [InlineData("Changes", "RollbackItem")]
    [InlineData("Stash", "ApplyItem")]
    [InlineData("Shelf", "UnshelveItem")]
    public async Task ObjectActionMenusRemainAvailableForValidTargetsAndChangeGroups(string kind, string actionName)
    {
        var git = new FakeGitService
        {
            WorkingChangesFor = _ => [new WorkingChange("file.txt", '.', 'M')],
            Stashes = [new StashEntry(0, "abcdef123", "stash", DateTimeOffset.UnixEpoch)],
            Shelves = [new ShelfEntry("s1", "shelf", DateTimeOffset.UnixEpoch, ["file.txt"], null)]
        };
        var (window, vm) = await Open(git: git);
        try
        {
            Control scope = kind switch
            {
                "Files" => window.CommitDetailsContent,
                "Log" => window.CommitLogContent,
                _ => window
            };
            if (kind == "Changes")
            {
                vm.ShowCommitPanel(); await vm.CommitPanel.RefreshAsync();
                scope = window.FindControl<CommitPanelView>("CommitPanelView")!;
                // A changes group represents its files and must retain its batch actions.
                scope.FindControl<TreeView>("ChangesTree")!.SelectedItem = vm.CommitPanel.Nodes.First();
            }
            else if (kind is "Stash" or "Shelf")
            {
                vm.ToggleLeftPanel(LeftPanelMode.Stash); await vm.StashPanel.RefreshAsync();
                scope = window.FindControl<StashPanelView>("StashPanelView")!;
                if (kind == "Stash") vm.StashPanel.SelectedStash = vm.StashPanel.Stashes.First();
                else vm.StashPanel.SelectedShelf = vm.StashPanel.Shelves.First();
            }
            else
            {
                vm.Log.SelectedRow = vm.Log.Rows[0];
                vm.Log.SetSelection([vm.Log.Rows[0]]);
                if (kind == "Files")
                {
                    await vm.Details.ShowAsync(FakeGitService.RepoPath, vm.Log.Rows[0].Commit);
                    vm.Details.SelectedFile = FileNodes(vm.Details.Files).First(n => n.IsFile);
                }
            }
            DesignSystemTests.Settle(window);
            var targetName = kind switch { "Log" => "LogList", "Files" => "FilesTree", "Changes" => "ChangesTree", _ => kind + "List" };
            var menu = scope.FindControl<ContextMenu>(kind + "Menu")!;
            scope.FindControl<Control>(targetName)!.RaiseEvent(new ContextRequestedEventArgs());
            DesignSystemTests.Settle(window);
            Assert.True(menu.IsOpen, kind); AssertValidMenu(menu);
            Assert.True(scope.FindControl<MenuItem>(actionName)!.IsEnabled, actionName);
            menu.Close();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FileDirectoryDoesNotOfferFileOnlyActions()
    {
        var (window, vm) = await Open();
        try
        {
            await vm.Details.ShowAsync(FakeGitService.RepoPath, vm.Log.Rows[0].Commit);
            vm.Details.SelectedFile = vm.Details.Files.First(n => n.IsDirectory);
            window.CommitDetailsContent.FindControl<TreeView>("FilesTree")!.RaiseEvent(new ContextRequestedEventArgs());
            DesignSystemTests.Settle(window);
            Assert.False(window.CommitDetailsContent.FindControl<ContextMenu>("FilesMenu")!.IsOpen);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("file")]
    [InlineData("group")]
    [InlineData("multiple")]
    public async Task ChangesRefreshPreservesActionTargetsWithoutSelectingOtherFiles(string selection)
    {
        var changes = new List<WorkingChange> { new("new.txt", '?', '?'), new("keep.txt", '?', '?'), new("tracked.txt", '.', 'M') };
        var (window, vm) = await Open(git: new FakeGitService { WorkingChangesFor = _ => changes.ToArray() });
        try
        {
            vm.ShowCommitPanel(); await vm.CommitPanel.RefreshAsync();
            var panel = window.FindControl<CommitPanelView>("CommitPanelView")!;
            var tree = panel.FindControl<TreeView>("ChangesTree")!;
            var first = vm.CommitPanel.AllFiles.Single(f => f.Change!.Path == "new.txt");
            var keep = vm.CommitPanel.AllFiles.Single(f => f.Change!.Path == "keep.txt");
            var selected = selection switch
            {
                "group" => new[] { vm.CommitPanel.Nodes.Single(n => n.Files().Contains(first)) },
                "multiple" => new[] { first, keep },
                _ => new[] { first }
            };
            foreach (var item in selected) tree.SelectedItems.Add(item);
            DesignSystemTests.Settle(window);
            await vm.CommitPanel.RefreshAsync(); DesignSystemTests.Settle(window);
            var restored = tree.SelectedItems.OfType<ChangeNodeViewModel>().ToArray();
            Assert.Equal(selected.Select(n => n.Key).Order(), restored.Select(n => n.Key).Order());
            var currentRows = vm.CommitPanel.Nodes.SelectMany(node => new[] { node }.Concat(node.Children));
            Assert.All(restored, row => Assert.Contains(row, currentRows));
            tree.RaiseEvent(new ContextRequestedEventArgs()); DesignSystemTests.Settle(window);
            Assert.True(panel.FindControl<ContextMenu>("ChangesMenu")!.IsOpen);
            Assert.True(panel.FindControl<MenuItem>("DeleteUntrackedItem")!.IsEnabled);
            panel.FindControl<ContextMenu>("ChangesMenu")!.Close();

            changes.RemoveAll(c => c.Path == "new.txt");
            await vm.CommitPanel.RefreshAsync(); DesignSystemTests.Settle(window);
            var remaining = tree.SelectedItems.OfType<ChangeNodeViewModel>().ToArray();
            Assert.DoesNotContain(remaining, n => n.Change?.Path == "new.txt");
            Assert.All(remaining, row => Assert.Contains(row, currentRows));
            if (selection == "file") Assert.Empty(remaining);
            if (selection == "multiple") Assert.Equal("keep.txt", Assert.Single(remaining).Change!.Path);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ChangesMenuExcludesTheRightClickedFileFromTheCommit()
    {
        var git = new FakeGitService { WorkingChangesFor = _ => [new("first.txt", '.', 'M'), new("second.txt", 'M', '.')] };
        var (window, vm) = await Open(git: git);
        try
        {
            vm.ShowCommitPanel();
            await vm.CommitPanel.RefreshAsync();
            var panel = window.FindControl<CommitPanelView>("CommitPanelView")!;
            var tree = panel.FindControl<TreeView>("ChangesTree")!;
            var first = vm.CommitPanel.AllFiles.Single(f => f.Change!.Path == "first.txt");
            var second = vm.CommitPanel.AllFiles.Single(f => f.Change!.Path == "second.txt");
            window.OpenWorkingDiff(second);
            var preview = Assert.Single(window.OwnedWindows.OfType<DiffWindow>());
            var diff = Assert.IsType<DiffViewModel>(preview.DataContext);
            var hunk = Assert.Single(diff.Selection!.Toggles);
            Assert.True(hunk.IsIncluded);
            tree.SelectedItem = first;
            DesignSystemTests.Settle(window);
            var row = tree.GetVisualDescendants().OfType<TreeViewItem>().Single(i => ReferenceEquals(i.DataContext, second));
            var label = row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == second.Title);
            var position = label.TranslatePoint(new Point(label.Bounds.Width / 2, label.Bounds.Height / 2), window)!.Value;
            window.MouseDown(position, MouseButton.Right);
            window.MouseUp(position, MouseButton.Right);
            DesignSystemTests.Settle(window);

            var menu = panel.FindControl<ContextMenu>("ChangesMenu")!;
            Assert.True(menu.IsOpen);
            var exclude = Assert.IsType<MenuItem>(panel.FindControl<MenuItem>("ExcludeFromCommitItem"));
            Assert.True(exclude.IsEnabled);
            exclude.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            await vm.CommitPanel.RefreshAsync();

            var selection = Assert.Single(await vm.CommitPanel.BuildSelectionAsync()).Selection;
            Assert.Equal("first.txt", Assert.Single(selection.WholeFiles).Path);
            var excluded = vm.CommitPanel.AllFiles.Single(f => f.Change!.Path == "second.txt");
            Assert.False(excluded.IsChecked);
            Assert.True(preview.IsVisible);
            Assert.False(hunk.IsIncluded);
        }
        finally { window.Close(); }
    }

    private static void RightClick(MainWindow window, BranchNodeViewModel node)
    {
        DesignSystemTests.Settle(window);
        var row = window.GetVisualDescendants().OfType<TreeViewItem>().Single(i => ReferenceEquals(i.DataContext, node));
        var label = row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == node.Title);
        var position = label.TranslatePoint(new Point(label.Bounds.Width / 2, label.Bounds.Height / 2), window)!.Value;
        window.MouseDown(position, MouseButton.Right); window.MouseUp(position, MouseButton.Right);
        DesignSystemTests.Settle(window);
    }

    private static IEnumerable<FileNodeViewModel> FileNodes(IEnumerable<FileNodeViewModel> nodes) =>
        nodes.SelectMany(n => new[] { n }.Concat(FileNodes(n.Children)));

    internal static void AssertValidMenu(ContextMenu menu) => AssertValidMenuItems(menu.Items.OfType<Control>());

    private static void AssertValidMenuItems(IEnumerable<Control> items)
    {
        var visible = items.Where(i => i.IsVisible).ToArray();
        Assert.NotEmpty(visible);
        Assert.IsType<MenuItem>(visible[0]); Assert.IsType<MenuItem>(visible[^1]);
        for (var i = 1; i < visible.Length; i++) Assert.False(visible[i] is Separator && visible[i - 1] is Separator);
        Assert.All(visible.OfType<MenuItem>(), i => Assert.False(string.IsNullOrWhiteSpace(i.Header?.ToString())));
    }
}
