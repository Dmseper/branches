using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class BranchRepositoryPickerTests
{
    [AvaloniaTheory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task NewBranchCreatesInTheCheckedRepositoryWhenBothFoldersHaveTheSameName(bool fromBranch, bool syncBranches)
    {
        var project = Directory.CreateTempSubdirectory("branches-repository-picker-").FullName;
        MainWindow? window = null;
        try
        {
            var first = TestGit.CreateRepository(Path.Combine(project, "one"), "service");
            var second = TestGit.CreateRepository(Path.Combine(project, "two"), "service");
            foreach (var repository in new[] { first, second }) TestGit.Run(repository, "branch", "basis");
            var settings = new AppSettings { Repositories = [project], SelectedRepository = project };
            settings.Operations.SyncBranches = syncBranches;
            var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(settings));
            window = new MainWindow(viewModel);
            window.Show();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (viewModel.LoadedMembers.Count() < 2 || !viewModel.HasCommits || !Flatten(viewModel.BranchTree).Any(IsBasis))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10, timeout.Token);
            }

            var basis = Flatten(viewModel.BranchTree).First(IsBasis);
            var paths = fromBranch
                ? basis.Branches.Select(branch => branch.Repository!).ToArray()
                : viewModel.LoadedMembers.Select(member => member.Path).ToArray();
            var create = fromBranch ? window.RunBranchActionAsync("CreateFrom", basis) : window.NewBranchFromCurrentAsync(null);
            if (!syncBranches)
            {
                var picker = Assert.Single(window.OwnedWindows.OfType<ChoiceDialog>());
                var buttons = picker.FindControl<Panel>("ButtonsPanel")!.Children.OfType<Button>().ToArray();
                Assert.Contains(buttons, button => Equals(button.Content, Path.GetRelativePath(project, paths[0])));
                Assert.Contains(buttons, button => Equals(button.Content, Path.GetRelativePath(project, paths[1])));
                Assert.Single(buttons, button => Equals(button.Content, L.T("branchActions.allRepositories")))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            while (!window.OwnedWindows.OfType<BranchInputDialog>().Any())
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10, timeout.Token);
            }

            var dialog = Assert.Single(window.OwnedWindows.OfType<BranchInputDialog>());
            var choices = dialog.FindControl<Panel>("RepositoriesPanel")!.Children.OfType<CheckBox>().ToArray();
            Assert.Equal(2, choices.Length);
            Assert.All(choices, choice => Assert.True(choice.IsChecked));
            var labels = choices.Select(choice => choice.Content is TextBlock text ? text.Text : choice.Content?.ToString()).ToArray();
            choices[0].IsChecked = false;
            dialog.FindControl<TextBox>("InputBox")!.Text = "new-branch";
            Dispatcher.UIThread.RunJobs();
            if (fromBranch) DesignSnapshots.Save(dialog, "settings", "new-branch-duplicate-repositories.png");
            dialog.FindControl<Button>("AcceptButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await create.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(0, TestGit.TryRun(paths[1], "show-ref", "--verify", "--quiet", "refs/heads/new-branch").Exit);
            Assert.Equal(1, TestGit.TryRun(paths[0], "show-ref", "--verify", "--quiet", "refs/heads/new-branch").Exit);
            Assert.Contains(Path.GetRelativePath(project, paths[0]), labels[0]);
            Assert.Contains(Path.GetRelativePath(project, paths[1]), labels[1]);
        }
        finally
        {
            if (window is not null)
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
            }
            TestGit.DeleteDirectory(project);
        }
    }

    private static IEnumerable<BranchNodeViewModel> Flatten(IEnumerable<BranchNodeViewModel> nodes) =>
        nodes.SelectMany(node => new[] { node }.Concat(Flatten(node.Children)));

    private static bool IsBasis(BranchNodeViewModel node) => node.Branch is { Kind: BranchKind.Local, Name: "basis" };
}
