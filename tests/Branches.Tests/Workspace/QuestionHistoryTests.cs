using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;
using Branches.App.Views.Controls;

namespace Branches.Tests;

public sealed class QuestionHistoryTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-questions");

    public void Dispose() => TestGit.DeleteDirectory(_root);

    [AvaloniaFact]
    public void StaleListCannotOverwriteArchiveOrDeleteNewerNotes()
    {
        var store = new QuestionHistoryStore(_root);
        var first = new QuestionHistoryViewModel(store);
        first.Add(new QuestionItem("repo", [], "first"), true);
        var second = new QuestionHistoryViewModel(store);
        var stale = Assert.Single(second.Lists);
        first.Add(new QuestionItem("repo", [], "second"), false);
        stale.Name = "renamed";
        Assert.True(stale.SaveFailed);
        Assert.False(second.SetArchived(stale, true));
        Assert.False(second.Delete(stale));
        Assert.Equal(2, Assert.Single(store.Load()).Items.Count);
        Assert.True(first.Delete(first.Current!));
        stale.Flush();
        Assert.True(stale.SaveFailed);
        Assert.Empty(store.Load());
    }

    [AvaloniaFact]
    public void DamagedItemsAreSkippedWithoutLosingOtherLists()
    {
        var store = new QuestionHistoryStore(_root);
        new QuestionHistoryViewModel(store).Add(new QuestionItem("repo", [], "ok"), true);
        var id = Guid.NewGuid();
        var path = Path.Combine(_root, $"{id:N}.json");
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new { Id = id, Name = "broken", Items = new object?[] { null } }));
        var history = new QuestionHistoryViewModel(store);
        Assert.Equal("ok", Assert.Single(Assert.Single(history.Lists).Items).Excerpt);
        Assert.True(File.Exists(path));
    }

    [AvaloniaFact]
    public async Task CloseCanBeCancelledAndRetriedAfterFailedNoteSave()
    {
        var path = Path.Combine(_root, "history");
        var store = new QuestionHistoryStore(path);
        var history = new QuestionHistoryViewModel(store);
        var window = new MainWindow(new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings())), history);
        window.Show();
        history.Add(new QuestionItem("repo", [], "draft"), true);
        Directory.Move(path, path + "-saved");
        File.WriteAllText(path, "busy");
        history.Current!.Items[0].Question = "last edit";
        window.Close();
        await Until(window, () => window.OwnedWindows.OfType<ConfirmDialog>().Any());
        Assert.True(window.IsVisible);
        Assert.True(history.Current.SaveFailed);
        var dialog = Assert.Single(window.OwnedWindows.OfType<ConfirmDialog>());
        DesignSnapshots.Save(dialog, "questions", "failed-exit.png");
        dialog.Close(false);
        Dispatcher.UIThread.RunJobs();
        File.Delete(path);
        Directory.Move(path + "-saved", path);
        window.Close();
        Assert.False(window.IsVisible);
        Assert.Equal("last edit", Assert.Single(Assert.Single(store.Load()).Items).Question);
    }

    [AvaloniaTheory]
    [InlineData(760)]
    [InlineData(1240)]
    public async Task SelectionsFromCommitWorkingDiffAndFileUseTheSameHistory(int width)
    {
        var repo = TestGit.CreateRepository(_root, "project");
        var path = Path.Combine(repo, "config.txt");
        TestGit.Commit(repo, "Initial config", "Dev", DateTime.UtcNow.AddMinutes(-1), "config.txt", "before setting\nkeep this line\n");
        TestGit.Commit(repo, "Update config", "Dev", DateTime.UtcNow, "config.txt", "after setting\nkeep this line\n");
        var head = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        File.WriteAllText(path, "working setting\nkeep this line\n");
        var store = new QuestionHistoryStore(Path.Combine(_root, "history"));
        var history = new QuestionHistoryViewModel(store);
        var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [repo], SelectedRepository = repo, CloseToTray = false
        }));
        var window = new MainWindow(vm, history) { Width = width, Height = width == 760 ? 480 : 720 };
        window.Show();
        try
        {
            await Until(window, () => vm.Log.Rows.Count >= 2);
            var log = window.FindControl<CommitLogView>("CommitLogContent")!.FindControl<ListBox>("LogList")!;
            await Until(window, () => log.GetRealizedContainers().Any(row => Equals(row.DataContext, vm.Log.Rows.First(commit => commit.Commit.Hash == head))));
            var commitRow = log.GetRealizedContainers().Single(row => row.DataContext is CommitRowViewModel commit && commit.Commit.Hash == head);
            var commitPoint = commitRow.TranslatePoint(new Point(commitRow.Bounds.Width / 2, commitRow.Bounds.Height / 2), window)!.Value;
            window.MouseDown(commitPoint, MouseButton.Left);
            window.MouseUp(commitPoint, MouseButton.Left);
            await Until(window, () => vm.Details.Commit?.Hash == head || vm.Details.Error is not null);
            Assert.Null(vm.Details.Error);
            var file = Assert.Single(Assert.Single(vm.Details.Files).Children);
            var details = window.FindControl<CommitDetailsView>("CommitDetailsContent")!;
            var tree = details.FindControl<TreeView>("FilesTree")!;
            await Until(window, () => tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row => ReferenceEquals(row.DataContext, file)));
            var fileRow = tree.GetVisualDescendants().OfType<TreeViewItem>().Single(row => ReferenceEquals(row.DataContext, file));
            tree.SelectedItem = file;
            Assert.True(fileRow.Focus());
            window.KeyPress(Key.F4, RawInputModifiers.None, PhysicalKey.F4, null);
            var committed = Assert.Single(window.OwnedWindows.OfType<DiffWindow>());
            committed.Width = width;
            committed.Height = window.Height;
            var oldList = committed.FindControl<ListBox>("SplitList")!;
            await Until(committed, () => oldList.ContainerFromIndex(1) is not null);
            SelectText(committed, oldList, 1, 0, 6);
            var popup = Assert.Single(committed.OpenedPopups);
            var newList = Assert.Single(popup.Child!.GetVisualDescendants().OfType<MenuItem>(), item => item.IsEffectivelyVisible);
            Assert.Equal("AddCodeQuestionToNew", newList.Name);
            ClickPopupItem(newList);
            await Until(committed, () => history.Current?.Items.Count == 1);
            var first = Assert.Single(history.Lists);
            var original = Assert.Single(first.Items);
            Assert.Equal("before", original.Excerpt);
            Assert.Equal(new QuestionLocation("config.txt", head + "^1", "1"), Assert.Single(original.Locations));
            var committedPanel = committed.FindControl<QuestionsPanel>("QuestionPreview")!;
            Assert.True(committedPanel.IsVisible);
            Assert.True(committedPanel.Bounds.Width > 200);
            DesignSnapshots.Save(committed, "questions", $"commit-{width}.png");
            committed.Close();

            Click(window.FindControl<ToggleButton>("CommitToolButton")!);
            await Until(window, () => vm.CommitPanel.AllFiles.Any(file => file.Change?.Path == "config.txt"));
            window.OpenWorkingDiff(vm.CommitPanel.AllFiles.Single(file => file.Change?.Path == "config.txt"));
            var working = Assert.Single(window.OwnedWindows.OfType<DiffWindow>());
            working.Width = width;
            working.Height = window.Height;
            var workingModel = Assert.IsType<DiffViewModel>(working.DataContext);
            workingModel.SideBySide = false;
            var unified = working.FindControl<ListBox>("UnifiedList")!;
            await Until(working, () => unified.ContainerFromIndex(2) is not null);
            var workingEnd = SelectText(working, unified, 2, 0, 7);
            working.MouseDown(workingEnd, MouseButton.Right);
            working.MouseUp(workingEnd, MouseButton.Right);
            Assert.True(unified.ContextMenu!.IsOpen);
            var add = Assert.Single(unified.ContextMenu.Items.OfType<MenuItem>(), item => item.Name == "AddCodeQuestion");
            Assert.True(add.IsEffectivelyVisible);
            ClickPopupItem(add);
            await Until(working, () => first.Items.Count == 2);
            Assert.Equal("working", first.Items[1].Excerpt);
            Assert.Equal(L.T("image.workingCopy"), Assert.Single(first.Items[1].Locations).Revision);
            working.Close();

            Click(window.FindControl<ToggleButton>("FilesToolButton")!);
            await Until(window, () => vm.ProjectFiles.Rows.Any(row => row.Name == "config.txt"));
            await vm.OpenProjectFileAsync(vm.ProjectFiles.Rows.Single(row => row.Name == "config.txt"));
            var viewer = window.FindControl<FileContentView>("InlineFilePreview")!;
            var lines = viewer.FindControl<ListBox>("LinesList")!;
            await Until(window, () => lines.ContainerFromIndex(0) is not null);
            SelectText(window, lines, 0, 0, 4, lastRow: 1);
            var create = Assert.Single(Assert.Single(window.OpenedPopups).Child!.GetVisualDescendants().OfType<MenuItem>(),
                item => item.Name == "AddCodeQuestionToNew");
            ClickPopupItem(create);
            await Until(window, () => history.Lists.Count == 2);
            var second = history.Current!;
            Assert.NotSame(first, second);
            Assert.Equal(L.T("questions.defaultName", 2), second.Name);
            var fileExcerpt = Assert.Single(second.Items);
            Assert.Equal("working setting\nkeep", fileExcerpt.Excerpt);
            Assert.Equal("config.txt:1-2", Assert.Single(fileExcerpt.Locations).Reference);
            var panel = window.FindControl<QuestionsPanel>("MainQuestions")!;
            Assert.True(panel.IsVisible);
            var picker = panel.FindControl<ComboBox>("QuestionListPicker")!;
            Assert.Same(second, picker.SelectedItem);
            Assert.DoesNotContain(panel.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == second.CreatedLabel || text.Text == second.UpdatedLabel);
            await PickAsync(first);
            Assert.Equal(2, VisibleNotes(panel).Length);
            await PickAsync(second);
            var note = Assert.Single(VisibleNotes(panel));
            note.Focus();
            window.KeyTextInput("Can this be configured?");
            Click(panel.FindControl<Button>("CopyMarkdownButton")!);
            await Until(window, () => panel.FindControl<TextBlock>("ExportStatus")!.IsVisible);
            var markdown = await window.Clipboard!.TryGetTextAsync();
            Assert.StartsWith($"# {second.Name}\n", markdown);
            Assert.Contains("Can this be configured?", markdown);
            Assert.Contains("config.txt:1-2", markdown);
            Assert.Contains("```\nworking setting\nkeep\n```", markdown);
            DesignSnapshots.Save(window, "questions", $"file-{width}.png");

            var options = panel.FindControl<Button>("ListOptionsButton")!;
            ClickAt(options);
            var popupText = Assert.Single(window.OpenedPopups).Child!.GetVisualDescendants().OfType<TextBlock>().ToArray();
            Assert.Contains(popupText, text => text.Text == second.CreatedLabel);
            Assert.Contains(popupText, text => text.Text == second.UpdatedLabel);
            ClickAt(MenuButton(window, "RenameListButton"));
            var rename = Assert.Single(window.OwnedWindows.OfType<BranchInputDialog>());
            rename.FindControl<TextBox>("InputBox")!.Text = "Config review";
            Click(rename.FindControl<Button>("AcceptButton")!);
            await Until(window, () => second.Name == "Config review");
            Assert.True(second.UpdatedAt >= second.CreatedAt);
            ClickAt(options);
            ClickAt(MenuButton(window, "CloseListButton"));
            Assert.Null(history.Current);
            await PickAsync(first);

            ClickAt(window.FindControl<ToggleButton>("QuestionsNavigationButton")!);
            var lists = window.FindControl<ListBox>("QuestionLists")!;
            var editor = window.FindControl<QuestionsPanel>("QuestionsEditor")!;
            await Until(window, () => lists.IsEffectivelyVisible && VisibleNotes(editor).Length == 2);
            Assert.False(panel.IsVisible);
            Assert.Same(first, lists.SelectedItem);
            ClickAt(Assert.IsType<ListBoxItem>(lists.ContainerFromItem(second)));
            await Until(window, () => history.Current == second && VisibleNotes(editor).Length == 1);
            var workspaceNote = Assert.Single(VisibleNotes(editor));
            Assert.Equal("Can this be configured?", workspaceNote.Text);
            workspaceNote.Focus();
            workspaceNote.SelectAll();
            window.KeyTextInput("Where is this configured?");
            ClickAt(Assert.IsType<ListBoxItem>(lists.ContainerFromItem(first)));
            await Until(window, () => history.Current == first);
            ClickAt(Assert.IsType<ListBoxItem>(lists.ContainerFromItem(second)));
            await Until(window, () => history.Current == second && VisibleNotes(editor) is [{ Text: "Where is this configured?" }]);
            DesignSnapshots.Save(window, "questions", $"workspace-{width}.png");

            var restored = new QuestionHistoryViewModel(store);
            Assert.Null(restored.Current);
            Assert.Equal(2, restored.Lists.Count);
            Assert.Equal("Config review", restored.Lists[0].Name);
            Assert.Equal(second.UpdatedAt, restored.Lists[0].UpdatedAt);
            Assert.Equal("Where is this configured?", Assert.Single(restored.Lists[0].Items).Question);
            Assert.Equal(2, restored.Lists[1].Items.Count);

            async Task PickAsync(QuestionListViewModel list)
            {
                ClickAt(picker);
                Assert.True(picker.IsDropDownOpen);
                var index = history.Lists.IndexOf(list);
                await Until(window, () => picker.ContainerFromIndex(index) is ComboBoxItem);
                ClickAt(Assert.IsType<ComboBoxItem>(picker.ContainerFromIndex(index)));
                await Until(window, () => ReferenceEquals(history.Current, list) && !picker.IsDropDownOpen && VisibleNotes(panel).Length == list.Items.Count);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task QuestionsWorkspaceIsAccessibleWithoutAnOpenRepository()
    {
        var history = new QuestionHistoryViewModel();
        history.Add(new QuestionItem("project", [new QuestionLocation("a.txt", "HEAD", "1")], "saved code"), createNew: true);
        history.Current = null;
        var vm = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings { CloseToTray = false }));
        var window = new MainWindow(vm, history) { Width = 760, Height = 480 };
        window.Show();
        try
        {
            await Until(window, () => vm.ShowWelcome);
            ClickAt(window.FindControl<ToggleButton>("QuestionsNavigationButton")!);
            var lists = window.FindControl<ListBox>("QuestionLists")!;
            await Until(window, () => lists.ContainerFromItem(history.Lists[0]) is ListBoxItem);
            Assert.False(vm.ShowWelcome);
            var editor = window.FindControl<QuestionsPanel>("QuestionsEditor")!;
            Assert.False(editor.FindControl<Button>("RetryListSaveButton")!.IsEffectivelyVisible);
            ClickAt(Assert.IsType<ListBoxItem>(lists.ContainerFromItem(history.Lists[0])));
            await Until(window, () => VisibleNotes(editor).Length == 1);
            Assert.Same(history.Lists[0], history.Current);
            history.Current = null;
            DesignSystemTests.Settle(window);
            Assert.False(editor.FindControl<Button>("RetryListSaveButton")!.IsEffectivelyVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(760)]
    [InlineData(1600)]
    public async Task ArchiveAndDeleteAreAvailableFromTheListMenuAndPersist(int width)
    {
        var store = new QuestionHistoryStore(Path.Combine(_root, "history"));
        var history = new QuestionHistoryViewModel(store);
        var location = new QuestionLocation("a.txt", "HEAD", "1");
        history.Add(new QuestionItem("project", [location], "keep"), createNew: true);
        var keep = history.Current!;
        var item = new QuestionItem("project", [location], "archive me") { Question = "Why is this here?" };
        history.Add(item, createNew: true);
        var archived = history.Current!;
        var vm = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings { CloseToTray = false }));
        var window = new MainWindow(vm, history) { Width = width, Height = width == 760 ? 480 : 720 };
        window.Show();
        try
        {
            await Until(window, () => vm.ShowWelcome);
            ClickAt(window.FindControl<Button>("QuestionsToolButton")!);
            var preview = window.FindControl<QuestionsPanel>("MainQuestions")!;
            await Until(window, () => VisibleNotes(preview).Length == 1);
            OpenAction(preview.FindControl<Button>("ListOptionsButton")!, "ArchiveListButton");
            await Until(window, () => history.IsShowingArchive && ReferenceEquals(history.Current, archived));
            DesignSnapshots.Save(window, "questions", $"archive-preview-{width}.png");
            Assert.False(history.CanAppend);
            Assert.True(Assert.Single(VisibleNotes(preview)).IsReadOnly);
            Assert.Same(keep, Assert.Single(history.Lists));
            Assert.Same(archived, Assert.Single(history.ArchivedLists));
            var reloaded = new QuestionHistoryViewModel(store);
            Assert.Equal("Why is this here?", Assert.Single(Assert.Single(reloaded.ArchivedLists).Items).Question);

            var tabs = preview.FindControl<TabStrip>("QuestionPickerTabs")!;
            ClickAt(Assert.IsType<TabStripItem>(tabs.Items[0]));
            await Until(window, () => !history.IsShowingArchive);
            Assert.Null(history.Current);
            Assert.Equal(1, preview.FindControl<ComboBox>("QuestionListPicker")!.ItemCount);

            ClickAt(window.FindControl<ToggleButton>("QuestionsNavigationButton")!);
            var archiveTab = Assert.IsType<TabStripItem>(window.FindControl<TabStrip>("QuestionListTabs")!.Items[1]);
            ClickAt(archiveTab);
            var lists = window.FindControl<ListBox>("QuestionLists")!;
            await Until(window, () => history.IsShowingArchive && lists.ContainerFromItem(archived) is ListBoxItem);
            ClickAt(Assert.IsType<ListBoxItem>(lists.ContainerFromItem(archived)));
            var editor = window.FindControl<QuestionsPanel>("QuestionsEditor")!;
            await Until(window, () => VisibleNotes(editor) is [{ IsReadOnly: true }]);
            Assert.False(editor.FindControl<Button>("ListOptionsButton")!.IsEffectivelyVisible);
            DesignSnapshots.Save(window, "questions", $"archive-rows-{width}.png");
            OpenAction(RowOptions(archived), "RestoreListButton");
            await Until(window, () => !history.IsShowingArchive && VisibleNotes(editor) is [{ IsReadOnly: false }]);
            Assert.Same(archived, history.Current);
            Assert.Empty(new QuestionHistoryViewModel(store).ArchivedLists);

            ClickAt(RowOptions(keep));
            Assert.Same(archived, history.Current);
            Assert.False(MenuButton(window, "CloseListButton").IsEffectivelyVisible);
            var renameAction = MenuButton(window, "RenameListButton");
            DesignSnapshots.Save(TopLevel.GetTopLevel(renameAction)!, "questions", $"row-menu-{width}.png");
            ClickAt(renameAction);
            var rename = Assert.Single(window.OwnedWindows.OfType<BranchInputDialog>());
            var nameInput = rename.FindControl<TextBox>("InputBox")!;
            Assert.Equal(keep.Name, nameInput.Text);
            nameInput.Text = "Other list";
            Click(rename.FindControl<Button>("AcceptButton")!);
            await Until(window, () => keep.Name == "Other list");
            Assert.Same(archived, history.Current);

            OpenAction(RowOptions(archived), "DeleteListButton");
            var confirmation = Assert.Single(window.OwnedWindows.OfType<ConfirmDialog>());
            ClickAt(confirmation.FindControl<Button>("CancelButton")!);
            Assert.Same(archived, history.Current);
            Assert.Equal(2, new QuestionHistoryViewModel(store).Lists.Count);

            OpenAction(RowOptions(archived), "ArchiveListButton");
            await Until(window, () => history.IsShowingArchive && ReferenceEquals(history.Current, archived));
            var interruptedSave = Path.Combine(_root, "history", $"{archived.Id:N}.json.tmp");
            File.WriteAllText(interruptedSave, "interrupted write");
            OpenAction(RowOptions(archived), "DeleteListButton");
            confirmation = Assert.Single(window.OwnedWindows.OfType<ConfirmDialog>());
            DesignSnapshots.Save(confirmation, "questions", $"delete-list-{width}.png");
            ClickAt(confirmation.FindControl<Button>("ConfirmButton")!);
            await Until(window, () => history.Current is null && history.ArchivedLists.Count == 0);
            reloaded = new QuestionHistoryViewModel(store);
            Assert.Empty(reloaded.ArchivedLists);
            Assert.Equal(keep.Id, Assert.Single(reloaded.Lists).Id);
            Assert.False(File.Exists(interruptedSave));

            Button RowOptions(QuestionListViewModel list) => lists.ContainerFromItem(list)!.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Name == "QuestionRowOptions");
        }
        finally { window.Close(); }

        void OpenAction(Button options, string name)
        {
            ClickAt(options);
            ClickAt(MenuButton(window, name));
        }
    }

    [AvaloniaFact]
    public async Task FailedSaveKeepsTheListEditableAndCanBeRetriedFromThePanel()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "history");
        File.WriteAllText(path, "Blocks creation of the history directory");
        var store = new QuestionHistoryStore(path);
        var history = new QuestionHistoryViewModel(store);
        var panel = new QuestionsPanel { Questions = history };
        var window = new Window { Content = panel, Width = 300, Height = 480 };
        window.Show();
        try
        {
            var item = new QuestionItem("project", [new QuestionLocation("a.txt", "HEAD", "1")], "excerpt") { Question = "Keep this note" };
            panel.Add(item, createNew: true);
            var list = history.Current!;
            var retry = panel.FindControl<Button>("RetryListSaveButton")!;
            await Until(window, () => retry.IsEffectivelyVisible);
            Assert.True(list.SaveFailed);
            Assert.Equal("Keep this note", Assert.Single(VisibleNotes(panel)).Text);
            DesignSnapshots.Save(window, "questions", "retry-list-save.png");

            File.Delete(path);
            Directory.CreateDirectory(Path.Combine(path, $"{list.Id:N}.json.tmp"));
            ClickAt(retry);
            await Until(window, () => !retry.IsEffectivelyVisible);
            Assert.False(list.SaveFailed);
            Assert.Equal("Keep this note", Assert.Single(Assert.Single(store.Load()).Items).Question);
            Assert.Empty(Directory.EnumerateFiles(path, "*.tmp"));
        }
        finally { window.Close(); }
    }

    [Fact]
    public async Task MarkdownCanBeWrittenToANonSeekableDestination()
    {
        using var output = new NonSeekableStream();
        const string markdown = "# Заметки\n\n## 1\n";

        Assert.False(output.CanSeek);
        await QuestionsPanel.WriteMarkdownAsync(output, markdown);

        Assert.Equal(markdown, Encoding.UTF8.GetString(output.ToArray()));
    }

    private sealed class NonSeekableStream : MemoryStream
    {
        public override bool CanSeek => false;
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    [Fact]
    public void ListsSavedBeforeArchivingWasAddedLoadAsActive()
    {
        Directory.CreateDirectory(_root);
        var id = Guid.NewGuid();
        var saved = new
        {
            Id = id,
            Name = "Вопросы 1",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            Items = new[] { new QuestionRecord("project", [new QuestionLocation("a.txt", "HEAD", "1")], "code", "question") }
        };
        File.WriteAllText(Path.Combine(_root, $"{id:N}.json"), System.Text.Json.JsonSerializer.Serialize(saved));

        var history = new QuestionHistoryViewModel(new QuestionHistoryStore(_root));
        Assert.Empty(history.ArchivedLists);
        var list = Assert.Single(history.Lists);
        Assert.Equal(id, list.Id);
        Assert.Equal(saved.Name, list.Name);
        Assert.Equal("question", Assert.Single(list.Items).Question);
    }

    [AvaloniaFact]
    public async Task SidebarRevealsOlderListsAndTogglesWithKeyboard()
    {
        var history = new QuestionHistoryViewModel();
        for (var index = 0; index < 6; index++)
            history.Add(new QuestionItem("repo", [], $"code {index}"), true, _root);
        var vm = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings { CloseToTray = false }));
        var window = new MainWindow(vm, history);
        window.Show();
        try
        {
            await Until(window, () => vm.ShowWelcome);
            ClickAt(window.FindControl<ToggleButton>("QuestionsNavigationButton")!);
            var rows = window.FindControl<ListBox>("QuestionLists")!;
            var more = Assert.Single(history.NavigationRows.OfType<MoreQuestionLists>());
            await Until(window, () => rows.ContainerFromItem(more) is ListBoxItem);
            ClickAt(rows.ContainerFromItem(more)!.GetVisualDescendants().OfType<Button>().Single());
            var oldest = history.Lists[^1];
            await Until(window, () => rows.ContainerFromItem(oldest) is ListBoxItem);
            ClickAt(rows.ContainerFromItem(oldest)!);
            Assert.Same(oldest, history.Current);
            rows.SelectedIndex = 0;
            rows.Focus();
            window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            await Until(window, () => rows.ItemCount == 1);
            var header = Assert.Single(history.NavigationRows.OfType<QuestionGroup>());
            Assert.False(header.Expanded);
            Assert.Same(oldest, history.Current);
            ClickAt(rows.ContainerFromItem(header)!.GetVisualDescendants().OfType<Button>().Single());
            await Until(window, () => rows.ItemCount == 7);
            Assert.Same(oldest, history.Current);
            Assert.Same(oldest, rows.SelectedItem);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ProjectGroupsKeepTheirIdentityAndRevealOlderLists()
    {
        var history = new QuestionHistoryViewModel();
        var one = Path.Combine(_root, "one", "shop");
        var two = Path.Combine(_root, "two", "shop");
        history.SelectProject(one);
        for (var i = 0; i < 7; i++)
            history.Add(new QuestionItem("", [], "") { Question = $"Entry {i}" }, true);
        var oldest = history.Lists[^1];
        history.SelectProject(two);
        history.Add(new QuestionItem("", [], "") { Question = "Another shop" }, true);
        var groups = history.NavigationRows.OfType<QuestionGroup>().ToList();
        Assert.Equal([two, one], groups.Select(group => group.Path));
        Assert.NotEqual(groups[0].Label, groups[1].Label);
        Assert.Equal(6, history.NavigationRows.OfType<QuestionListViewModel>().Count());
        var more = Assert.Single(history.NavigationRows.OfType<MoreQuestionLists>());
        history.ShowMore(more.Path);
        Assert.Contains(oldest, history.NavigationRows);
        history.ToggleGroup(groups[1]);
        Assert.DoesNotContain(oldest, history.NavigationRows);
        history.Current = oldest;
        Assert.Contains(oldest, history.NavigationRows);
        Assert.Equal(two, history.ProjectPath);
        Assert.Equal(one, oldest.ProjectPath);
    }

    [AvaloniaTheory]
    [InlineData(760)]
    [InlineData(1360)]
    public async Task ProjectNoteStartsWithoutCodeAndCanIncludeCodeLater(int width)
    {
        var store = new QuestionHistoryStore(_root);
        var history = new QuestionHistoryViewModel(store);
        var project = Path.Combine(_root, "branches");
        var vm = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings { CloseToTray = false }));
        var window = new MainWindow(vm, history) { Width = width, Height = width == 760 ? 480 : 720 };
        window.Show();
        try
        {
            await Until(window, () => vm.ShowWelcome);
            ClickAt(window.FindControl<ToggleButton>("QuestionsNavigationButton")!);
            var editor = window.FindControl<QuestionsPanel>("QuestionsEditor")!;
            var create = editor.FindControl<Button>("NewQuestionList")!;
            history.SelectProject(project);
            ClickAt(create);
            await Until(window, () => VisibleNotes(editor) is [{ IsFocused: true }]);
            Assert.Empty(store.Load());
            history.Current = null;
            Assert.Empty(history.Lists);
            ClickAt(create);
            await Until(window, () => VisibleNotes(editor) is [{ IsFocused: true }]);
            window.KeyTextInput("Check release packages");
            await Until(window, () => history.Current?.Name == "Check release packages");
            var list = history.Current!;
            var location = new QuestionLocation("scripts/package.py", "HEAD", "15");
            editor.Add(new QuestionItem("branches", [location], "build_archive()") { Question = "Include the installer" }, false);
            ClickAt(editor.FindControl<Button>("AddQuestionText")!);
            await Until(window, () => VisibleNotes(editor) is [_, _, { IsFocused: true }]);
            window.KeyTextInput("Check all six files");
            history.Flush();
            var reloaded = Assert.Single(new QuestionHistoryViewModel(store).Lists);
            Assert.Equal(project, reloaded.ProjectPath);
            Assert.Equal(3, reloaded.Items.Count);
            Assert.Equal("Check all six files", reloaded.Items[2].Question);
            Assert.Equal(list.Name, reloaded.Name);
            Assert.DoesNotContain(_root, reloaded.ToMarkdown());
            Assert.True(history.SetArchived(list, true));
            Assert.True(history.SetArchived(list, false));
            Assert.Equal(project, list.ProjectPath);
            history.Add(new QuestionItem("nested", [location], "build_archive()"), true, Path.Combine(_root, "tools"));
            history.Current = list;
            await Until(window, () => VisibleNotes(editor).Length == 3);
            DesignSystemTests.Settle(window);
            DesignSnapshots.Save(window, "questions", $"project-notes-{width}.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void PreviewKeepsSourceProjectAndLegacyListsCanBeAssigned()
    {
        var store = new QuestionHistoryStore(_root);
        var history = new QuestionHistoryViewModel(store);
        history.Add(new QuestionItem("nested", [], "code"), true);
        var old = history.Current!;
        Assert.Null(old.ProjectPath);
        var source = Path.Combine(_root, "source");
        var other = Path.Combine(_root, "other");
        history.SelectProject(source);
        var panel = new QuestionsPanel { Questions = history };
        panel.CaptureProject(source);
        history.SelectProject(other);
        panel.Add(new QuestionItem("nested", [], "code"), true);
        Assert.Equal(source, history.Current!.ProjectPath);
        history.AssignToProject(old, other);
        Assert.Equal(other, new QuestionHistoryViewModel(store).Lists.Single(list => list.Id == old.Id).ProjectPath);
    }

    [Fact]
    public void TextAndCodeShareOneMarkdownListWithoutEmptyCodeBlocks()
    {
        var history = new QuestionHistoryViewModel();
        history.Add(new QuestionItem("", [], "") { Question = "Plan the release" }, true);
        history.Add(new QuestionItem("repo", [new QuestionLocation("a.cs", "HEAD", "4")], "return value;"), false);
        var markdown = history.Current!.ToMarkdown();
        Assert.Contains("Plan the release", markdown);
        Assert.Contains("a.cs:4", markdown);
        Assert.Equal(2, markdown.Split("```").Length - 1);
    }

    [Fact]
    public void MarkdownKeepsCodeFencesAndSeparateLineRanges()
    {
        var history = new QuestionHistoryViewModel();
        var location = QuestionLocation.FromLines("docs/spec`draft.md", "abcdef01", [2, 3, 19])!;
        history.Add(new QuestionItem("project", [location], "```cs\nvalue;\n```"), createNew: true);

        var markdown = history.Current!.ToMarkdown();
        Assert.Contains("`` docs/spec`draft.md:2-3, 19 ``", markdown);
        Assert.Contains("````\n```cs\nvalue;\n```\n````", markdown);
    }

    private static Point SelectText(Window window, ListBox list, int row, int column, int endOffset, int? lastRow = null)
    {
        var start = PointAt(row, 0);
        var end = PointAt(lastRow ?? row, endOffset);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        window.UpdateLayout();
        return end;

        Point PointAt(int index, int offset)
        {
            var code = list.ContainerFromIndex(index)!.GetVisualDescendants().OfType<CodeText>().Single(code => code.SelectionColumn == column);
            return code.TranslatePoint(new Point(code.TextLayout.HitTestTextPosition(offset).X + 0.1, code.Bounds.Height / 2), window)!.Value;
        }
    }

    private static TextBox[] VisibleNotes(QuestionsPanel panel) =>
        panel.GetVisualDescendants().OfType<TextBox>().Where(note => note.IsEffectivelyVisible).ToArray();

    private static Button MenuButton(Window window, string name) => Assert.Single(window.OpenedPopups
        .SelectMany(popup => popup.Child!.GetVisualDescendants().OfType<Button>()), button => button.Name == name);

    private static void ClickPopupItem(MenuItem item) => ClickAt(item);

    private static void ClickAt(Control item)
    {
        var surface = TopLevel.GetTopLevel(item)!;
        surface.UpdateLayout();
        var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), surface)!.Value;
        surface.MouseDown(point, MouseButton.Left);
        surface.MouseUp(point, MouseButton.Left);
    }

    private static void Click(Button button)
    {
        button.Focus();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task Until(Window window, Func<bool> ready)
    {
        for (var i = 0; i < 300; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            if (ready()) return;
            await Task.Delay(10);
        }
        Assert.True(ready());
    }
}
