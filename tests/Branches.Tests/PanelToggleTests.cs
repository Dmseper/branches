using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class PanelToggleTests
{
    private static void Click(MainWindow window, Control button)
    {
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
    }

    [AvaloniaTheory]
    [InlineData("empty")]
    [InlineData("commit")]
    [InlineData("range")]
    [InlineData("loading")]
    [InlineData("error")]
    public async Task RightPanelHasAVisibleCloseButton_InEveryState_AndCanBeReopened(string state)
    {
        var git = new FakeGitService();
        var storage = new MemorySettingsService(new AppSettings
        {
            Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath
        });
        var vm = new MainWindowViewModel(git, storage);
        var window = new MainWindow(vm) { Width = 1200, Height = 780 };
        Task? loading = null;
        TaskCompletionSource? gate = null;
        window.Show();
        try
        {
            for (var i = 0; i < 200 && vm.Log.Rows.Count == 0; i++)
            { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            switch (state)
            {
                case "commit": await vm.Details.ShowAsync(FakeGitService.RepoPath, git.LogCommits[0]); break;
                case "range": await vm.Details.ShowRangeAsync(FakeGitService.RepoPath, git.LogCommits.Take(2).ToList()); break;
                case "error": vm.Details.ShowMessage("Unable to load details"); break;
                case "loading":
                    git.DetailsGate = gate = new TaskCompletionSource();
                    loading = vm.Details.ShowAsync(FakeGitService.RepoPath, git.LogCommits[0]);
                    break;
            }
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var hide = window.CommitDetailsContent.FindControl<Button>("HideDetailsButton")!;
            var rail = window.FindControl<ToggleButton>("DetailsToolButton")!;
            var panel = window.FindControl<Border>("DetailsPanel")!;
            Assert.True(hide.IsEffectivelyVisible);
            var point = hide.TranslatePoint(new Point(), panel)!.Value;
            Assert.InRange(point.Y, 0, 16);
            Assert.True(point.X > panel.Bounds.Width / 2);
            if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is { } directory && state is "empty" or "commit")
            {
                Directory.CreateDirectory(directory);
#pragma warning disable CS0618
                window.CaptureRenderedFrame()!.Save(Path.Combine(directory, $"details-hide-{state}.png"));
#pragma warning restore CS0618
            }
            for (var i = 0; i < 2; i++)
            {
                var commit = vm.Details.Commit;
                var width = window.CommitLogContent.FindControl<Grid>("LogPanel")!.Bounds.Width;
                Click(window, hide);
                Assert.False(vm.DetailsPanelVisible);
                Assert.False(panel.IsVisible);
                Assert.False(storage.Value.Layout.DetailsPanelVisible);
                Assert.False(rail.IsChecked);
                Assert.Equal(0, window.FindControl<Grid>("ContentGrid")!.ColumnDefinitions[5].ActualWidth);
                Assert.True(window.CommitLogContent.FindControl<Grid>("LogPanel")!.Bounds.Width > width);
                Assert.Same(commit, vm.Details.Commit);
                Click(window, rail);
                Assert.True(vm.DetailsPanelVisible);
                Assert.True(panel.IsVisible);
                Assert.True(hide.IsEffectivelyVisible);
                Assert.Same(commit, vm.Details.Commit);
            }
        }
        finally
        {
            gate?.TrySetResult();
            if (loading is not null) await loading;
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("CommitToolButton")]
    [InlineData("BranchesToolButton")]
    [InlineData("StashToolButton")]
    [InlineData("FilesToolButton")]
    [InlineData("Details")]
    public async Task PointerClick_OpensAndClosesThePanelRepeatedly(string name)
    {
        var storage = new MemorySettingsService(new AppSettings
        {
            Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath,
            Layout = new LayoutSettings { BranchesPanelVisible = false, DetailsPanelVisible = false }
        });
        var vm = new MainWindowViewModel(new FakeGitService(), storage);
        var window = new MainWindow(vm) { Width = 1200, Height = 780 };
        window.Show();
        try
        {
            for (var i = 0; i < 200 && vm.Log.Rows.Count == 0; i++)
            { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var details = name == "Details";
            var button = details
                ? window.GetVisualDescendants().OfType<ToggleButton>().Single(b => AutomationProperties.GetName(b) == L.T("main.changedFilesPanel"))
                : window.FindControl<ToggleButton>(name)!;
            var panel = window.FindControl<Border>(details ? "DetailsPanel" : "BranchesPanel")!;
            for (var i = 0; i < 4; i++)
            {
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                var visible = i % 2 == 0;
                Assert.Equal(visible, details ? vm.DetailsPanelVisible : vm.BranchesPanelVisible);
                Assert.Equal(visible, panel.IsVisible);
                Assert.Equal(visible, button.IsChecked);
                Assert.Equal(visible, details ? storage.Value.Layout.DetailsPanelVisible : storage.Value.Layout.BranchesPanelVisible);
                var column = window.FindControl<Grid>("ContentGrid")!.ColumnDefinitions[details ? 5 : 1];
                if (!visible) Assert.Equal(0, column.ActualWidth);
            }
        }
        finally { window.Close(); }
    }
}
