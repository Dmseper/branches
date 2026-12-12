using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>Headless checks for M5–M7 windows and menus: dialogs, quick branch list, menu item state, layout, accessibility, shortcuts.</summary>
public sealed class DialogUiTests
{
    private static Window Owner()
    {
        var owner = new Window { Width = 800, Height = 600 };
        owner.Show();
        return owner;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task<T> Settle<T>(Task<T> task)
    {
        for (var i = 0; i < 200 && !task.IsCompleted; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5);
        }
        Assert.True(task.IsCompleted, "диалог не закрылся");
        return await task;
    }

    private static void Pump()
    {
        for (var i = 0; i < 3; i++) Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task EditedTagRequiresValidationOfTheCurrentName()
    {
        var owner = Owner();
        var pending = new TaskCompletionSource<string?>();
        var dialog = new TagDialog("abc", _ => pending.Task);
        var result = dialog.ShowDialog<TagInputResult?>(owner);
        Pump();
        var name = dialog.FindControl<TextBox>("NameBox")!;
        var accept = dialog.FindControl<Button>("AcceptButton")!;
        name.Text = "v1";
        Click(accept);
        name.Text = "v2";
        dialog.FindControl<TextBox>("MessageBox")!.Text = "second";
        pending.SetResult(null);
        Pump();
        Assert.False(result.IsCompleted);
        Click(accept);
        Assert.Equal(new TagInputResult("v2", "second"), await Settle(result));
        owner.Close();
    }

    [AvaloniaFact]
    public async Task ChoiceDialog_ReturnsTheClickedButton_AndCancelIsMinusOne()
    {
        var owner = Owner();
        var dialog = new ChoiceDialog("t", "m", ["A", "B", "C"]);
        var task = dialog.ChooseAsync(owner);
        Pump();
        var buttons = dialog.FindControl<Panel>("ButtonsPanel")!.Children.OfType<Button>().ToList();
        Assert.Equal(4, buttons.Count);
        Button ByText(IEnumerable<Button> list, string text) => list.Single(b => Equals(b.Content, text));
        // The first option is the default action (Enter) at the right edge; Cancel is on the left.
        Assert.True(ByText(buttons, "A").IsDefault);
        Assert.Same(ByText(buttons, "A"), buttons[^1]);
        Assert.True(buttons[0].IsCancel);
        Click(ByText(buttons, "B"));
        Assert.Equal(1, await Settle(task));

        var cancelled = new ChoiceDialog("t", "m", ["A"]);
        var cancelTask = cancelled.ChooseAsync(owner);
        Pump();
        Click(cancelled.FindControl<Panel>("ButtonsPanel")!.Children.OfType<Button>().Single(b => b.IsCancel));
        Assert.Equal(-1, await Settle(cancelTask));
    }

    [AvaloniaFact]
    public async Task ChoiceDialog_ClosedWithoutAChoice_IsACancel_NotTheFirstButton()
    {
        var owner = Owner();
        var dialog = new ChoiceDialog("t", "m", ["Опасное действие"]);
        var task = dialog.ChooseAsync(owner);
        Pump();
        dialog.Close();
        Assert.Equal(-1, await Settle(task));

        var escaped = new ChoiceDialog("t", "m", ["A"]);
        var escapedTask = escaped.ChooseAsync(owner);
        Pump();
        escaped.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.Equal(-1, await Settle(escapedTask));
    }

    [AvaloniaFact]
    public void ChoiceDialog_ShowsDetailsOnlyWhenGiven()
    {
        var with = new ChoiceDialog("t", "m", ["A"], "file.txt");
        var without = new ChoiceDialog("t", "m", ["A"]);
        Assert.True(with.FindControl<TextBox>("DetailsBox")!.IsVisible);
        Assert.Equal("file.txt", with.FindControl<TextBox>("DetailsBox")!.Text);
        Assert.False(without.FindControl<TextBox>("DetailsBox")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task PushDialog_BranchWithUpstream_PushesThereWithoutSetUpstream()
    {
        var owner = Owner();
        var branch = new BranchInfo("release", BranchKind.Local, true, "upstream/rel-1");
        var dialog = new PushDialog(branch, new PushPreview(["origin", "upstream"], "upstream", "rel-1", [], false));
        var task = dialog.ShowDialog<PushRequest?>(owner);
        Pump();

        Assert.Equal("upstream", dialog.FindControl<ComboBox>("RemoteBox")!.SelectedItem);
        Assert.Equal("rel-1", dialog.FindControl<TextBox>("BranchBox")!.Text);
        Assert.False(dialog.FindControl<CheckBox>("UpstreamBox")!.IsVisible);
        Assert.Contains("уже на сервере", dialog.FindControl<TextBlock>("CommitsHeader")!.Text);

        Click(dialog.FindControl<Button>("PushButton")!);
        Assert.Equal(new PushRequest("upstream", "release", "rel-1", false, false), await Settle(task));
    }

    [AvaloniaFact]
    public async Task PushDialog_NewBranch_DefaultsToOriginAndSetUpstream_AndValidatesTheName()
    {
        var owner = Owner();
        var branch = new BranchInfo("feature/x", BranchKind.Local, true);
        var commits = new[] { new CommitSummary("abcdef0123", "wip", "A", DateTimeOffset.Now) };
        var dialog = new PushDialog(branch, new PushPreview(["fork", "origin"], null, null, commits, true),
            name => Task.FromResult<string?>(name.Contains(' ') ? "плохое имя" : null));
        var task = dialog.ShowDialog<PushRequest?>(owner);
        Pump();

        Assert.Equal("origin", dialog.FindControl<ComboBox>("RemoteBox")!.SelectedItem);
        Assert.True(dialog.FindControl<CheckBox>("UpstreamBox")!.IsChecked);
        Assert.True(dialog.FindControl<TextBlock>("TruncatedText")!.IsVisible);
        Assert.Contains("1+", dialog.FindControl<TextBlock>("CommitsHeader")!.Text);

        var remote = dialog.FindControl<ComboBox>("RemoteBox")!;
        var list = dialog.FindControl<ListBox>("CommitsList")!;
        remote.SelectedItem = "fork";
        Assert.False(list.IsVisible);
        Pump();
        DesignSnapshots.Save(dialog, "push", "changed-target.png");
        remote.SelectedItem = "origin";
        Assert.True(list.IsVisible);
        dialog.FindControl<TextBox>("BranchBox")!.Text = "bad name";

        Pump();
        Assert.False(list.IsVisible);
        Assert.False(dialog.FindControl<TextBlock>("TruncatedText")!.IsVisible);
        Click(dialog.FindControl<Button>("PushButton")!);
        for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(5); }
        Assert.False(task.IsCompleted);
        Assert.True(dialog.FindControl<TextBlock>("ErrorText")!.IsVisible);

        dialog.FindControl<TextBox>("BranchBox")!.Text = "feature/x";

        Pump();
        Assert.False(dialog.FindControl<TextBlock>("ErrorText")!.IsVisible);
        Click(dialog.FindControl<Button>("PushButton")!);
        Assert.Equal(new PushRequest("origin", "feature/x", "feature/x", true, false), await Settle(task));
    }

    [AvaloniaFact]
    public void PushDialog_ForceShowsAWarning_AndNoRemotesDisablePush()
    {
        var dialog = new PushDialog(new BranchInfo("a", BranchKind.Local), new PushPreview(["origin"], "origin", "a", [], false));
        dialog.Show();
        Assert.False(dialog.FindControl<TextBlock>("ForceWarning")!.IsVisible);
        dialog.FindControl<CheckBox>("ForceBox")!.IsChecked = true;
        Assert.True(dialog.FindControl<TextBlock>("ForceWarning")!.IsVisible);

        var noRemotes = new PushDialog(new BranchInfo("a", BranchKind.Local), new PushPreview([], null, null, [], false));
        noRemotes.Show();
        Assert.False(noRemotes.FindControl<Button>("PushButton")!.IsEnabled);
        Assert.Contains("remote", noRemotes.FindControl<TextBlock>("ErrorText")!.Text);
    }

    [AvaloniaFact]
    public async Task TagDialog_ValidatesName_AndBlankMessageMeansLightweightTag()
    {
        var owner = Owner();
        var dialog = new TagDialog("abc", name => Task.FromResult<string?>(name == "v1" ? "уже существует" : null));
        var task = dialog.ShowDialog<TagInputResult?>(owner);
        Pump();

        dialog.FindControl<TextBox>("NameBox")!.Text = "v1";

        Pump();
        Click(dialog.FindControl<Button>("AcceptButton")!);
        for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(5); }
        Assert.False(task.IsCompleted);
        Assert.Equal("уже существует", dialog.FindControl<TextBlock>("ErrorText")!.Text);

        dialog.FindControl<TextBox>("NameBox")!.Text = "  v2  ";

        Pump();
        dialog.FindControl<TextBox>("MessageBox")!.Text = "   ";
        Pump();
        Click(dialog.FindControl<Button>("AcceptButton")!);
        Assert.Equal(new TagInputResult("v2", null), await Settle(task));
    }

    [AvaloniaFact]
    public async Task TagDialog_MessageIsTrimmed()
    {
        var owner = Owner();
        var dialog = new TagDialog("abc");
        var task = dialog.ShowDialog<TagInputResult?>(owner);
        Pump();
        dialog.FindControl<TextBox>("NameBox")!.Text = "v3";
        Pump();
        dialog.FindControl<TextBox>("MessageBox")!.Text = "  notes \n";
        Pump();
        Click(dialog.FindControl<Button>("AcceptButton")!);
        Assert.Equal(new TagInputResult("v3", "notes"), await Settle(task));
    }

    [AvaloniaFact]
    public void RevisionFilesWindow_FiltersAndCounts()
    {
        var opened = new List<string>();
        var window = new RevisionFilesWindow("t", "s", ["README.md", "src/App.cs", "src/Program.cs"], path => { opened.Add(path); return null; });
        window.Show();
        Assert.Equal("3 файла", window.FindControl<TextBlock>("CountText")!.Text);

        window.FindControl<TextBox>("SearchBox")!.Text = "src/";

        Pump();
        Assert.Equal(["src/App.cs", "src/Program.cs"], (IEnumerable<string>)window.FindControl<ListBox>("FilesList")!.ItemsSource!);
        Assert.Equal("Найдено: 2 из 3 файла", window.FindControl<TextBlock>("CountText")!.Text);

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal(["src/App.cs"], opened);
    }

    [AvaloniaFact]
    public void CompareWindow_WithoutCommits_GivesFilesTheWholeWindow()
    {
        List<ChangedFile> files = [new(ChangeKind.Modified, "a.cs")];
        var viewModel = new CompareViewModel("t", "s", [], "", [], "", files, "Файлы", false, _ => null, showCommits: false);
        var window = new CompareWindow(viewModel) { Width = 700, Height = 400 };
        window.Show();
        Pump();

        var filesColumn = window.FindControl<Grid>("FilesColumn")!;
        Assert.Equal(0, Grid.GetColumn(filesColumn));
        Assert.True(filesColumn.Bounds.Width > 600);
        var tree = window.FindControl<TreeView>("FilesTree")!;
        Assert.Contains(tree.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "a.cs");
        var root = Assert.Single(viewModel.Files);
        root.IsExpanded = false;
        Pump();
        Assert.DoesNotContain(tree.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == "a.cs");
        Assert.False(window.FindControl<Grid>("CommitsColumn")!.IsVisible);
        Assert.Equal("Файлы (1)", viewModel.FilesTitle);
        Assert.False(viewModel.IsEmpty);
        Assert.Equal("Рабочая копия совпадает с выбранной веткой.", viewModel.EmptyText);
    }

    [AvaloniaFact]
    public void CompareViewModel_FlatToggleRebuildsFiles_AndTitlesShowCounts()
    {
        List<ChangedFile> files = [new(ChangeKind.Modified, "a/b.cs"), new(ChangeKind.Added, "c.cs")];
        CommitSummary[] left = [new("1111", "x", "A", DateTimeOffset.Now)];
        var viewModel = new CompareViewModel("t", "s", left, "Только в main", [], "Только в f", files, "Файлы", true, _ => null);

        Assert.Equal("Только в main (1+)", viewModel.LeftTitle);
        Assert.Equal("Только в f (0+)", viewModel.RightTitle);
        Assert.Single(viewModel.Files);
        viewModel.FlatFiles = true;
        Assert.Equal(2, viewModel.Files.Count);
        Assert.All(viewModel.Files, f => Assert.True(f.IsFile));
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("Unknown revision")]
    public async Task RevisionIgnoresAnAnswerForEarlierInput(string? answer)
    {
        var owner = Owner();
        var pending = new TaskCompletionSource<string?>();
        var dialog = new RevisionInputDialog("Revision", [], _ => pending.Task);
        var result = dialog.ShowDialog<string?>(owner);
        Pump();
        var input = dialog.FindControl<AutoCompleteBox>("RevisionBox")!;
        input.Text = "main";
        Click(dialog.FindControl<Button>("AcceptButton")!);
        input.Text = "release";
        pending.SetResult(answer);
        Pump();
        Assert.False(result.IsCompleted);
        Assert.False(dialog.FindControl<TextBlock>("ErrorText")!.IsVisible);
        dialog.Close(null);
        Assert.Null(await Settle(result));
        owner.Close();
    }

    [AvaloniaFact]
    public async Task RevisionDialogRetriesAfterValidationAndReturnsTrimmedInput()
    {
        var owner = Owner();
        var pending = new TaskCompletionSource<string?>();
        var dialog = new RevisionInputDialog("Revision", [], value =>
            value == "bad" ? pending.Task : Task.FromResult<string?>(null));
        var result = dialog.ShowDialog<string?>(owner);
        Pump();
        var input = dialog.FindControl<AutoCompleteBox>("RevisionBox")!;
        var accept = dialog.FindControl<Button>("AcceptButton")!;
        var error = dialog.FindControl<TextBlock>("ErrorText")!;
        input.Text = " bad ";
        Click(accept);
        Assert.False(accept.IsEnabled);
        pending.SetResult("Unknown revision");
        Pump();
        Assert.True(accept.IsEnabled);
        Assert.True(error.IsVisible);
        Assert.Equal("Unknown revision", error.Text);
        Assert.False(result.IsCompleted);
        input.Text = " main ";
        Pump();
        Assert.False(error.IsVisible);
        Click(accept);
        Assert.Equal("main", await Settle(result));
        owner.Close();
    }

    [AvaloniaFact]
    public void CompareWindowShowsTheOldPathOfARenamedFileAfterScrolling()
    {
        const string previous = "src/old/preview/PreviousFileName.cs";
        var files = Enumerable.Range(1, 20).Select(i => new ChangedFile(ChangeKind.Modified, $"file{i}.cs")).ToList();
        files.Add(new ChangedFile(ChangeKind.Renamed, "renamed.cs", previous));
        var model = new CompareViewModel("main", "", [], "", [], "", files, "Files", false, _ => null, showCommits: false);
        var window = new CompareWindow(model) { Width = 640, Height = 360 };
        window.Show();
        Pump();
        var tree = window.FindControl<TreeView>("FilesTree")!;
        var scroll = tree.GetVisualDescendants().OfType<ScrollViewer>().First();
        scroll.Offset = new Vector(0, scroll.Extent.Height);
        Pump();
        window.UpdateLayout();

        Assert.True(scroll.Offset.Y > 0);
        var oldPath = Assert.Single(tree.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "← " + previous);
        Assert.True(oldPath.IsEffectivelyVisible);
        Assert.InRange(oldPath.TranslatePoint(default, scroll)!.Value.Y, 0, scroll.Bounds.Height - oldPath.Bounds.Height);
        window.Close();
    }
}

public sealed class MainWindowOperationsUiTests
{
    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel, FakeGitService Git)> OpenAsync(
        FakeGitService? git = null, AppSettings? settings = null, double width = 1360)
    {
        git ??= new FakeGitService();
        settings ??= new AppSettings();
        settings.Repositories = [FakeGitService.RepoPath];
        settings.SelectedRepository = FakeGitService.RepoPath;
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(settings));
        var window = new MainWindow(viewModel) { Width = width, Height = 760 };
        window.Show();
        for (var i = 0; i < 300 && (viewModel.BranchTree.Count == 0 || viewModel.Log.Rows.Count == 0); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
        return (window, viewModel, git);
    }

