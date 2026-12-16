using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class DesignDangerTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForcePushCallerShowsDangerWithoutEnterDefault(bool multiple)
    {
        var owner = new Window(); owner.Show();
        var branch = new BranchInfo("main", BranchKind.Local);
        var preview = new PushPreview(["origin"], "origin", "main", [], false);
        Window dialog = multiple
            ? new MultiPushDialog([new PushEntry("/repo", "repo", new Avalonia.Media.SolidColorBrush(ThemeService.Accent("green").Color), branch, preview)])
            : new PushDialog(branch, preview);
        try
        {
            _ = dialog.ShowDialog<object?>(owner); DesignSystemTests.Settle(dialog);
            if (multiple) dialog.FindControl<ItemsControl>("EntriesPanel")!.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
            dialog.FindControl<CheckBox>("ForceBox")!.IsChecked = true;
            dialog.FindControl<Button>("PushButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DesignSystemTests.Settle(dialog);
            var confirm = Assert.Single(dialog.OwnedWindows.OfType<ConfirmDialog>());
            Assert.True(confirm.IsDanger); Assert.False(confirm.FindControl<Button>("ConfirmButton")!.IsDefault);
            confirm.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            DesignSystemTests.Settle(dialog); Assert.True(dialog.IsVisible);
        }
        finally { foreach (var child in dialog.OwnedWindows.ToArray()) child.Close(); dialog.Close(); owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void StashAndShelfDeleteCallersUseDangerConfirmation(bool shelf)
    {
        var vm = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings()));
        var window = new MainWindow(vm); window.Show();
        var member = new ProjectMember("/repo", "repo", 0);
        var item = shelf ? new StashItemViewModel(member, new ShelfEntry("id", "name", DateTimeOffset.UnixEpoch, [], null), false)
            : new StashItemViewModel(member, new StashEntry(0, "abcdef1234", "name", DateTimeOffset.UnixEpoch), false);
        try
        {
            _ = shelf ? window.DeleteShelfAsync(item) : window.DropAsync(item);
            DesignSystemTests.Settle(window);
            var confirm = Assert.Single(window.OwnedWindows.OfType<ConfirmDialog>());
            Assert.True(confirm.IsDanger); Assert.False(confirm.FindControl<Button>("ConfirmButton")!.IsDefault);
        }
        finally { foreach (var child in window.OwnedWindows.ToArray()) child.Close(); window.Close(); }
    }

    [AvaloniaFact]
    public void ForcedUnmergedDeleteCallerCannotUseEnterDefault()
    {
        var window = new MainWindow(new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings())));
        window.Show();
        try
        {
            _ = typeof(MainWindow).GetMethod("PromptUnmergedDeleteAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, [new UnmergedDeleteRequest("feature", [])]);
            DesignSystemTests.Settle(window);
            var choice = Assert.Single(window.OwnedWindows.OfType<ChoiceDialog>());
            var buttons = choice.FindControl<Panel>("ButtonsPanel")!.Children.OfType<Button>().ToArray();
            Assert.All(buttons.Where(b => !b.IsCancel), b => { Assert.False(b.IsDefault); Assert.Contains("danger", b.Classes); });
        }
        finally { foreach (var child in window.OwnedWindows.ToArray()) child.Close(); window.Close(); }
    }
}
