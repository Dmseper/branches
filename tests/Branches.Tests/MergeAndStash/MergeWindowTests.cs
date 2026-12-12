using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>Three-way merge window: three columns, F7 conflict navigation, and hunk resolution buttons.</summary>
public sealed class MergeWindowTests
{
    private const string Merged =
        "using System;\n" +
        "\n" +
        "public static class Greeter\n" +
        "{\n" +
        "<<<<<<< ours\n" +
        "    public static string Hello(string name) => $\"Hello, {name}!\";\n" +
        "||||||| base\n" +
        "    public static string Hello(string name) => \"Hello, \" + name;\n" +
        "=======\n" +
        "    public static string Hello(string name, string greeting = \"Hello\") =>\n" +
        "        greeting + \", \" + name;\n" +
        ">>>>>>> theirs\n" +
        "\n" +
        "    public static string Bye(string name) => \"Bye, \" + name;\n" +
        "<<<<<<< ours\n" +
        "    public const int Version = 2;\n" +
        "||||||| base\n" +
        "    public const int Version = 1;\n" +
        "=======\n" +
        "    public const int Version = 3;\n" +
        ">>>>>>> theirs\n" +
        "}\n";

    private static void Settle(Window window)
    {
        for (var i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static async Task<(MergeWindow Window, MergeViewModel ViewModel)> OpenAsync()
    {
        var git = new FakeGitService { MergeFor = file => new MergeConflictData(file, "", "", "", Merged, false, "\n", false) };
        var viewModel = new MergeViewModel(git, FakeGitService.RepoPath, "src/Greeter.cs");
        var window = new MergeWindow(viewModel) { Width = 1280, Height = 520 };
        window.Show();
        for (var i = 0; i < 100 && viewModel.Conflicts.Count == 0; i++) { await Task.Delay(10); Settle(window); }
        Settle(window);
        return (window, viewModel);
    }

    [AvaloniaFact]
    public async Task Opens_OnTheFirstConflict_AndF7_MovesToTheNextUnresolved()
    {
        var (window, viewModel) = await OpenAsync();
        var list = window.FindControl<ListBox>("RowsList")!;

        Assert.Equal(2, viewModel.Conflicts.Count);
        Assert.Same(viewModel.Conflicts[0], list.SelectedItem);

        window.KeyPressQwerty(PhysicalKey.F7, RawInputModifiers.None);
        Assert.Same(viewModel.Conflicts[1], list.SelectedItem);

        viewModel.Conflicts[0].Model.AcceptTheirsCommand.Execute(null);
        window.KeyPressQwerty(PhysicalKey.F7, RawInputModifiers.None);
        Assert.Same(viewModel.Conflicts[1], list.SelectedItem);

        var save = window.FindControl<Button>("SaveButton")!;
        Assert.False(save.IsEnabled);
        viewModel.Conflicts[1].Model.AcceptBothCommand.Execute(null);
        Settle(window);
        Assert.True(save.IsEnabled);
        window.Close();
    }

    /// <summary>Documentation screenshot (only when BRANCHES_SCREENSHOT_DIR is set).</summary>
    [AvaloniaFact]
    [Trait("TestTier", "UiAudit")]
    public async Task Screenshot_MergeWindow()
    {
        var directory = Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR");
        if (directory is null) return;
        var (window, viewModel) = await OpenAsync();
        viewModel.Conflicts[1].Model.AcceptTheirsCommand.Execute(null);
        Settle(window);
        Assert.NotEmpty(window.GetVisualDescendants().OfType<TextBlock>());
#pragma warning disable CS0618
        window.CaptureRenderedFrame()!.Save(Path.Combine(directory, "merge-window.png"));
#pragma warning restore CS0618
        window.Close();
    }
}