    private static void Invoke(MainWindow window, string method, params object?[] args) =>
        typeof(MainWindow).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, args);

    private static IEnumerable<BranchNodeViewModel> Flatten(IEnumerable<BranchNodeViewModel> nodes) =>
        nodes.SelectMany(n => new[] { n }.Concat(Flatten(n.Children)));

    private static MenuItem Item(MainWindow window, string name) =>
        (name.StartsWith("Log", StringComparison.Ordinal) ? (Control)window.CommitLogContent : window.BranchTreeContent)
            .FindControl<MenuItem>(name)!;

    private static void SelectBranch(MainWindow window, MainWindowViewModel viewModel, string name, BranchKind kind)
    {
        viewModel.SelectedBranch = Flatten(viewModel.BranchTree).First(n => n.Branch is { } b && b.Name == name && b.Kind == kind);
        window.BranchTreeContent.UpdateBranchMenuState();
    }

    [AvaloniaFact]
    public async Task BranchMenu_OtherLocalBranch_OffersMergeRebaseAndPush_WithNames()
    {
        var (window, viewModel, _) = await OpenAsync();
        SelectBranch(window, viewModel, "feature/one", BranchKind.Local);

        Assert.True(Item(window, "MergeItem").IsVisible);
        Assert.True(Item(window, "MergeItem").IsEnabled);
        Assert.Equal("Влить «feature/one» в «main»…", Item(window, "MergeItem").Header);
        Assert.Equal("Перебазировать «main» на «feature/one»…", Item(window, "RebaseOntoItem").Header);
        Assert.True(Item(window, "CheckoutRebaseItem").IsVisible);
        Assert.True(Item(window, "PushItem").IsVisible);
        Assert.True(Item(window, "UpdateItem").IsVisible);
        Assert.True(Item(window, "UpdateItem").IsEnabled);
        Assert.True(Item(window, "CompareItem").IsVisible);
        Assert.False(Item(window, "PullMergeItem").IsVisible);
        Assert.False(Item(window, "DeleteRemoteItem").IsVisible);
    }

    [AvaloniaFact]
    public async Task BranchMenu_CurrentBranch_HasPullFromUpstreamButNoMergeIntoItself()
    {
        var (window, viewModel, _) = await OpenAsync();
        SelectBranch(window, viewModel, "main", BranchKind.Local);

        Assert.False(Item(window, "MergeItem").IsVisible);
        Assert.False(Item(window, "RebaseOntoItem").IsVisible);
        Assert.False(Item(window, "CompareItem").IsVisible);
        Assert.False(Item(window, "CheckoutRebaseItem").IsVisible);
        Assert.True(Item(window, "PullMergeItem").IsVisible);
        Assert.True(Item(window, "PushItem").IsVisible);
        Assert.True(Item(window, "WorkingTreeDiffItem").IsVisible);
    }

    [AvaloniaFact]
    public async Task BranchMenu_RemoteBranch_OffersPullAndServerDelete()
    {
        var (window, viewModel, _) = await OpenAsync();
        SelectBranch(window, viewModel, "origin/feature/one", BranchKind.Remote);

        Assert.True(Item(window, "PullMergeItem").IsVisible);
        Assert.True(Item(window, "PullRebaseItem").IsVisible);
        Assert.True(Item(window, "DeleteRemoteItem").IsVisible);
        Assert.False(Item(window, "PushItem").IsVisible);
        Assert.False(Item(window, "UpdateItem").IsVisible);
        Assert.False(Item(window, "CheckoutRebaseItem").IsVisible);
    }

    [AvaloniaFact]
    public async Task BranchMenu_DuringAnOperation_BlocksHistoryChanges()
    {
        var git = new FakeGitService { StateFor = path => FakeGitService.DefaultState(path) with { Operation = RepositoryOperation.Rebase } };
        var (window, viewModel, _) = await OpenAsync(git);
        SelectBranch(window, viewModel, "feature/one", BranchKind.Local);

        Assert.False(Item(window, "MergeItem").IsEnabled);
        Assert.False(Item(window, "RebaseOntoItem").IsEnabled);
        Assert.False(Item(window, "PushItem").IsEnabled);
        Assert.False(Item(window, "UpdateItem").IsEnabled);
        Assert.False(Item(window, "CheckoutRebaseItem").IsEnabled);
        // Comparison makes no changes and remains available.
        Assert.True(Item(window, "CompareItem").IsEnabled);
    }

    [AvaloniaFact]
    public async Task BranchMenu_LabelsAndSeparatorsHaveTheSameLeftEdge()
    {
        var (window, viewModel, _) = await OpenAsync();
        SelectBranch(window, viewModel, "feature/one", BranchKind.Local);
        var menu = window.BranchTreeContent.FindControl<ContextMenu>("BranchMenu")!;
        menu.Open(window.BranchTreeContent.FindControl<TreeView>("BranchTree")!);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var header = Item(window, "CheckoutItem").GetVisualDescendants()
            .OfType<Avalonia.Controls.Presenters.ContentPresenter>().Single(c => c.Name == "PART_HeaderPresenter");
        var separator = menu.Items.OfType<Separator>().First();
        var textX = header.TranslatePoint(new Avalonia.Point(), menu)!.Value.X;
        var lineX = separator.TranslatePoint(new Avalonia.Point(), menu)!.Value.X;
        Assert.Equal(textX, lineX, 1);
        menu.Close();
    }

    [AvaloniaFact]
    public async Task CommitClick_LoadsTheChangedFilesInTheRightPanel()
    {
        var (window, viewModel, _) = await OpenAsync();
        var list = window.CommitLogContent.FindControl<ListBox>("LogList")!;
        var row = list.GetVisualDescendants().OfType<ListBoxItem>().First(c => c.DataContext == viewModel.Log.Rows[1]);
        var point = row.TranslatePoint(new Avalonia.Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        for (var i = 0; i < 100 && viewModel.Details.Commit?.Hash != viewModel.Log.Rows[1].Commit.Hash; i++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal(viewModel.Log.Rows[1].Commit.Hash, viewModel.Details.Commit?.Hash);
        Assert.True(window.FindControl<Border>("DetailsPanel")!.IsVisible);
        Assert.NotEmpty(viewModel.Details.Files);
    }

    [AvaloniaFact]
    public async Task BranchMenu_UpdateTargetsSelectedBranch_InBothMenus()
    {
        var (window, viewModel, git) = await OpenAsync();
        SelectBranch(window, viewModel, "feature/one", BranchKind.Local);
        var node = viewModel.SelectedBranch!;
        Assert.Contains(window.BuildBranchFlyout(node).Items.OfType<MenuItem>(), i => Equals(i.Header, "Update") && i.IsEnabled);
        await window.RunBranchActionAsync("Update", node);
        Assert.Contains($"fastforward:{FakeGitService.RepoPath}:feature/one", git.Calls);
        Assert.DoesNotContain(git.Calls, c => c.StartsWith("pull:") || c.StartsWith("checkout:"));
    }

    [AvaloniaFact]
    public async Task CommitMenu_SingleAndMultipleSelection()
    {
        var (window, viewModel, _) = await OpenAsync();

        viewModel.Log.SelectedRow = viewModel.Log.Rows[1];
        viewModel.Log.SetSelection([viewModel.Log.Rows[1]]);
        window.CommitLogContent.LogMenu_Opening(null, new System.ComponentModel.CancelEventArgs());
        foreach (var name in new[] { "LogCopyHashItem", "LogPatchItem", "LogCherryPickItem", "LogRevertItem", "LogResetItem", "LogCheckoutItem",
                     "LogNewBranchItem", "LogNewTagItem", "LogCompareLocalItem", "LogShowTreeItem", "LogGoParentItem", "LogGoChildItem" })
            Assert.True(Item(window, name).IsEnabled, name);
        Assert.Equal("Cherry-pick", Item(window, "LogCherryPickItem").Header);

        viewModel.Log.SetSelection([viewModel.Log.Rows[0], viewModel.Log.Rows[2]]);
        window.CommitLogContent.LogMenu_Opening(null, new System.ComponentModel.CancelEventArgs());
        Assert.True(Item(window, "LogCherryPickItem").IsEnabled);
        Assert.Equal("Cherry-pick (2)", Item(window, "LogCherryPickItem").Header);
        Assert.Equal("Revert (2)", Item(window, "LogRevertItem").Header);
        Assert.True(Item(window, "LogCopyHashItem").IsEnabled);
        foreach (var name in new[] { "LogResetItem", "LogCheckoutItem", "LogNewBranchItem", "LogNewTagItem", "LogCompareLocalItem", "LogShowTreeItem", "LogGoParentItem" })
            Assert.False(Item(window, name).IsEnabled, name);
    }

    [AvaloniaFact]
    public async Task CommitMenu_RootCommitHasNoParent_AndOperationBlocksHistoryActions()
    {
        var git = new FakeGitService { StateFor = path => FakeGitService.DefaultState(path) with { Operation = RepositoryOperation.Merge } };
        var (window, viewModel, _) = await OpenAsync(git);

        var root = viewModel.Log.Rows[^1];
        viewModel.Log.SelectedRow = root;
        viewModel.Log.SetSelection([root]);
        window.CommitLogContent.LogMenu_Opening(null, new System.ComponentModel.CancelEventArgs());

        Assert.False(Item(window, "LogGoParentItem").IsEnabled);
        Assert.False(Item(window, "LogCherryPickItem").IsEnabled);
        Assert.False(Item(window, "LogResetItem").IsEnabled);
        Assert.False(Item(window, "LogCheckoutItem").IsEnabled);
        Assert.True(Item(window, "LogNewTagItem").IsEnabled);
        Assert.True(Item(window, "LogCopyHashItem").IsEnabled);
    }

    [AvaloniaFact]
    public async Task NarrowWindow_ShrinksSidePanels_SoTheLogStaysReadable()
    {
        var (window, viewModel, _) = await OpenAsync(width: 780);
        var grid = window.FindControl<Grid>("ContentGrid")!;
        var branches = grid.ColumnDefinitions[1].ActualWidth;
        var details = grid.ColumnDefinitions[5].ActualWidth;

        Assert.InRange(branches, LayoutSettings.MinPanelWidth, 300 - 1);
        Assert.Equal(LayoutSettings.MinPanelWidth, details);
        Assert.False(viewModel.Log.Metrics.ShowAuthor);
        Assert.True(window.CommitLogContent.FindControl<Grid>("LogPanel")!.Bounds.Width >= 320);
        Assert.False(((Avalonia.Controls.Control)window.CommitLogContent.FindControl<Grid>("LogPanel")!).DataContext is null);
    }

    [AvaloniaFact]
    public async Task WideWindow_UsesTheSavedPanelWidths()
    {
        var settings = new AppSettings { Layout = new LayoutSettings { BranchesPanelWidth = 260, DetailsPanelWidth = 400 } };
        var (window, viewModel, _) = await OpenAsync(settings: settings, width: 1600);
        var grid = window.FindControl<Grid>("ContentGrid")!;
        Assert.Equal(260, grid.ColumnDefinitions[1].ActualWidth);
        Assert.Equal(400, grid.ColumnDefinitions[5].ActualWidth);
        Assert.True(viewModel.Log.Metrics.ShowAuthor);
    }

    [AvaloniaFact]
    public async Task EveryButton_HasANameForScreenReaders()
    {
        var (window, _, _) = await OpenAsync();
        var unnamed = window.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && b.TemplatedParent is null)
            .Where(b => string.IsNullOrWhiteSpace(AutomationProperties.GetName(b)))
            .Where(b => b.Content is not string && !b.GetVisualDescendants().OfType<TextBlock>().Any(t => !string.IsNullOrWhiteSpace(t.Text)))
            .Select(b => $"{b.Name}|{ToolTip.GetTip(b)}|{b.Parent?.GetType().Name}")
            .ToList();
        Assert.True(unnamed.Count == 0, string.Join(", ", unnamed));
    }

    [AvaloniaFact]
    public async Task ConfiguredShortcut_RunsItsCommand_AndHintsShowIt()
    {
        var settings = new AppSettings { KeyBindings = new Dictionary<string, string> { [KeyCommand.Fetch] = "Ctrl+Shift+F", [KeyCommand.Push] = "Ctrl+Alt+P" } };
        var (window, _, git) = await OpenAsync(settings: settings);
        Invoke(window, "ApplyKeyHints");

        window.KeyPress(Key.F, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.F, "F");
        for (var i = 0; i < 100 && !git.Calls.Any(c => c.StartsWith("fetch:")); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }

        Assert.Contains(git.Calls, c => c.StartsWith("fetch:"));
        Assert.Equal("Ctrl+Alt+P", window.BranchTreeContent.FindControl<MenuItem>("PushItem")!.InputGesture?.ToString());
        Assert.Contains(KeyBindingMap.Pretty("Ctrl+Alt+P"), ToolTip.GetTip(window.FindControl<Button>("PushButton")!) as string);
    }

    [AvaloniaFact]
    public async Task UpdateShortcut_RunsUpdate()
    {
        var (window, _, git) = await OpenAsync();
        window.KeyPress(Key.T, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.T, "t");
        for (var i = 0; i < 100 && !git.Calls.Any(c => c.StartsWith("pull:")); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
        Assert.Contains(git.Calls, c => c.StartsWith("pull:"));
    }

    [AvaloniaFact]
    public async Task F5_RefreshesEvenFromTheSearchBox_ButPlainKeysStillType()
    {
        var settings = new AppSettings { KeyBindings = new Dictionary<string, string> { [KeyCommand.Fetch] = "G" } };
        var (window, _, git) = await OpenAsync(settings: settings);
        var search = window.BranchTreeContent.FindControl<TextBox>("SearchBox")!;
        search.Focus();
        var before = git.Calls.Count(c => c.StartsWith("state:"));

        window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        for (var i = 0; i < 100 && git.Calls.Count(c => c.StartsWith("state:")) == before; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
        Assert.True(git.Calls.Count(c => c.StartsWith("state:")) > before);

        // An unmodified key in an input field enters text rather than running a command.
        window.KeyPress(Key.G, RawInputModifiers.None, PhysicalKey.G, "g");
        for (var i = 0; i < 10; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(5); }
        Assert.DoesNotContain(git.Calls, c => c.StartsWith("fetch:"));
    }
}
