using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Platform;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class WindowDecorationsTests
{
    [AvaloniaFact]
    public void ModalWindows_ArePresentedToX11AsDialogs()
    {
        Type[] types = [typeof(ConfirmDialog), typeof(BranchInputDialog), typeof(ChoiceDialog),
            typeof(PathInputDialog), typeof(RevisionInputDialog), typeof(StashDialog), typeof(TagDialog),
            typeof(SettingsWindow), typeof(PushDialog), typeof(MultiPushDialog), typeof(CommitMessageDialog),
            typeof(InteractiveRebaseDialog), typeof(MergeWindow)];
        var owner = new Window();
        owner.Show();
        try
        {
            foreach (var type in types)
            {
                var dialog = (Window)Activator.CreateInstance(type)!;
                try
                {
                    _ = dialog.ShowDialog(owner);
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(X11Properties.GetNetWmWindowType(dialog) == X11NetWmWindowType.Dialog,
                        $"{type.Name}: X11 должен получать тип Dialog");
                }
                finally { dialog.Close(); }
            }
            Assert.Equal(X11NetWmWindowType.Normal, X11Properties.GetNetWmWindowType(owner));
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public void Confirmation_HidesUnavailableCaptionButtons()
    {
        var owner = new Window();
        owner.Show();
        var dialog = new ConfirmDialog("Удалить ветку?", "Подтверждение", danger: true);
        try
        {
            _ = dialog.ShowDialog<bool>(owner);
            ShowDrawnDecorations(dialog);

            Assert.False(Caption(dialog, "PART_MinimizeButton").IsVisible);
            Assert.False(Caption(dialog, "PART_MaximizeButton").IsVisible);
            Assert.True(Caption(dialog, "PART_CloseButton").IsVisible);
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void ResizableWindow_KeepsAvailableCaptionButtons()
    {
        var window = new Window();
        try
        {
            window.Show();
            ShowDrawnDecorations(window);

            Assert.True(Caption(window, "PART_MinimizeButton").IsVisible);
            Assert.True(Caption(window, "PART_MaximizeButton").IsVisible);
            Assert.True(Caption(window, "PART_CloseButton").IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    private static void ShowDrawnDecorations(Window window)
    {
        // Headless does not request a title bar from the platform; invoke the Windows/X11 request handler.
        var host = Host(window);
        var update = host.GetType().GetMethod("UpdateDrawnDecorations", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        var parameterType = update.GetParameters()[0].ParameterType;
        var partsType = Nullable.GetUnderlyingType(parameterType) ?? parameterType;
        var theme = (ControlTheme)Avalonia.Application.Current!.FindResource(typeof(WindowDrawnDecorations))!;
        update.Invoke(host, [Enum.Parse(partsType, "TitleBar"), WindowState.Normal, theme]);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static Button Caption(Window window, string name) =>
        Host(window).GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

    private static Avalonia.Visual Host(Window window) =>
        (Avalonia.Visual)typeof(TopLevel).GetProperty("TopLevelHost", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
}
