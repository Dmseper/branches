using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Input.Raw;
using System.Reflection;
using System.Text;
using Branches.App.Highlight;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;
using Branches.App.Views.Controls;

namespace Branches.Tests;

public sealed class WorkingFilePreviewTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("working-preview");
    public void Dispose() => TestGit.DeleteDirectory(_root);

    [Fact]
    public async Task PreviewReadsWorkingCopy_AndReportsMissingFile()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "live.cs"), "// current\n");
        var vm = new FileViewViewModel(new ProjectFilesService(), _root, "live.cs");
        await vm.LoadAsync();
        Assert.Equal(["// current"], vm.Content!.Lines);
        Assert.True(vm.ShowContent);
        Assert.Single(vm.Rows);
        File.Delete(Path.Combine(_root, "live.cs"));
        await vm.LoadAsync();
        Assert.True(vm.HasError);
        Assert.False(vm.ShowContent);
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task SingleCharacterEditDoesNotAllocateHighlightingForTheWholeFile()
    {
        Directory.CreateDirectory(_root);
        var text = string.Concat(Enumerable.Range(0, 8_000).Select(i => $"static int value{i} = {i}; // unchanged sample text\n"));
        File.WriteAllText(Path.Combine(_root, "large.cs"), text);
        var vm = new FileViewViewModel(new ProjectFilesService(), _root, "large.cs") { AllowWorkingFileEdit = true };
        await vm.LoadAsync();
        Assert.True(vm.CanEditWorkingFile);
        vm.WorkingText = text.Insert(11, "a");
        var changed = text.Insert(11, "b");

        var before = GC.GetAllocatedBytesForCurrentThread();
        vm.WorkingText = changed;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal("static int bvalue0 = 0; // unchanged sample text", vm.Rows[0].Text);
        Assert.Equal("static int value7999 = 7999; // unchanged sample text", vm.Rows[^2].Text);
        Assert.True(allocated < 2_000_000, $"Single-character edit allocated {allocated:N0} bytes.");
    }

    [Fact]
    public async Task IncrementalEditsMatchFullHighlightingAcrossMixedEndingsAndCommentBoundaries()
    {
        Directory.CreateDirectory(_root);
        const string text = "int before;\r\nint second;\n\rclosing */ int after;\r\nint tail;\n";
        File.WriteAllText(Path.Combine(_root, "mixed.cs"), text);
        var vm = new FileViewViewModel(new ProjectFilesService(), _root, "mixed.cs") { AllowWorkingFileEdit = true };
        await vm.LoadAsync();
        var trailingRuns = vm.Rows[^2].Runs;
        var selectedRow = vm.Rows[1];
        vm.SelectedRow = selectedRow;

        vm.WorkingText = "/* open\r\nint second;\n\rclosing */ int after;\r\nint tail;\n";
        CheckRows(["/* open", "int second;", "", "closing */ int after;", "int tail;", ""]);
        Assert.Contains(vm.Rows[1].Runs, run => run.Kind == SpanKind.Comment);
        Assert.Same(trailingRuns, vm.Rows[^2].Runs);
        Assert.Same(selectedRow, vm.Rows[1]);

        vm.WorkingText = "/* open\r\ninserted\rint second;\n\rclosing */ int after;\r\nint tail;";
        CheckRows(["/* open", "inserted", "int second;", "", "closing */ int after;", "int tail;"]);

        vm.ShowWhitespace = true;
        vm.WorkingText = "int before;\r\n\rclosing */ int after;\r\nint tail;\r";
        CheckRows(["int before;", "", "closing */ int after;", "int tail;", ""]);

        vm.SyntaxHighlighting = false;
        vm.WorkingText = "/* open\r\ntext";
        CheckRows(["/* open", "text"]);
        vm.WorkingText = "";
        CheckRows([""]);

        void CheckRows(string[] lines)
        {
            var tokens = SyntaxHighlighter.HighlightLines(lines, vm.SyntaxHighlighting ? Languages.ForPath("mixed.cs") : null);
            Assert.Equal(lines, vm.Rows.Select(row => row.Text));
            Assert.Equal(Enumerable.Range(1, lines.Length), vm.Rows.Select(row => row.Number));
            for (var i = 0; i < lines.Length; i++)
                Assert.Equal(RunBuilder.Build(lines[i], tokens[i], null, null, vm.ShowWhitespace), vm.Rows[i].Runs);
        }
    }

    [Fact]
    public async Task IncrementalEditsRemapSavedGitAnnotationsWhenLinesMove()
    {
        Directory.CreateDirectory(_root);
        const string file = "annotated.cs";
        const string saved = "int first;\nint changed;\nint last;\n";
        var path = Path.Combine(_root, file);
        TestGit.Run(_root, "init", "-b", "main");
        TestGit.Commit(_root, "initial", "Tester", DateTime.Now, file, "int first;\nint middle;\nint last;\n");
        File.WriteAllText(path, saved);
        var git = new GitService();
        var vm = new FileViewViewModel(new ProjectFilesService(), _root, file,
            readWorkingDiff: token => git.GetWorkingFilePreviewDiffAsync(_root, file, token))
        {
            AllowWorkingFileEdit = true,
            BlameSource = new(git, _root, file)
        };
        await vm.LoadAsync();
        await vm.ToggleBlameAsync();

        Assert.True(vm.Rows[0].HasBlameCommit);
        Assert.True(vm.Rows[1].IsModified);
        var middleRuns = vm.Rows[1].Runs;

        vm.WorkingText = "int draftFirst;\nint changed;\nint draftLast;\n";
        Assert.Same(middleRuns, vm.Rows[1].Runs);
        Assert.False(vm.Rows[1].IsModified);
        Assert.Null(vm.Rows[1].Blame);

        vm.WorkingText = "int inserted;\n" + saved;
        Assert.False(vm.Rows[0].HasBlameCommit);
        Assert.True(vm.Rows[1].HasBlameCommit);
        Assert.True(vm.Rows[2].IsModified);
        Assert.Equal(3, vm.Rows[2].Number);
    }

    [AvaloniaFact]
    public async Task SavingAnEmptyWorkingFileShowsItsDeletionMarker()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var git = new GitService();
        var vm = new FileViewViewModel(new ProjectFilesService(), repo, "file.txt",
            readWorkingDiff: token => git.GetWorkingFilePreviewDiffAsync(repo, "file.txt", token))
        {
            AllowWorkingFileEdit = true
        };
        await vm.LoadAsync();
        var view = new FileContentView { DataContext = vm };
        var window = new Window { Width = 640, Height = 400, Content = view };
        window.Show();
        try
        {
            Assert.False(vm.HasDeletionInEmptyFile);
            vm.WorkingText = "";
            Assert.True(await vm.SaveWorkingEditAsync());
            await UntilAsync(() => vm.HasDeletionInEmptyFile);
            window.UpdateLayout();

            var marker = Assert.Single(view.GetVisualDescendants().OfType<Button>(),
                button => button.IsEffectivelyVisible && button.Classes.Contains("deletion-marker"));
            Assert.Same(vm.EmptyFileDeletion, marker.Tag);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkingDiffEditsInPlace_AndAutosavesWithoutStaging(bool split)
    {
        Directory.CreateDirectory(_root);
        TestGit.Run(_root, "init", "-b", "main");
        TestGit.Run(_root, "config", "user.email", "edit@example.invalid");
        TestGit.Run(_root, "config", "user.name", "Working edit test");
        TestGit.Run(_root, "config", "core.autocrlf", "false");
        var path = Path.Combine(_root, "live.txt");
        var encoding = new UTF8Encoding(true);
        File.WriteAllText(path, "old\r\nlast", encoding);
        TestGit.Run(_root, "add", "--", "live.txt");
        TestGit.Run(_root, "commit", "-m", "initial");
        File.WriteAllText(path, "new\r\nlast", encoding);

        var git = new GitService();
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings
        {
            Repositories = [_root],
            SelectedRepository = _root
        }));
        var owner = new MainWindow(viewModel);
        owner.Show();
        try
        {
            await UntilAsync(() => viewModel.BranchTree.Count > 0);
            viewModel.ShowCommitPanel();
            await viewModel.CommitPanel.RefreshAsync();
            owner.OpenWorkingDiff(Assert.Single(viewModel.CommitPanel.AllFiles));
            var window = Assert.Single(owner.OwnedWindows.OfType<DiffWindow>());
            var diff = Assert.IsType<DiffViewModel>(window.DataContext);
            var editor = window.FindControl<TextBox>("WorkingEditor")!;
            diff.SideBySide = split;
            await UntilAsync(() => diff.CanEditWorkingFile);
            window.UpdateLayout();
            Assert.True(viewModel.CommitPanel.AllFiles.Single().IsChecked);
            var list = window.FindControl<ListBox>(split ? "SplitList" : "UnifiedList")!;
            ClickCode("old", 0);
            window.KeyTextInput("ignored");
            Assert.False(editor.IsFocused);

            ClickCode("new", split ? 1 : 0);
            Assert.True(editor.IsFocused);
            Assert.True(list.IsEffectivelyVisible);
            Assert.Equal("\r\n", editor.NewLine);
            window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
            window.KeyTextInput(" edited");
            await UntilAsync(() => diff.Document?.Hunks.SelectMany(hunk => hunk.Lines)
                .Any(line => line is { Kind: DiffLineKind.Added, Text: "new edited" }) == true);
            await UntilAsync(() => !diff.IsSaving && TestGit.HasFileText(path, "new edited\r\nlast"));

            window.KeyTextInput(" twice");
            await UntilAsync(() => !diff.IsSaving && TestGit.HasFileText(path, "new edited twice\r\nlast"));
            Assert.Equal(encoding.GetPreamble().Concat(encoding.GetBytes("new edited twice\r\nlast")), File.ReadAllBytes(path));
            Assert.Equal("", TestGit.TryRun(_root, "diff", "--cached", "--", "live.txt").Stdout);
            Assert.True(viewModel.CommitPanel.AllFiles.Single().IsChecked);
            Assert.All(diff.Selection!.Toggles, toggle => Assert.True(toggle.IsIncluded));
            Assert.Contains(diff.Document!.Hunks.SelectMany(h => h.Lines), line => line.Kind == DiffLineKind.Added && line.Text.Contains("edited"));
            Assert.True(editor.IsFocused);
            DesignSnapshots.Save(window, "files", split ? "direct-diff-editor-split.png" : "direct-diff-editor-unified.png");

            window.KeyTextInput(" before close");
            window.Close();
            await UntilAsync(() => !window.IsVisible);
            Assert.Equal("new edited twice before close\r\nlast", File.ReadAllText(path));

            void ClickCode(string text, int column)
            {
                var code = Assert.Single(list.GetVisualDescendants().OfType<CodeText>(), code =>
                    code.IsEffectivelyVisible && code.SelectionColumn == column && string.Concat(code.Runs!.Select(run => run.Text)).Contains(text));
                var point = code.TranslatePoint(new Point(8, code.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task WorkingDiff_FlushesBeforeCommit()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        TestGit.Commit(repo, "independent file", "Dev", DateTime.Now, "independent.txt", "original");
        var path = Path.Combine(repo, "file.txt");
        File.WriteAllText(path, "replacement");
        var model = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [repo], SelectedRepository = repo
        }));
        var owner = new MainWindow(model);
        owner.Show();
        try
        {
            await UntilAsync(() => model.BranchTree.Count > 0);
            model.ShowCommitPanel();
            await model.CommitPanel.RefreshAsync();
            owner.OpenWorkingDiff(Assert.Single(model.CommitPanel.AllFiles));
            var window = Assert.Single(owner.OwnedWindows.OfType<DiffWindow>());
            var diff = Assert.IsType<DiffViewModel>(window.DataContext);
            await UntilAsync(() => diff.CanEditWorkingFile);
            window.UpdateLayout();
            var code = Assert.Single(window.GetVisualDescendants().OfType<CodeText>(), cell =>
                cell.IsEffectivelyVisible && string.Concat(cell.Runs!.Select(run => run.Text)) == "replacement");
            var point = code.TranslatePoint(new Point(4, code.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            var editor = window.FindControl<TextBox>("WorkingEditor")!;
            Assert.True(editor.IsFocused);
            model.CommitPanel.Message = "Save latest working edit";
            editor.SelectionStart = 0;
            editor.SelectionEnd = "replacement".Length;
            window.KeyTextInput("latest");
            Assert.True(diff.HasUnsavedEdits);
            Assert.Equal("replacement", File.ReadAllText(path));
            // An edit to a different file has not appeared in the user's commit selection yet.
            File.WriteAllText(Path.Combine(repo, "independent.txt"), "external edit");

            await owner.CommitAsync(push: false);

            Assert.Equal("latest", TestGit.TryRun(repo, "show", "HEAD:file.txt").Stdout);
            Assert.Equal("original", TestGit.TryRun(repo, "show", "HEAD:independent.txt").Stdout);
            Assert.Equal("independent.txt", Assert.Single(model.CommitPanel.AllFiles).Change?.Path);
            Assert.Equal(" M independent.txt", TestGit.TryRun(repo, "status", "--porcelain").Stdout.TrimEnd());
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task WorkingDiff_SavingAFileThatMatchesHeadRefreshesTheCommitPanel()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var path = Path.Combine(repo, "file.txt");
        File.WriteAllText(path, "replacement");
        var model = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [repo], SelectedRepository = repo
        }));
        await model.InitializeAsync();
        model.ShowCommitPanel();
        await model.CommitPanel.RefreshAsync();
        // Without a window, the main-window polling timer cannot refresh the panel for this test.
        var diff = Assert.IsType<DiffViewModel>(model.CreateWorkingDiff(Assert.Single(model.CommitPanel.AllFiles)));
        await diff.LoadAsync();
        diff.WorkingText = "initial";

        Assert.True(await diff.SaveWorkingEditAsync());

        Assert.Equal("initial", File.ReadAllText(path));
        await UntilAsync(() => !model.CommitPanel.AllFiles.Any());
    }

    [AvaloniaFact]
    public async Task Commit_DoesNotRequireSavingAnExcludedDraft()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        TestGit.Commit(repo, "second file", "Dev", DateTime.Now, "commit.txt", "before");
        File.WriteAllText(Path.Combine(repo, "commit.txt"), "selected edit");
        var excludedPath = Path.Combine(repo, "file.txt");
        File.WriteAllText(excludedPath, "excluded edit");
        var model = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [repo], SelectedRepository = repo
        }));
        var owner = new MainWindow(model);
        owner.Show();
        DiffViewModel? diff = null;
        try
        {
            await UntilAsync(() => model.BranchTree.Count > 0);
            model.ShowCommitPanel();
            await model.CommitPanel.RefreshAsync();
            var excluded = Assert.Single(model.CommitPanel.AllFiles, file => file.Change?.Path == "file.txt");
            excluded.IsChecked = false;
            owner.OpenWorkingDiff(excluded);
            var window = Assert.Single(owner.OwnedWindows.OfType<DiffWindow>());
            diff = Assert.IsType<DiffViewModel>(window.DataContext);
            await UntilAsync(() => diff.CanEditWorkingFile);
            diff.WorkingText = "draft";
            File.WriteAllText(excludedPath, "external write");
            model.CommitPanel.Message = "selected only";

            var committing = owner.CommitAsync(push: false);
            await UntilAsync(() => committing.IsCompleted || window.OwnedWindows.Any());
            var prompt = window.OwnedWindows.FirstOrDefault();
            prompt?.Close(false);
            await committing;

            Assert.Null(prompt);
            Assert.Equal("selected edit", TestGit.TryRun(repo, "show", "HEAD:commit.txt").Stdout);
            Assert.Equal("external write", File.ReadAllText(excludedPath));
            Assert.Equal("draft", diff.WorkingText);
            Assert.True(diff.HasUnsavedEdits);
        }
        finally
        {
            if (diff is { HasUnsavedEdits: true }) await diff.DiscardWorkingEditAsync();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task WorkingDiff_ConcurrentSaveRequestsShareTheQueuedWrite()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var path = Path.Combine(repo, "file.txt");
        File.WriteAllText(path, "changed");
        var head = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        var model = new DiffViewModel(new GitService(), repo,
            new DiffRequest(head, new ChangedFile(ChangeKind.Modified, "file.txt"), WorkingTree: true), "HEAD")
        {
            AllowWorkingFileEdit = true
        };
        await model.LoadAsync();
        Assert.True(model.CanEditWorkingFile);

        // Hold the writer so all callers reach the same in-flight save before it completes.
        var gate = Assert.IsType<SemaphoreSlim>(typeof(WorkingFileEdit).GetField("SaveGate", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
        await gate.WaitAsync(TestContext.Current.CancellationToken);
        Task<bool>[] requests;
        try
        {
            model.WorkingText = "first save";
            var first = model.SaveWorkingEditAsync();
            model.WorkingText = "queued save";
            requests = [first, model.SaveWorkingEditAsync(), model.SaveWorkingEditAsync()];
        }
        finally { gate.Release(); }

        Assert.All(await Task.WhenAll(requests), saved => Assert.True(saved));
        Assert.Null(model.ActionError);
        Assert.Equal("queued save", File.ReadAllText(path));
    }

    [Fact]
    public void LiveDiffKeepsSeparatedHunksAndWorkingLineNumbers()
    {
        var before = Enumerable.Range(1, 28).Select(i => $"line {i}").ToArray();
        var after = before.ToList();
        after[1] = "replacement";
        after.Insert(25, "inserted");
        var request = new DiffRequest(DiffRequest.EmptyTree, new ChangedFile(ChangeKind.Modified, "live.txt"), WorkingTree: true);

        var document = LiveWorkingDiff.Build(before, beforeEndsWithNewline: true, string.Join('\n', after) + "\n", request, default);

        Assert.Equal(2, document.Hunks.Count);
        var replacement = Assert.Single(document.Hunks[0].Lines, line => line.Kind == DiffLineKind.Added);
        Assert.Equal((2, "replacement"), (replacement.NewNumber, replacement.Text));
        var insertion = Assert.Single(document.Hunks[1].Lines, line => line.Kind == DiffLineKind.Added);
        Assert.Equal((26, "inserted"), (insertion.NewNumber, insertion.Text));
        Assert.Contains(document.Hunks[1].Lines, line => line is { OldNumber: 26, NewNumber: 27, Text: "line 26" });
        Assert.Contains(document.Hunks[1].Lines, line => line is { OldNumber: null, NewNumber: 30, Text: "" });
    }

    [Fact]
    public async Task WorkingFileEditRefusesToOverwriteExternalChanges()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "live.txt");
        File.WriteAllText(path, "original");
        var snapshot = await WorkingFileEdit.OpenAsync(_root, "live.txt", CancellationToken.None);
        File.WriteAllText(path, "external");
        await Assert.ThrowsAsync<IOException>(() => snapshot.SaveAsync("edited"));
        Assert.Equal("external", File.ReadAllText(path));
        Assert.Equal(path, Assert.Single(Directory.GetFiles(_root)));
    }

    [AvaloniaFact]
    public async Task GoToFileFromCommitDiffRevealsTheRightRepositoryAndOpensTheSelectedLine()
    {
        var web = TestGit.CreateRepository(_root, "web");
        var worker = TestGit.CreateRepository(_root, "worker");
        const string relative = "src/deep/file.txt";
        foreach (var repo in new[] { web, worker })
        {
            Directory.CreateDirectory(Path.Combine(repo, "src", "deep"));
            var lines = Enumerable.Range(1, 100).Select(line => $"{Path.GetFileName(repo)} line {line}").ToArray();
            var path = Path.Combine(repo, relative);
            File.WriteAllLines(path, lines);
            TestGit.Run(repo, "add", "--", relative);
            TestGit.Run(repo, "commit", "-m", "nested file");
            lines[71] = $"{Path.GetFileName(repo)} working change";
            File.WriteAllLines(path, lines);
        }

        var model = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [_root], SelectedRepository = _root
        }), watchers: new FakeWatcherFactory());
        var owner = new MainWindow(model) { Width = 1024, Height = 700 };
        owner.Show();
        TextBox? editor = null;
        string? original = null;
        try
        {
            await UntilAsync(() => model.Log.Rows.Count > 0 && model.Members.Count == 2);
            model.ShowCommitPanel();
            await UntilAsync(() => model.CommitPanel.AllFiles.Count() == 2);
            var target = model.CommitPanel.AllFiles.Single(file => PathUtil.Same(file.RepositoryPath, worker));
            owner.OpenWorkingDiff(target);
            var window = Assert.Single(owner.OwnedWindows.OfType<DiffWindow>());
            var diff = Assert.IsType<DiffViewModel>(window.DataContext);
            await UntilAsync(() => diff.Document is not null);
            diff.NextChange();
            window.UpdateLayout();
            var goToFile = Assert.IsType<Button>(window.FindControl<Button>("GoToProjectFileButton"));
            Assert.True(goToFile.IsEffectivelyVisible);
            Assert.True(goToFile.IsEnabled);
            DesignSnapshots.Save(window, "files", "commit-diff-go-to-file.png");
            var point = goToFile.TranslatePoint(new Point(goToFile.Bounds.Width / 2, goToFile.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);

            await UntilAsync(() => model.WorkingFile?.SelectedRow?.Number == 72 && !window.IsVisible);
            Assert.True(model.IsFilesShown);
            Assert.Equal("worker/src/deep/file.txt", model.ProjectFiles.SelectedRow?.Entry.RelativePath);
            Assert.Equal("worker working change", model.WorkingFile!.Content!.Lines[71]);
            var preview = owner.FindControl<FileContentView>("InlineFilePreview")!;
            var list = preview.FindControl<ListBox>("LinesList")!;
            await UntilAsync(() =>
            {
                owner.UpdateLayout();
                return list.GetVisualDescendants().OfType<ListBoxItem>().Any(row => row.IsSelected && row.DataContext == model.WorkingFile.SelectedRow);
            });
            DesignSnapshots.Save(owner, "files", "commit-diff-file-revealed.png");

            var activeFile = model.WorkingFile;
            var code = Assert.Single(list.GetRealizedContainers().OfType<ListBoxItem>().Single(row => row.IsSelected)
                .GetVisualDescendants().OfType<CodeText>());
            var codePoint = code.TranslatePoint(new Point(1, code.Bounds.Height / 2), owner)!.Value;
            owner.MouseDown(codePoint, MouseButton.Left);
            owner.MouseUp(codePoint, MouseButton.Left);
            editor = Assert.IsType<TextBox>(preview.FindControl<TextBox>("WorkingEditor"));
            await UntilAsync(() => editor.IsFocused);
            original = editor.Text!;
            var draft = original + editor.NewLine + "draft";
            activeFile.WorkingText = draft;
            editor.CaretIndex = 0;

            owner.OpenWorkingDiff(target);
            var secondDiff = Assert.Single(owner.OwnedWindows.OfType<DiffWindow>());
            var secondModel = Assert.IsType<DiffViewModel>(secondDiff.DataContext);
            await UntilAsync(() => secondModel.Document is not null);
            secondModel.NextChange();
            secondDiff.FindControl<Button>("GoToProjectFileButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => !secondDiff.IsVisible);

            Assert.Same(activeFile, model.WorkingFile);
            Assert.Equal(draft, editor.Text);
            Assert.Equal(draft.IndexOf("worker working change", StringComparison.Ordinal), editor.CaretIndex);
        }
        finally
        {
            model.WorkingFile?.EndWorkingEdit();
            owner.Close();
        }
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Assert.True(condition());
    }

    [AvaloniaFact]
    public async Task WorkingAndRevisionFilesSharePreviewWindow_AndImageLimitsApply()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "live.txt"), "live");
        using (var large = File.Create(Path.Combine(_root, "large.png"))) large.SetLength(20 * 1024 * 1024 + 1);
        var owner = new Window();
        owner.Show();
        try
        {
            var previews = new FilePreviewWindows(owner, new FileViewingSettings());
            var historic = new FileViewViewModel(new FakeGitService(), FakeGitService.RepoPath, "h01",
                new ChangedFile(ChangeKind.Modified, "old.txt"), false, 0, "commit");
            var window = previews.OpenFile(historic);
            var current = new FileViewViewModel(new ProjectFilesService(), _root, "live.txt");
            Assert.Same(window, previews.OpenFile(current));
            for (var i = 0; i < 100 && current.Content is null; i++)
            { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            Assert.Equal(["live"], current.Content!.Lines);
            var image = new FileViewViewModel(new ProjectFilesService(), _root, "large.png");
            await image.LoadAsync();
            Assert.True(image.IsImage);
            Assert.False(image.IsLoading);
            Assert.Null(image.Images.After!.Bitmap);
        }
        finally { owner.Close(); }
    }
    [AvaloniaFact]
    public void ExplicitNewWindowDoesNotBecomeTheSharedHistoryPreview()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "live.txt"), "live");
        var owner = new Window(); owner.Show();
        try
        {
            var previews = new FilePreviewWindows(owner, new FileViewingSettings());
            var git = new FakeGitService();
            FileViewViewModel Revision(string name) => new(git, FakeGitService.RepoPath, "h01",
                new ChangedFile(ChangeKind.Modified, name), false, 0, "commit");
            var shared = previews.OpenFile(Revision("first.txt"));
            var current = new FileViewViewModel(new ProjectFilesService(), _root, "live.txt");
            var detached = previews.OpenFile(current, forceNewWindow: true);
            Assert.NotSame(shared, detached);
            Assert.Same(shared, previews.OpenFile(Revision("second.txt")));
            Assert.Same(current, detached.DataContext);
        }
        finally { owner.Close(); }
    }

}
