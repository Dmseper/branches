using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Branches.App.Ide;
using Branches.App.Models;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>M4 screenshots: editor settings window and Open in IDE buttons. Runs only when BRANCHES_SCREENSHOT_DIR is set.</summary>
[Trait("TestTier", "UiAudit")]
public sealed class IdeScreenshotTests
{
    private static readonly string? Directory = Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR");

    /// <summary>Environment with two JetBrains products and VS Code, so the screenshot does not depend on installed software.</summary>
    private sealed class FakeEnvironment : IIdeEnvironment
    {
        private const string Scripts = @"C:\fake\JetBrains\Toolbox\scripts";
        public string? Variable(string name) => name == "LOCALAPPDATA" ? @"C:\fake" : null;
        public bool FileExists(string path) => path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

        public IReadOnlyList<string> Files(string directory, string pattern) =>
            directory == Scripts ? [Path.Combine(Scripts, "idea.cmd"), Path.Combine(Scripts, "rider.cmd")] : [];

        public IReadOnlyList<string> Directories(string directory) => [];

        public string? ReadText(string path) =>
            $"@echo off\r\n\"C:\\fake\\{Path.GetFileNameWithoutExtension(path)}\\bin\\{Path.GetFileNameWithoutExtension(path)}64.exe\" %*";
    }

    private static void Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static void Save(Window window, string fileName)
    {
        System.IO.Directory.CreateDirectory(Directory!);
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
#pragma warning disable CS0618
        frame.Save(Path.Combine(Directory!, fileName));
#pragma warning restore CS0618
    }

    [AvaloniaFact]
    public void SettingsWindow_ShowsEditorChoices()
    {
        if (Directory is null) return;
        var settings = new EditorSettings { DefaultIdeId = "jetbrains:idea", CustomArguments = "{file}" };
        var editor = new EditorService(() => settings, () => { }, new IdeDetector(new FakeEnvironment()));
        var viewModel = new SettingsViewModel(editor, settings, @"C:\work\Wedding-Templates");
        var window = new SettingsWindow(viewModel);
        window.Show();
        Settle(window);
        Save(window, "m4-settings.png");
    }

    [AvaloniaFact]
    public void SettingsWindow_WithCustomCommand()
    {
        if (Directory is null) return;
        var settings = new EditorSettings { DefaultIdeId = EditorSettings.CustomId, CustomExecutable = @"C:\Tools\sublime_text.exe", CustomArguments = "{file}:{line}:{column}" };
        var editor = new EditorService(() => settings, () => { }, new IdeDetector(new FakeEnvironment()));
        var viewModel = new SettingsViewModel(editor, settings, @"C:\work\Wedding-Templates");
        var window = new SettingsWindow(viewModel);
        window.Show();
        Settle(window);
        Save(window, "m4-settings-custom.png");
    }

    [AvaloniaFact]
    public async Task MainWindow_FilesContextMenuHasOpenInIde()
    {
        if (Directory is null) return;
        var git = new FakeGitService();
        var settings = new AppSettings { Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(settings));
        var window = new MainWindow(viewModel) { Width = 1360, Height = 780 };
        window.Show();
        for (var i = 0; i < 300 && viewModel.Log.Rows.Count == 0; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Settle(window);
        Save(window, "m4-main.png");
    }
}
