using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;
using CommunityToolkit.Mvvm.Input;

namespace Branches.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class SettingsRestartUiTests
{
    [AvaloniaFact]
    public async Task RestartWaitsUntilTheNewLanguageCanBeReadAtStartup()
    {
        await using var app = await RestartFixture.OpenAsync();
        await app.SelectLanguageAsync();

        app.RestartButton.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.False(app.LaunchStarted.Task.IsCompleted);
        app.Store.AllowSave.TrySetResult();
        Assert.Equal("zh", await app.LaunchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [AvaloniaFact]
    public async Task AFailedLanguageSaveKeepsSettingsOpenAndLetsTheUserRetry()
    {
        await using var app = await RestartFixture.OpenAsync();
        app.Store.FailSave = true;
        await app.SelectLanguageAsync();

        app.RestartButton.Command!.Execute(null);
        app.Store.AllowSave.TrySetResult();
        await app.Store.SaveFailed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (app.RestartButton.Command is IAsyncRelayCommand { ExecutionTask: { } attempt })
            await attempt.WaitAsync(TimeSpan.FromSeconds(5));
        Dispatcher.UIThread.RunJobs();

        Assert.False(app.LaunchStarted.Task.IsCompleted);
        Assert.True(app.Settings.IsVisible);
        Assert.Equal("ru", JsonSettingsService.ReadLanguage(app.FilePath));
        Assert.Contains(app.Settings.GetVisualDescendants().OfType<TextBlock>(), block =>
            block.IsEffectivelyVisible && block.Text?.Contains("test storage failure", StringComparison.Ordinal) == true);
        DesignSnapshots.Save(app.Settings, "settings", "language-restart-error.png");

        app.Store.FailSave = false;
        app.RestartButton.Command!.Execute(null);
        Assert.Equal("zh", await app.LaunchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private sealed class RestartFixture(string directory, string filePath, PausedSettingsStore store,
        MainWindow owner, SettingsWindow settings, TaskCompletionSource<string> launchStarted) : IAsyncDisposable
    {
        public string FilePath => filePath;
        public PausedSettingsStore Store => store;
        public SettingsWindow Settings => settings;
        public TaskCompletionSource<string> LaunchStarted => launchStarted;

        public Button RestartButton => Settings.GetVisualDescendants().OfType<Button>()
            .Single(button => ReferenceEquals(button.Command, ((SettingsViewModel)Settings.DataContext!).RestartCommand));

        public static async Task<RestartFixture> OpenAsync()
        {
            L.SetLanguage("ru");
            var directory = Directory.CreateTempSubdirectory("branches-settings-restart-").FullName;
            var filePath = Path.Combine(directory, "settings.json");
            await new JsonSettingsService(filePath).SaveAsync(new AppSettings { Language = "ru" });
            var store = new PausedSettingsStore(filePath);
            var launchStarted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var viewModel = new MainWindowViewModel(new FakeGitService(), store);
            var owner = new MainWindow(viewModel, _ => launchStarted.TrySetResult(JsonSettingsService.ReadLanguage(filePath)));
            owner.Show();
            DesignSystemTests.Settle(owner);
            await store.SettingsLoaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();
            owner.OpenSettings();
            Dispatcher.UIThread.RunJobs();
            var settings = Assert.Single(owner.OwnedWindows.OfType<SettingsWindow>());
            return new(directory, filePath, store, owner, settings, launchStarted);
        }

        public async Task SelectLanguageAsync()
        {
            var viewModel = (SettingsViewModel)Settings.DataContext!;
            Settings.FindControl<ComboBox>("LanguageBox")!.SelectedItem = viewModel.LanguageChoices.Single(item => item.Code == "zh");
            await Store.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();
            Assert.True(RestartButton.IsEffectivelyVisible);
        }

        public async ValueTask DisposeAsync()
        {
            Store.AllowSave.TrySetResult();
            if (Store.SaveStarted.Task.IsCompleted)
                await Store.SaveCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Settings.Close();
            owner.Close();
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class PausedSettingsStore(string filePath) : ISettingsService
    {
        private readonly JsonSettingsService _settings = new(filePath);
        public TaskCompletionSource SettingsLoaded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SaveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SaveFailed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SaveCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool FailSave { get; set; }

        public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
        {
            var settings = await _settings.LoadAsync(cancellationToken);
            SettingsLoaded.TrySetResult();
            return settings;
        }

        public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            if (settings.Language != "zh")
            {
                await _settings.SaveAsync(settings, cancellationToken);
                return;
            }

            SaveStarted.TrySetResult();
            try
            {
                await AllowSave.Task.WaitAsync(cancellationToken);
                if (FailSave)
                {
                    SaveFailed.TrySetResult();
                    throw new IOException("test storage failure");
                }
                await _settings.SaveAsync(settings, cancellationToken);
            }
            finally { SaveCompleted.TrySetResult(); }
        }
    }
}
