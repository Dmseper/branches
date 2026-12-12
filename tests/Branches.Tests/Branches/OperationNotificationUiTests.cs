using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class OperationNotificationUiTests
{
    [AvaloniaFact]
    public async Task GitResultsShowToastAndDismissedErrorsCanBeExpandedFromTheJournal()
    {
        var git = new FakeGitService();
        var vm = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings
        {
            Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath
        }));
        var window = new MainWindow(vm) { Width = 760, Height = 480 };
        try
        {
            window.Show();
            await vm.InitializeAsync();
            await vm.RefreshSilentAsync();
            Assert.Null(vm.Notifications.Toast);

            await vm.FetchCommand.ExecuteAsync(null);
            DesignSystemTests.Settle(window);
            var toast = window.FindControl<Border>("OperationToast")!;
            Assert.True(toast.IsEffectivelyVisible);
            Assert.Equal(vm.StatusText, window.FindControl<TextBlock>("OperationToastTitle")!.Text);
            Assert.DoesNotContain("error", toast.Classes);
            Assert.Empty(vm.Notifications.Errors);

            git.OperationException = new InvalidOperationException("first failure details");
            await vm.PullIntoCurrentAsync(PullMode.Merge);
            git.OperationException = new InvalidOperationException("second failure details");
            await vm.PullIntoCurrentAsync(PullMode.Merge);
            DesignSystemTests.Settle(window);

            Assert.Contains("error", toast.Classes);
            Assert.Equal(vm.ErrorTitle, window.FindControl<TextBlock>("OperationToastTitle")!.Text);
            var journalButton = window.FindControl<Button>("OperationJournalButton")!;
            var toastBottomRight = toast.TranslatePoint(new Point(toast.Bounds.Width, toast.Bounds.Height), window)!.Value;
            var journalTopRight = journalButton.TranslatePoint(new Point(journalButton.Bounds.Width, 0), window)!.Value;
            Assert.Equal(journalTopRight.X, toastBottomRight.X, 1);
            Assert.InRange(journalTopRight.Y - toastBottomRight.Y, 0, 20);
            DesignSnapshots.Save(window, "notifications", "error-toast.png");

            Click(window, window.FindControl<Button>("DismissOperationToastButton")!);
            Assert.False(toast.IsEffectivelyVisible);
            await vm.FetchCommand.ExecuteAsync(null);
            Assert.False(vm.HasError);

            Click(window, journalButton);
            var flyout = Assert.IsType<Flyout>(journalButton.Flyout);
            Assert.True(flyout.IsOpen);
            var journal = Assert.IsType<StackPanel>(flyout.Content);
            var entries = journal.GetVisualDescendants().OfType<Expander>().ToArray();
            Assert.Equal(2, entries.Length);
            Assert.All(entries, entry => Assert.False(entry.IsExpanded));

            var firstHeader = entries[0].GetVisualDescendants().OfType<ToggleButton>().First();
            Click(TopLevel.GetTopLevel(firstHeader)!, firstHeader);
            Assert.True(entries[0].IsExpanded);
            Assert.False(entries[1].IsExpanded);
            var details = Assert.IsType<SelectableTextBlock>(entries[0].Content);
            Assert.True(details.IsEffectivelyVisible);
            Assert.Equal("second failure details", details.Text);
            Assert.Equal("first failure details", Assert.IsType<SelectableTextBlock>(entries[1].Content).Text);
            DesignSnapshots.Save(window, "notifications", "expanded-error-log.png");
        }
        finally { window.Close(); }
    }

    private static void Click(TopLevel topLevel, Control control)
    {
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), topLevel)!.Value;
        topLevel.MouseDown(center, MouseButton.Left);
        topLevel.MouseUp(center, MouseButton.Left);
        if (topLevel is Window window) DesignSystemTests.Settle(window);
        else topLevel.UpdateLayout();
    }
}
