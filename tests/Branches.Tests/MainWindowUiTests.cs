using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class MainWindowUiTests
{
    [AvaloniaFact]
    public async Task CtrlF_OpensProjectSearchWithQueryFocused()
    {
        var (window, _) = await OpenAsync();

        window.KeyPress(Key.F, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.F, "f");

        var dialog = Assert.Single(window.OwnedWindows.OfType<ProjectSearchDialog>());
        Assert.True(dialog.FindControl<TextBox>("Query")!.IsKeyboardFocusWithin);
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.Empty(window.OwnedWindows);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Enter_OnBranch_OpensActionMenuWithApplicableItems()
    {
        var (window, viewModel) = await OpenAsync();
        Expand(window, viewModel, "L/feature");
        FocusNode(window, viewModel, Flatten(viewModel.BranchTree).First(n => n.Branch?.Name == "feature/one" && n.IsLocal));

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);

        var menu = window.BranchTreeContent.FindControl<ContextMenu>("BranchMenu")!;
        Assert.True(menu.IsOpen);
        Assert.True(window.BranchTreeContent.FindControl<MenuItem>("CheckoutItem")!.IsEnabled);
        Assert.True(window.BranchTreeContent.FindControl<MenuItem>("DeleteItem")!.IsEnabled);

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(menu.IsOpen);
    }

    [AvaloniaFact]
    public async Task Menu_DisablesInapplicableActionsForCurrentBranch()
    {
        var (window, viewModel) = await OpenAsync();
        FocusNode(window, viewModel, Flatten(viewModel.BranchTree).First(n => n.Branch is { IsCurrent: true } && n.Key.StartsWith("L")));

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);

        Assert.False(window.BranchTreeContent.FindControl<MenuItem>("CheckoutItem")!.IsEnabled);
        Assert.False(window.BranchTreeContent.FindControl<MenuItem>("DeleteItem")!.IsEnabled);
        Assert.True(window.BranchTreeContent.FindControl<MenuItem>("RenameItem")!.IsEnabled);
        var flyout = window.BuildBranchFlyout(viewModel.SelectedBranch!);
        Assert.Contains(flyout.Items.OfType<MenuItem>(), i => Equals(i.Header, "Переименовать…") && i.IsEnabled);
        Assert.Contains(flyout.Items.OfType<MenuItem>(), i => Equals(i.Header, "Удалить…") && !i.IsEnabled);
        Assert.True(window.BranchTreeContent.FindControl<MenuItem>("FavoriteItem")!.IsEnabled);
    }

    [AvaloniaFact]
    public async Task Enter_OnGroup_TogglesExpansionInsteadOfOpeningMenu()
    {
        var (window, viewModel) = await OpenAsync();
        var group = viewModel.BranchTree.First(n => n.Key == "L");
        FocusNode(window, viewModel, group);

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);

        Assert.False(group.IsExpanded);
        Assert.False(window.BranchTreeContent.FindControl<ContextMenu>("BranchMenu")!.IsOpen);
    }

    [AvaloniaFact]
    public async Task Search_RealisesMatchingBranchesInsideCollapsedGroups()
    {
        var (window, viewModel) = await OpenAsync();

        viewModel.SearchText = "feature/one";
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var items = window.GetVisualDescendants().OfType<TreeViewItem>().Select(i => i.DataContext).OfType<BranchNodeViewModel>().ToList();
        Assert.Contains(items, n => n.IsBranch && n.Branch!.Name == "feature/one");
    }

    [AvaloniaFact]
    public async Task RootGroups_AreExpandedOnOpenAndAfterRefreshWithChanges()
    {
        var git = new FakeGitService();
        var (window, viewModel) = await OpenAsync(git);
        Assert.All(RootItems(window), i => Assert.True(i.IsExpanded, $"{i.DataContext} свёрнут при открытии"));

        git.StateFor = path => FakeGitService.DefaultState(path, new BranchInfo("hotfix", BranchKind.Local));
        await viewModel.RefreshSilentAsync();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.Contains(viewModel.BranchTree.SelectMany(n => n.Children), n => n.Branch?.Name == "hotfix");
        Assert.All(RootItems(window), i => Assert.True(i.IsExpanded, $"{i.DataContext} свёрнут после обновления"));
    }

    [AvaloniaFact]
    public async Task SavedPanelWidth_IsAppliedOnOpen()
    {
        var (window, _) = await OpenAsync(layout: new LayoutSettings { BranchesPanelWidth = 412 });

        var column = window.FindControl<Grid>("ContentGrid")!.ColumnDefinitions[1];

        Assert.Equal(412, column.Width.Value);
        Assert.True(window.FindControl<Border>("BranchesPanel")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task HidingBranchesPanel_CollapsesItsColumnAndSplitter_AndRestoresWidth()
    {
        var (window, viewModel) = await OpenAsync(layout: new LayoutSettings { BranchesPanelWidth = 360 });
        var column = window.FindControl<Grid>("ContentGrid")!.ColumnDefinitions[1];

        viewModel.BranchesPanelVisible = false;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0, column.Width.Value);
        Assert.False(window.FindControl<Border>("BranchesPanel")!.IsVisible);
        Assert.False(window.FindControl<GridSplitter>("BranchesSplitter")!.IsVisible);

        viewModel.BranchesPanelVisible = true;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(360, column.Width.Value);
        Assert.True(window.FindControl<Border>("BranchesPanel")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task RepositoryFlyout_ListsRepositoriesFromViewModel()
    {
        var (window, viewModel) = await OpenAsync(repositories: [FakeGitService.RepoPath, TestPaths.P(@"C:\code\other")]);

        var panel = window.FindControl<StackPanel>("RepoPanel")!;

        Assert.Same(viewModel, panel.DataContext);
        Assert.Equal(2, viewModel.Repositories.Count);
    }

    private static List<TreeViewItem> RootItems(MainWindow window) =>
        window.GetVisualDescendants().OfType<TreeViewItem>()
            .Where(i => i.DataContext is BranchNodeViewModel { Key: "L" or "R" }).ToList();

    [AvaloniaFact]
    public async Task DownBeforeSearchDelay_SelectsTheLatestMatchingBranch()
    {
        var (window, viewModel) = await OpenAsync();
        var box = window.BranchTreeContent.FindControl<TextBox>("SearchBox")!;
        box.Focus();
        box.Text = "feature/one";
        Dispatcher.UIThread.RunJobs();

        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);

        Assert.Equal("feature/one", viewModel.SelectedBranch?.Branch?.Name);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Escape_InSearchBox_ClearsQuery()
    {
        var (window, viewModel) = await OpenAsync();
        viewModel.SearchText = "feature";
        window.BranchTreeContent.FindControl<TextBox>("SearchBox")!.Focus();

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);

        Assert.Equal("", viewModel.SearchText);
    }

    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel)> OpenAsync(
        FakeGitService? git = null, LayoutSettings? layout = null, string[]? repositories = null)
    {
        var viewModel = new MainWindowViewModel(git ?? new FakeGitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [.. repositories ?? [FakeGitService.RepoPath]],
            SelectedRepository = FakeGitService.RepoPath,
            Layout = layout ?? new LayoutSettings()
        }));
        var window = new MainWindow(viewModel);
        window.Show();
        for (var i = 0; i < 300 && viewModel.BranchTree.Count == 0; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return (window, viewModel);
    }

    private static void Expand(MainWindow window, MainWindowViewModel viewModel, string key)
    {
        Flatten(viewModel.BranchTree).Single(n => n.Key == key).IsExpanded = true;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>As with a mouse click: select the node and focus its container.</summary>
    private static void FocusNode(MainWindow window, MainWindowViewModel viewModel, BranchNodeViewModel node)
    {
        viewModel.SelectedBranch = node;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var item = window.GetVisualDescendants().OfType<TreeViewItem>().Single(i => ReferenceEquals(i.DataContext, node));
        Assert.True(item.Focus());
    }

    private static IEnumerable<BranchNodeViewModel> Flatten(IEnumerable<BranchNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Children)) yield return child;
        }
    }
}
