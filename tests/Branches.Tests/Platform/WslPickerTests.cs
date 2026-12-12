using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>Adding a WSL repository: the folder picker does not show the Linux node, so distributions are listed in a menu.</summary>
public sealed class WslPickerTests
{
    [Theory]
    [InlineData("docker-desktop", true)]
    [InlineData("docker-desktop-data", true)]
    [InlineData("Ubuntu", false)]
    [InlineData("Ubuntu-22.04", false)]
    public void DockerServiceDistributions_AreNotOffered(string name, bool service) =>
        Assert.Equal(service, WslDistributions.IsService(name));

    [Fact]
    public void InstalledDistributions_AreListedWithoutServiceOnes()
    {
        var list = WslDistributions.List();
        Assert.DoesNotContain(list, WslDistributions.IsService);
        Assert.Equal(list.Count, list.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(@"\\wsl.localhost\Ubuntu\", WslDistributions.RootPath("Ubuntu"));
    }

    [AvaloniaFact]
    public void RepositoryMenu_OffersEveryDistribution()
    {
        var viewModel = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings()));
        var window = new MainWindow(viewModel);
        window.Show();
        typeof(MainWindow).GetMethod("RepoFlyout_Opened", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [null, EventArgs.Empty]);

        var buttons = window.FindControl<StackPanel>("WslPanel")!.Children.OfType<Button>().Select(b => b.Content as string).ToList();
        Assert.Equal(WslDistributions.List().Select(d => $"Добавить из WSL: {d}…"), buttons);
        window.Close();
    }

    [AvaloniaFact]
    public async Task PathDialog_RejectsMissingFolder_AndReturnsExistingOne()
    {
        var owner = new Window();
        owner.Show();
        var dialog = new PathInputDialog([]);
        var result = dialog.ShowDialog<string?>(owner);
        Dispatcher.UIThread.RunJobs();
        var box = dialog.FindControl<AutoCompleteBox>("PathBox")!;
        var accept = dialog.FindControl<Button>("AcceptButton")!;

        box.Text = Path.Combine(Path.GetTempPath(), "no-such-folder-" + Guid.NewGuid().ToString("N"));
        accept.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.True(dialog.FindControl<TextBlock>("ErrorText")!.IsVisible);
        Assert.False(result.IsCompleted);

        box.Text = "\"" + Path.GetTempPath() + "\"";
        accept.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(Path.GetTempPath(), await result);
        owner.Close();
    }
}
