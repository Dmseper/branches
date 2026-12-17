using Avalonia;
using Branches.App.Styles;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Localization;

namespace Branches.App.Views;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private readonly FilePreviewWindows _filePreviews;
    private readonly Action<string> _restartProcess;
    private readonly DispatcherTimer _operationToastTimer = new();
    private bool _initialized;

    public MainWindow() : this(new MainWindowViewModel(new GitService(), new JsonSettingsService())) { }

    public MainWindow(MainWindowViewModel viewModel) : this(viewModel, RestartProcess) { }

    internal MainWindow(MainWindowViewModel viewModel, QuestionHistoryViewModel questions) : this(viewModel, RestartProcess, questions) { }

    internal MainWindow(MainWindowViewModel viewModel, Action<string> restartProcess, QuestionHistoryViewModel? questions = null)
    {
        InitializeComponent();
        VirtualRowNavigation.Attach(ConflictRows);
        ExtendIntoTitleBar();
        _viewModel = viewModel;
        _restartProcess = restartProcess;
        _filePreviews = new FilePreviewWindows(this, () => _viewModel.FileViewing) { Questions = questions ?? new() };
        _filePreviews.Questions.SelectProject(viewModel.SelectedRepository?.Path);
        MainQuestions.Questions = _filePreviews.Questions;
        QuestionsEditor.Questions = _filePreviews.Questions;
        QuestionsNavigation.DataContext = _filePreviews.Questions;
        MultiSelection.Attach(QuestionLists, () => string.Join(Environment.NewLine,
            MultiSelection.Ordered<QuestionListViewModel>(QuestionLists).Select(list => list.ToMarkdown())), "common.copy");
        QuestionLists.AddHandler(KeyDownEvent, OnQuestionRowKeyDown, RoutingStrategies.Tunnel);
        MainQuestions.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            ApplyLayout();
            ApplyTerminalLayout();
        };
        DataContext = viewModel;
        Opened += OnOpened;
        Activated += OnActivated;
        Deactivated += (_, _) => _viewModel.SetWindowActive(false);
        // Tunnel: TreeView marks Enter as handled itself, so the key never reaches the window's bubbling handler.
        AddHandler(KeyDownEvent, OnWindowKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        BranchTreeContent.Attach(viewModel, this);
        // Flyout content is outside the window's visual tree, so set its data context explicitly.
        RepoPanel.DataContext = viewModel;
        OperationJournal.DataContext = viewModel.Notifications;
        _operationToastTimer.Tick += (_, _) => viewModel.Notifications.DismissToastCommand.Execute(null);
        viewModel.Notifications.PropertyChanged += OnNotificationsChanged;
        RestartOperationToastTimer();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.SelectedRepository))
                _filePreviews.Questions.SelectProject(viewModel.SelectedRepository?.Path);
            if (e.PropertyName is nameof(MainWindowViewModel.IncomingCommitCount) or nameof(MainWindowViewModel.CurrentBranchLabel))
                ApplyBranchHints();
            if (e.PropertyName == nameof(MainWindowViewModel.HasUnpushedCommits)) CommitPanelView.HasUnpushedCommits = viewModel.HasUnpushedCommits;
            if (e.PropertyName == nameof(MainWindowViewModel.CanPushFromCommit)) CommitPanelView.CanPush = viewModel.CanPushFromCommit;
            if (e.PropertyName == nameof(MainWindowViewModel.FileViewing))
            {
                CommitPanelView.FileViewing = viewModel.FileViewing;
                StashPanelView.FileViewing = viewModel.FileViewing;
            }
            if (e.PropertyName is nameof(MainWindowViewModel.BranchesPanelVisible) or nameof(MainWindowViewModel.DetailsPanelVisible) or nameof(MainWindowViewModel.ShowCommitLog)) ApplyLayout();
            if (e.PropertyName == nameof(MainWindowViewModel.IsQuestionsMode))
            {
                if (viewModel.IsQuestionsMode)
                {
                    if (MainQuestions.IsVisible) MainQuestions.Hide();
                    _filePreviews.Questions.RefreshGroups(_filePreviews.Questions.Current);
                }
                ApplyTerminalLayout();
            }
        };
        CommitLogContent.Attach(viewModel, this);
        SizeChanged += (_, _) => ApplyLayout();
        SizeChanged += (_, _) => { if (BranchWidgetPopup.IsOpen) UpdateBranchWidgetSize(); };
        SizeChanged += (_, _) => BannerScroll.MaxHeight = Math.Max(0, ClientSize.Height * 0.35);
        CommitDetailsContent.Attach(viewModel, _filePreviews, Guard, GuardAsync);
        DetailsPanel.SizeChanged += (_, e) => CommitDetailsContent.UpdateMetadataHeight(e.NewSize.Height);
        viewModel.LocalChangesPrompt = PromptLocalChangesAsync;
        viewModel.UnmergedDeletePrompt = PromptUnmergedDeleteAsync;
        viewModel.RollbackPrompt = PromptRollbackAsync;
        viewModel.MergeEditor = merge => new MergeWindow(merge).ShowDialog(this);
        CommitPanelView.Attach(this);
        CommitPanelView.CanPush = viewModel.CanPushFromCommit;
        CommitPanelView.HasUnpushedCommits = viewModel.HasUnpushedCommits;
        CommitPanelView.FileViewing = viewModel.FileViewing;
        StashPanelView.Attach(this);
        StashPanelView.FileViewing = viewModel.FileViewing;
        StartChangesTimer();
        Closed += (_, _) =>
        {
            _changesTimer?.Stop();
            _operationToastTimer.Stop();
            viewModel.Notifications.PropertyChanged -= OnNotificationsChanged;
            _viewModel.CloseRepositoryWatchers();
        };
        Closing += OnClosingToTray;
        WireProjectFiles();
        WireTerminal();
        Closing += OnClosingWithQuestions;
    }

    private void OnNotificationsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OperationNotificationsViewModel.Toast)) RestartOperationToastTimer();
    }

    private void RestartOperationToastTimer()
    {
        _operationToastTimer.Stop();
        if (_viewModel.Notifications.Toast is not { } toast) return;
        _operationToastTimer.Interval = TimeSpan.FromSeconds(toast.IsError ? 9 : 5);
        _operationToastTimer.Start();
    }

    /// <summary>A tray icon exists (Windows): closing the window may hide it there instead of quitting the application.</summary>
    public bool HidesToTray { get; set; }

    private void OnClosingToTray(object? sender, WindowClosingEventArgs e)
    {
        // Exit from the tray menu, restart, and Windows shutdown actually close the window.
        if (!HidesToTray || !_viewModel.CloseToTray || e.CloseReason != WindowCloseReason.WindowClosing) return;
        e.Cancel = true;
        Hide();
    }

    /// <summary>Brings the window to the front when restored from the tray or when the application is launched again.</summary>
    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>
    /// The toolbar becomes the title bar: Windows system buttons remain on the right, while macOS traffic lights are on the left,
    /// so space is reserved for them. Linux window managers draw decorations differently, so the system title bar remains there.
    /// </summary>
    private void ExtendIntoTitleBar()
    {
        if (!Platform.OsPlatform.IsWindows && !Platform.OsPlatform.IsMac) return;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 44;
        TitleBar.Padding = DesignResources.Get<Thickness>(Platform.OsPlatform.IsMac ? "TitleBarMacPadding" : "TitleBarWindowsPadding");
    }

    /// <summary>
    /// Avalonia draws Windows caption buttons using <c>Styles/WindowDecorations.axaml</c>: minimize, maximize, and
    /// close, each 40 px wide with 2 px gaps and an 8 px edge inset matching the panels below. Toolbar padding adds that width, the 8 px inset, and an 8 px gap.
    /// </summary>
    internal const double CaptionButtonsWidth = 3 * 40 + 2 * 2;

    /// <summary>
    /// Applies the saved layout to the grid: panel widths and visibility. In a narrow window, panels shrink
    /// (right first, then left, down to their minimums) to preserve the log's width; saved widths stay unchanged.
    /// </summary>
    private void ApplyLayout()
    {
        var toolbarWidth = ClientSize.Width - TitleBar.Padding.Left - TitleBar.Padding.Right;
        NewBranchLabel.IsVisible = QuestionsLabel.IsVisible = toolbarWidth >= 920;
        RepositoryLabel.MaxWidth = Math.Clamp(toolbarWidth * 0.16, 72, 240);
        MainQuestions.Width = Math.Min(DesignResources.Get<double>("QuestionPanelMaxWidth"), ClientSize.Width * 0.35);
        var contentWidth = ClientSize.Width - (MainQuestions.IsVisible ? MainQuestions.Width : 0);
        var branchesVisible = _viewModel.BranchesPanelVisible;
        var splitter = DesignResources.Get<double>("SplitterSize");
        var chrome = DesignResources.Get<double>("RailWidth") + ContentGrid.Margin.Left + ContentGrid.Margin.Right
            + (branchesVisible ? splitter : 0);
        var minLog = DesignResources.Get<double>("LogMinWidth");
        var branchMinimum = branchesVisible ? LayoutSettings.MinPanelWidth : 0;
        var detailsFit = !MainQuestions.IsVisible || contentWidth >= chrome + branchMinimum + splitter + LayoutSettings.MinPanelWidth + minLog;
        DetailsToolButton.IsVisible = _viewModel.ShowCommitLog && detailsFit;
        var detailsVisible = _viewModel.DetailsPanelVisible && DetailsToolButton.IsVisible;
        var branches = branchesVisible ? _viewModel.BranchesPanelWidth : 0;
        var details = detailsVisible ? _viewModel.DetailsPanelWidth : 0;

        if (detailsVisible) chrome += splitter;
        if (contentWidth > 0)
        {
            var panelMinimums = branchMinimum + (detailsVisible ? LayoutSettings.MinPanelWidth : 0);
            minLog = Math.Min(minLog, Math.Max(0, contentWidth - chrome - panelMinimums));
        }
        // The splitters constrain columns. A minimum on the card alone lets it overlap adjacent columns during a drag.
        ContentGrid.ColumnDefinitions[3].MinWidth = minLog;
        var available = contentWidth - chrome - minLog;
        if (contentWidth > 0 && branches + details > available)
        {
            var excess = branches + details - available;
            var fromDetails = Math.Min(excess, Math.Max(0, details - LayoutSettings.MinPanelWidth));
            details -= fromDetails;
            excess -= fromDetails;
            branches -= Math.Min(excess, Math.Max(0, branches - LayoutSettings.MinPanelWidth));
        }

        var column = ContentGrid.ColumnDefinitions[1];
        BranchesPanel.IsVisible = branchesVisible;
        BranchesSplitter.IsVisible = branchesVisible;
        column.MinWidth = branchesVisible ? LayoutSettings.MinPanelWidth : 0;
        column.Width = new GridLength(branches);

        var detailsColumn = ContentGrid.ColumnDefinitions[5];
        DetailsPanel.IsVisible = detailsVisible;
        DetailsSplitter.IsVisible = detailsVisible;
        detailsColumn.MinWidth = detailsVisible ? LayoutSettings.MinPanelWidth : 0;
        detailsColumn.Width = new GridLength(details);
    }

    private void QuestionsTool_Click(object? sender, RoutedEventArgs e) => MainQuestions.Toggle();

    private void QuestionsNavigation_Click(object? sender, RoutedEventArgs e) => _viewModel.ToggleLeftPanel(LeftPanelMode.Questions);

    private void OnQuestionRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Source is Button) return;
        var history = _filePreviews.Questions;
        switch (QuestionLists.SelectedItem)
        {
            case QuestionGroup group when e.Key is Key.Enter or Key.Space ||
                e.Key == (group.Expanded ? Key.Left : Key.Right):
                history.ToggleGroup(group);
                break;
            case MoreQuestionLists more when e.Key is Key.Enter or Key.Space:
                history.ShowMore(more.Path);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void QuestionSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { Selection.Count: 1, SelectedItem: QuestionListViewModel list })
            _filePreviews.Questions.Current = list;
    }

    private void ToggleQuestionGroup_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: QuestionGroup group }) _filePreviews.Questions.ToggleGroup(group);
    }

    private void MoreQuestionLists_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: MoreQuestionLists more }) _filePreviews.Questions.ShowMore(more.Path);
    }

    private void QuestionRowOptions_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: QuestionListViewModel list } anchor) QuestionsEditor.OpenListOptions(anchor, list);
    }

    private void BranchesSplitter_DragCompleted(object? sender, Avalonia.Input.VectorEventArgs e)
    {
        var width = ContentGrid.ColumnDefinitions[1].ActualWidth;
        if (width > 0) _viewModel.BranchesPanelWidth = width;
    }

    private void RepositoryList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems is not [RepositoryItemViewModel repository] || ReferenceEquals(_viewModel.SelectedRepository, repository)) return;
        RepoButton.Flyout?.Hide();
        // The selection reorders the list, so let Avalonia finish applying the current selection first.
        Dispatcher.UIThread.Post(async () => await GuardAsync(async () =>
        {
            await _viewModel.SelectRepositoryAsync(repository);
            RepositoryList.SelectedItem = _viewModel.SelectedRepository;
        }));
    }

    private async void ToggleRepositoryPin_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (sender is not Control { DataContext: RepositoryItemViewModel repository }) return;
        var saving = _viewModel.ToggleRepositoryPinAsync(repository);
        RepositoryList.SelectedItem = _viewModel.SelectedRepository;
        await saving;
    });

    private void RemoveRepository_Click(object? sender, RoutedEventArgs e) => RepoButton.Flyout?.Hide();

    private async void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        await GuardAsync(_viewModel.InitializeAsync);
        ApplyKeyHints();
        ApplyLayout();
        _initialized = true;
    }

    private async void OnActivated(object? sender, EventArgs e)
    {
        _viewModel.SetWindowActive(true);
        if (_initialized) await GuardAsync(_viewModel.RefreshSilentAsync);
    }

    /// <summary>Start the picker near the current repository: neighboring projects usually share its parent directory.</summary>
    private async void AddRepository_Click(object? sender, RoutedEventArgs e) =>
        await GuardAsync(() => PickRepositoryAsync(_viewModel.SelectedRepository?.Path is { } current ? Path.GetDirectoryName(PathUtil.TrimSeparators(current)) : null));

    private async Task PickRepositoryAsync(string? startFolder)
    {
        RepoButton.Flyout?.Hide();
        var options = new FolderPickerOpenOptions { Title = L.T("main.selectGitRepository"), AllowMultiple = false };
        if (!string.IsNullOrEmpty(startFolder)) options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(startFolder);
        var folders = await StorageProvider.OpenFolderPickerAsync(options);
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (path is not null) await _viewModel.AddRepositoryAsync(path);
    }

    /// <summary>Add from WSL: Ubuntu… items correspond to installed distributions; the folder picker opens directly in the home directory.</summary>
    private void RepoFlyout_Opened(object? sender, EventArgs e)
    {
        WslPanel.Children.Clear();
        foreach (var distro in WslDistributions.List())
        {
            var button = new Button { Content = L.T("main.addRepositoryFromWsl", distro) };
            button.Classes.Add("flat");
            button.Classes.Add("menu");
            // The first access to \\wsl.localhost starts the distribution and may take several seconds; keep it off the UI thread.
            button.Click += async (_, _) => await GuardAsync(async () => await PickRepositoryAsync(await Task.Run(() => WslDistributions.StartFolder(distro))));
            WslPanel.Children.Add(button);
        }
    }

    private async void AddRepositoryByPath_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        RepoButton.Flyout?.Hide();
        var suggestions = WslDistributions.List().Select(WslDistributions.RootPath).ToList();
        if (await new PathInputDialog(suggestions).ShowDialog<string?>(this) is { } path) await _viewModel.AddRepositoryAsync(path);
    });

    private void OpenInExplorer_Click(object? sender, RoutedEventArgs e) =>
        Guard(() => { if (_viewModel.SelectedRepository is { } repo) ShellLauncher.OpenFolder(repo.Path); });

    private void BranchPopup_Click(object? sender, RoutedEventArgs e) => Guard(OpenBranchWidget);

    // ---- Commit context menu ----

    private CommitInfo? SingleCommit => _viewModel.SelectedCommits is { Count: 1 } commits ? commits[0] : null;

    /// <summary>Repository of the selected commits (commit actions in a project run in this repository).</summary>
    private string? CommitsRepository => _viewModel.SelectedCommitsRepository;

    internal async void LogPatch_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        var commits = _viewModel.SelectedCommits;
        if (commits.Count == 0) return;
        var suggested = commits.Count == 1 ? $"{commits[0].ShortHash}-{SafeFileName(commits[0].Subject)}.patch" : $"{commits.Count}-commits.patch";
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("main.savePatch"),
            SuggestedFileName = suggested,
            DefaultExtension = "patch",
            FileTypeChoices = [new FilePickerFileType(L.T("main.gitPatch")) { Patterns = ["*.patch", "*.diff"] }]
        });
        if (file is null) return;

        var text = await _viewModel.CreatePatchAsync(commits, CommitsRepository);
        if (text is null) return;
        // git am reads the patch: UTF-8 without a BOM, preserving line endings.
        var utf8 = new System.Text.UTF8Encoding(false);
        if (file.TryGetLocalPath() is { } localPath)
        {
            await File.WriteAllTextAsync(localPath, text, utf8);
        }
        else
        {
            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await stream.WriteAsync(utf8.GetBytes(text));
        }
    });

    private static string SafeFileName(string subject)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(subject.Select(c => invalid.Contains(c) || char.IsWhiteSpace(c) ? '-' : c).ToArray()).Trim('-', '.');
        return cleaned.Length == 0 ? "commit" : cleaned.Length > 50 ? cleaned[..50] : cleaned;
    }

    internal async void LogCherryPick_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => _viewModel.CherryPickAsync(_viewModel.SelectedCommits, CommitsRepository));

    internal async void LogRevert_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => _viewModel.RevertAsync(_viewModel.SelectedCommits, CommitsRepository));

    internal async void LogReset_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (SingleCommit is not { } commit) return;
        var repository = CommitsRepository;
        var preview = await _viewModel.LoadResetPreviewAsync(commit.Hash, repository);
        if (preview is null) return;

        var lines = new List<string>();
        if (preview.Dropped.Count > 0)
        {
            lines.Add(L.T("main.commitsLeaveBranch", preview.Dropped.Count, (preview.IsTruncated ? "+" : "")));
            lines.AddRange(preview.Dropped.Select(c => $"  {c.ShortHash}  {c.Subject}"));
        }
        if (preview.UncommittedFiles.Count > 0)
        {
            if (lines.Count > 0) lines.Add("");
            lines.Add(L.T("main.filesUncommittedChanges", preview.UncommittedFiles.Count));
            lines.AddRange(preview.UncommittedFiles.Select(f => "  " + f));
        }

        var current = _viewModel.CurrentBranchFor(repository) ?? "HEAD";
        var choice = await new ChoiceDialog(L.T("main.resetCurrentBranch"),
            L.T("main.resetNNsoftOnly", current, commit.ShortHash, commit.Subject),
            ["Soft", "Mixed", "Hard", "Keep"], lines.Count > 0 ? string.Join('\n', lines) : null).ChooseAsync(this);
        if (choice < 0) return;

        var mode = choice switch { 0 => ResetMode.Soft, 1 => ResetMode.Mixed, 2 => ResetMode.Hard, _ => ResetMode.Keep };
        if (mode == ResetMode.Hard)
        {
            var warning = preview.UncommittedFiles.Count > 0
                ? L.T("main.hardResetPermanentlyOverwrite", preview.UncommittedFiles.Count)
                : L.T("main.workingTreeNoUncommitted");
            var confirmed = await new ConfirmDialog("Hard reset",
                L.T("main.ncommitsRemovedBranchThey", warning, preview.Dropped.Count, (preview.IsTruncated ? "+" : "")),
                L.T("main.resetPermanently"), danger: true).ShowDialog<bool>(this);
            if (!confirmed) return;
        }
        await _viewModel.ResetAsync(commit.Hash, mode, repository, preview);
    });

    internal async void LogCheckoutRevision_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (SingleCommit is not { } commit) return;
        var confirmed = await new ConfirmDialog(L.T("main.checkoutRevisionTitle"),
            L.T("main.headDetachedBranchPoint", commit.ShortHash), L.T("common.checkout")).ShowDialog<bool>(this);
        if (confirmed) await _viewModel.CheckoutRevisionAsync(commit.Hash, CommitsRepository);
    });

    internal async void LogNewBranch_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (SingleCommit is not { } commit) return;
        var dialog = new BranchInputDialog(L.T("common.newBranch"), L.T("main.newBranchName", commit.ShortHash), L.T("common.create"),
            showCheckout: true, validator: _viewModel.ValidateBranchNameAsync);
        var result = await dialog.ShowDialog<BranchInputResult?>(this);
        if (result is not null && (CommitsRepository ?? _viewModel.PrimaryPath) is { } repository)
            await _viewModel.CreateBranchInAsync(result.Value.Text, result.Value.Checkout, [(repository, commit.Hash)]);
    });

    internal async void LogNewTag_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (SingleCommit is not { } commit) return;
        var repository = CommitsRepository;
        var result = await new TagDialog(L.T("common.hashAndSubject", commit.ShortHash, commit.Subject), name => _viewModel.ValidateTagNameAsync(name, repository)).ShowDialog<TagInputResult?>(this);
        if (result is { } tag) await _viewModel.CreateTagAsync(tag.Name, commit.Hash, tag.Message, repository);
    });

    internal async void LogCompareLocal_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (SingleCommit is not { } commit) return;
        var repository = CommitsRepository;
        var changes = await _viewModel.LoadWorkingTreeChangesAsync(commit.Hash, repository);
        if (changes is { } c && _viewModel.CreateWorkingTreeView(commit.ShortHash, c.Files, c.Hash, repository, GoToProjectFileAsync) is { } view)
            new CompareWindow(view, _filePreviews).Show(this);
    });

    internal async void LogShowTree_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (SingleCommit is not { } commit) return;
        var repository = CommitsRepository;
        var files = await _viewModel.LoadRevisionFilesAsync(commit.Hash, repository);
        if (files is null) return;
        new RevisionFilesWindow($"{commit.ShortHash} · {commit.Subject}", L.T("main.revisionTreeDoubleClick", L.Files(files.Count)),
            files, path => _viewModel.CreateRevisionFileView(commit.Hash, path, repository), _filePreviews).Show(this);
    });

    /// <summary>
    /// Executes the command assigned to a keyboard shortcut in settings. Shortcuts without modifiers are not intercepted in input fields,
    /// since binding an ordinary key would interfere with typing.
    /// </summary>
    private bool TryRunKeyCommand(KeyEventArgs e)
    {
        var command = _viewModel.Keys.Match(e);
        if (command is null) return false;
        if (KeyCommand.IsTerminalCommand(command)) return RunTerminalCommand(command);
        // In the terminal, keys belong to the running program (Ctrl+K, Ctrl+T, and F5 are its shortcuts, not Branches commands).
        if (TerminalHasFocus) return false;
        var isFunctionKey = e.Key is >= Key.F1 and <= Key.F24;
        if (e.Source is TextBox && !isFunctionKey && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0) return false;

        switch (command)
        {
            case KeyCommand.Find:
                _ = GuardAsync(OpenProjectSearchAsync);
                return true;
            case KeyCommand.Refresh:
                if (_viewModel.RefreshCommand.CanExecute(null)) _viewModel.RefreshCommand.Execute(null);
                return true;
            case KeyCommand.Update:
                if (_viewModel.UpdateCommand.CanExecute(null)) _viewModel.UpdateCommand.Execute(null);
                return true;
            case KeyCommand.Fetch:
                if (_viewModel.FetchCommand.CanExecute(null)) _viewModel.FetchCommand.Execute(null);
                return true;
            case KeyCommand.Push:
                PushCurrent_Click(null, e);
                return true;
            case KeyCommand.Commit:
                _viewModel.ShowCommitPanel();
                Avalonia.Threading.Dispatcher.UIThread.Post(() => CommitPanelView.MessageBox.Focus(), Avalonia.Threading.DispatcherPriority.Input);
                return true;
            case KeyCommand.BranchPopup:
                BranchPopup_Click(null, e);
                return true;
            case KeyCommand.NewBranch:
                if (_viewModel.HasCommits) CreateBranch_Click(null, e);
                return true;
            case KeyCommand.Settings:
                Settings_Click(null, e);
                return true;
            default:
                return false;
        }
    }

    private void ApplyBranchHints()
    {
        var update = WithKey(L.T("main.updateFetchBringChanges"), KeyCommand.Update);
        if (_viewModel.IncomingCommitCount > 0)
            update += Environment.NewLine + L.T("branchTree.behindUpstream", _viewModel.IncomingCommitCount);
        ToolTip.SetTip(UpdateButton, update);
        Avalonia.Automation.AutomationProperties.SetName(UpdateButton, update);
        var branch = WithKey(L.T("common.quickBranchList"), KeyCommand.BranchPopup);
        ToolTip.SetTip(BranchButton, branch + Environment.NewLine +
            (_viewModel.IsMultiRepository ? _viewModel.CurrentBranchToolTip : _viewModel.CurrentBranchLabel));
    }

    private string WithKey(string text, string command) =>
        _viewModel.Keys.Describe(command) is { Length: > 0 } g ? $"{text} ({g})" : text;

    /// <summary>Button and menu tooltips show the shortcuts actually in effect, rather than the defaults.</summary>
    private void ApplyKeyHints()
    {
        ApplyBranchHints();
        ToolTip.SetTip(PushButton, WithKey(L.T("main.pushCurrentBranch"), KeyCommand.Push));
        ToolTip.SetTip(RefreshButton, WithKey(L.T("common.refresh"), KeyCommand.Refresh));
        BranchTreeContent.ApplyKeyHints();
        CommitLogContent.ApplyKeyHints();
        OpenFolderButton.Content = Platform.OsPlatform.Current switch
        {
            Platform.OsPlatform.Kind.MacOS => L.T("main.openFinder"),
            Platform.OsPlatform.Kind.Linux => L.T("main.openFileManager"),
            _ => L.T("main.openExplorer")
        };
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (ProjectFilesView.HandleFileKey(e)) { e.Handled = true; return; }
        if (InlineFilePreview.TryCopySelection(e)) return;
        if (InlineFilePreview.IsKeyboardFocusWithin && _viewModel.WorkingFile is { IsEditing: true }
            && (e.Key == Key.Escape || (Platform.OsPlatform.IsCommand(e.KeyModifiers)
                && e.Key is Key.A or Key.C or Key.S or Key.V or Key.X or Key.Y or Key.Z))) return;
        if (TryRunKeyCommand(e))
        {
            e.Handled = true;
        }
        else if (BranchTreeContent.HandleEnter(e) || CommitDetailsContent.HandleKey(e) || BranchTreeContent.HandleEscape(e))
        {
            e.Handled = true;
        }
    }

    private void DetailsSplitter_DragCompleted(object? sender, Avalonia.Input.VectorEventArgs e)
    {
        var width = ContentGrid.ColumnDefinitions[5].ActualWidth;
        if (width > 0) _viewModel.DetailsPanelWidth = width;
    }

    /// <summary>Settings window (from the macOS application menu).</summary>
    public void OpenSettings() => Settings_Click(this, new RoutedEventArgs());

    private async void Settings_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        var viewModel = new SettingsViewModel(_viewModel.Editor, _viewModel.EditorSettings, _viewModel.SelectedRepository?.Path,
            _viewModel.OperationSettings, _viewModel.SaveOperationSettings,
            _viewModel.Keys, () => Guard(() => ShellLauncher.OpenTextFile(JsonSettingsService.DefaultFilePath)),
            await _viewModel.ProjectRepositoriesAsync(), _viewModel.SetRepositoryExcludedAsync, _viewModel.RescanProjectAsync);
        var settings = new SettingsWindow(viewModel);
        viewModel.AttachLanguage(_viewModel.Language, _viewModel.SaveLanguageAsync, () => RestartApplicationAsync(settings));
        viewModel.AttachAppearance(_viewModel.Appearance, _viewModel.SaveAppearance);
        viewModel.AttachFileViewing(_viewModel.FileViewing);
        if (HidesToTray) viewModel.AttachTray(_viewModel.CloseToTray, value => _viewModel.CloseToTray = value);
        await settings.ShowDialog(this);
    });

    /// <summary>Launches the same executable after the settings command saves the language and pending edits are resolved.</summary>
    private Task RestartApplicationAsync(SettingsWindow settings) => GuardAsync(async () =>
    {
        if (!settings.IsVisible || Environment.ProcessPath is not { } exe || !await TryLeaveWorkingFileAsync() || !settings.IsVisible) return;
        if (await ConfirmQuestionExitAsync(settings) && settings.IsVisible) _restartProcess(exe);
    });

    private static void RestartProcess(string exe)
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, Program.RestartArgument) { UseShellExecute = false })?.Dispose();
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    private void OpenRepositoryInIde_Click(object? sender, RoutedEventArgs e)
    {
        RepoButton.Flyout?.Hide();
        _viewModel.OpenRepositoryInIde();
    }

    internal async Task GuardAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { AppLog.Write(ex); _viewModel.ReportError(ex); }
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { AppLog.Write(ex); _viewModel.ReportError(ex); }
    }
}
