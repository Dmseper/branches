using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class CommitFileOpeningTests
{
    private static async Task Until(Window window, Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.True(condition());
    }

    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static (MainWindow Window, MainWindowViewModel Model) Open(bool detailsVisible)
    {
        var model = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath,
            Layout = new LayoutSettings { DetailsPanelVisible = detailsVisible, BranchesPanelWidth = 240, DetailsPanelWidth = 340 }
        }));
        var window = new MainWindow(model) { Width = 1200, Height = 780 };
        window.Show();
        return (window, model);
    }

    [AvaloniaFact]
    public async Task ClickingCommit_ReopensSavedHiddenFilesPanel_AndReopensTheSameCommitAfterClosing()
    {
        var (window, model) = Open(detailsVisible: false);
        try
        {
            await Until(window, () => model.Log.Rows.Count > 0 && !model.IsBusy);
            Assert.False(window.FindControl<Border>("DetailsPanel")!.IsVisible);
            var log = window.CommitLogContent.FindControl<ListBox>("LogList")!;
            var row = log.GetVisualDescendants().OfType<ListBoxItem>().First();
            Click(window, row);
            await Until(window, () => model.Details.HasFiles && !model.Details.IsLoading);

            Assert.True(window.FindControl<Border>("DetailsPanel")!.IsVisible);
            Assert.NotEmpty(model.Details.Files);
            Click(window, window.CommitDetailsContent.FindControl<Button>("HideDetailsButton")!);
            Assert.False(model.DetailsPanelVisible);
            Click(window, row);
            Assert.True(window.FindControl<Border>("DetailsPanel")!.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task BackgroundRefresh_DoesNotReopenFilesPanel()
    {
        var (window, model) = Open(detailsVisible: true);
        try
        {
            await Until(window, () => model.Log.Rows.Count > 0 && !model.IsBusy);
            model.Log.SelectedRow = model.Log.Rows[0];
            await Until(window, () => model.Details.HasFiles && !model.Details.IsLoading);
            Click(window, window.CommitDetailsContent.FindControl<Button>("HideDetailsButton")!);

            await model.RefreshSilentAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.False(model.DetailsPanelVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("double-click")]
    [InlineData("Enter")]
    [InlineData("F4")]
    [InlineData("menu")]
    public async Task FileInSelectedCommit_OpensLoadedDiffThroughUserInput(string gesture)
    {
        var (window, model) = Open(detailsVisible: true);
        try
        {
            await Until(window, () => model.Log.Rows.Count > 0 && !model.IsBusy);
            var log = window.CommitLogContent.FindControl<ListBox>("LogList")!;
            Click(window, log.GetVisualDescendants().OfType<ListBoxItem>().First());
            await Until(window, () => model.Details.HasFiles && !model.Details.IsLoading);
            var tree = window.CommitDetailsContent.FindControl<TreeView>("FilesTree")!;
            var file = tree.GetVisualDescendants().OfType<TreeViewItem>()
                .Single(i => i.DataContext is FileNodeViewModel { IsFile: true });
            Click(window, file);
            if (gesture == "double-click") Click(window, file);
            else if (gesture == "menu")
            {
                tree.RaiseEvent(new ContextRequestedEventArgs());
                window.CommitDetailsContent.FindControl<MenuItem>("ShowDiffItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            else window.KeyPress(gesture == "Enter" ? Key.Enter : Key.F4, RawInputModifiers.None,
                gesture == "Enter" ? PhysicalKey.Enter : PhysicalKey.F4, null);

            var diff = Assert.Single(window.OwnedWindows.OfType<DiffWindow>());
            var viewModel = Assert.IsType<DiffViewModel>(diff.DataContext);
            await Until(diff, () => viewModel.Document is not null);
            Assert.Equal("src/a.cs", viewModel.Request.File.Path);
            Assert.Equal(model.Log.Rows[0].Commit.Hash, viewModel.Request.CommitHash);
            Assert.False(viewModel.Document!.IsEmpty);
        }
        finally { window.Close(); }
    }
}
