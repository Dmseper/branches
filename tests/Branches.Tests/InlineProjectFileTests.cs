using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class InlineProjectFileTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("inline-files");
    public void Dispose() => TestGit.DeleteDirectory(_root);
    private static async Task Until(Func<bool> ready)
    {
        for (var i = 0; i < 500 && !ready(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
        Dispatcher.UIThread.RunJobs(); Assert.True(ready());
    }

    [AvaloniaFact]
    public async Task FilesReplaceHistory_PreviewStaysInline_AndNewWindowsAreExplicit()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        File.WriteAllText(Path.Combine(repo, "preview.cs"), "// inline preview\n");
        var settings = new AppSettings
        {
            Repositories = [repo], SelectedRepository = repo,
            FileViewing = new FileViewingSettings { OpenFilesInNewWindow = true }
        };
        var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(settings));
        var window = new MainWindow(vm) { Width = 1200, Height = 780 };
        window.Show();
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            var log = window.CommitLogContent.FindControl<Grid>("LogPanel")!;
            var details = window.FindControl<Border>("DetailsPanel")!;
            Assert.True(log.IsEffectivelyVisible);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            await Until(() => vm.ProjectFiles.Rows.Count > 1 && !vm.ProjectFiles.IsRefreshing);
            Assert.False(log.IsEffectivelyVisible);
            Assert.False(details.IsEffectivelyVisible);
            Assert.True(vm.DetailsPanelVisible); // Remember the user's history layout.
            Assert.True(window.FindControl<Control>("ChooseProjectFileHint")!.IsEffectivelyVisible);
            vm.ProjectFiles.SelectedRow = vm.ProjectFiles.Rows.Single(n => n.Name == "preview.cs");
            var list = window.FindControl<ProjectFilesView>("ProjectFilesView")!.FindControl<ListBox>("ProjectFilesList")!;
            list.Focus(); window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Until(() => vm.WorkingFile?.Content is not null);
            Assert.Equal(["// inline preview"], vm.WorkingFile!.Content!.Lines);
            Assert.Empty(window.OwnedWindows);
            var inline = window.FindControl<FileContentView>("InlineFilePreview")!;
            Assert.True(inline.IsEffectivelyVisible);
            Assert.Same(vm.WorkingFile, inline.DataContext);
            vm.FileViewing.OpenFilesInNewWindow = false;
            var popout = inline.FindControl<Button>("OpenInNewWindowButton")!;
            popout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => window.OwnedWindows.OfType<FileViewWindow>().Count() == 1);
            popout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => window.OwnedWindows.OfType<FileViewWindow>().Count() == 2);
            foreach (var preview in window.OwnedWindows.ToArray()) preview.Close();
            Assert.Equal(["// inline preview"], vm.WorkingFile.Content!.Lines);
            DesignSnapshots.Save(window, "files", "inline-workspace.png");
            vm.ToggleLeftPanel(LeftPanelMode.Branches);
            Assert.True(log.IsEffectivelyVisible);
            Assert.True(details.IsEffectivelyVisible);
            Assert.False(inline.IsEffectivelyVisible);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            Assert.True(inline.IsEffectivelyVisible);
            Assert.Equal(["// inline preview"], vm.WorkingFile.Content!.Lines);
            var second = TestGit.CreateRepository(_root, "other");
            await vm.AddRepositoryAsync(second);
            Assert.Null(vm.WorkingFile);
            Assert.True(window.FindControl<Control>("ChooseProjectFileHint")!.IsEffectivelyVisible);
        }
        finally { window.Close(); }
    }
}
