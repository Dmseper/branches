using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>Coverage is tied to the source inventory so a new screen cannot silently miss the audit.</summary>
[Collection(nameof(LanguageCollection))]
public sealed class DesignSurfaceTests
{
    public static readonly string[] Names = [
        "BranchInputDialog", "BranchTreeView", "BranchWidget", "ChoiceDialog", "CommitDetailsView", "CommitLogView",
        "CommitMessageDialog", "CommitPanelView", "CompareWindow",
        "ConfirmDialog", "DiffWindow", "FileContentView", "FileViewWindow", "InteractiveRebaseDialog", "MainWindow", "MergeWindow",
        "MultiPushDialog", "PathInputDialog", "PreviewWindowSelector", "ProjectFilesView", "ProjectSearchDialog", "PushDialog", "QuestionsPanel", "RevisionFilesWindow",
        "RevisionInputDialog", "SettingsWindow", "StashDialog", "StashPanelView", "TagDialog", "TerminalPanel"];

    public static IEnumerable<object[]> Surfaces
    {
        get
        {
            var views = Path.Combine(DesignSourceTests.Root, "src", "Branches.App", "Views");
            foreach (var name in Names)
            {
                var view = XElement.Load(Path.Combine(views, name + ".axaml"));
                var fixedSize = string.Equals((string?)view.Attribute("CanResize"), "False", StringComparison.OrdinalIgnoreCase);
                foreach (var compact in new[] { false, true })
                {
                    yield return new object[] { name, compact, false };
                    if (!fixedSize) yield return new object[] { name, compact, true };
                }
            }
        }
    }

    [Fact]
    public void EveryXamlSurfaceHasAnAuditFixture() => Assert.Equal(Names.Order(),
        Directory.EnumerateFiles(Path.Combine(DesignSourceTests.Root, "src", "Branches.App", "Views"), "*.axaml")
            .Select(Path.GetFileNameWithoutExtension).Order());

    [AvaloniaTheory]
    [Trait("TestTier", "UiAudit")]
    [MemberData(nameof(Surfaces))]
    public void SurfaceActionsFitAtSupportedSizesAndDensities(string name, bool compact, bool minimum)
    {
        var language = Branches.App.Localization.L.Language;
        ThemeService.Apply(new AppearanceSettings { Compact = compact, ReduceMotion = true });
        Branches.App.Localization.L.SetLanguage("ru");
        var control = Create(name);
        var window = control as Window ?? new Window
        {
            Width = name == "BranchWidget" ? 480 : minimum ? (name switch { "CommitLogView" => 330, "QuestionsPanel" => 208, _ => 180 }) : 400,
            Height = minimum ? 360 : 600, Content = control
        };
        if (minimum && control is Window)
        {
            if (window.CanResize && window.MinWidth > 0) window.Width = window.MinWidth;
            if (window.CanResize && window.MinHeight > 0) window.Height = window.MinHeight;
        }
        try
        {
            window.Show(); DesignSystemTests.Settle(window);
            DesignSnapshots.Save(window, "design", $"{name}-{(compact ? "compact" : "normal")}-{(minimum ? "min" : "default")}.png");
            Assert.True(window.Bounds.Width > 0 && window.Bounds.Height > 0);
            foreach (var button in control.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
            {
                // Scrollable content may extend beyond its viewport; it remains reachable through scrolling.
                if (button.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
                { DesignGeometry.AssertScrollableActionIsReachable(button, scroll); continue; }
                var position = button.TranslatePoint(default, window);
                if (position is not { } p) continue;
                Assert.True(p.X >= -0.1 && p.Y >= -0.1 && p.X + button.Bounds.Width <= window.ClientSize.Width + 0.1 &&
                    p.Y + button.Bounds.Height <= window.ClientSize.Height + 0.1,
                    $"{name}/{button.Name ?? button.Content?.ToString()}: {p} {button.Bounds}; window {window.ClientSize}");
            }

        }
        finally
        {
            window.Close(); ThemeService.Apply(new AppearanceSettings { ReduceMotion = true });
            Branches.App.Localization.L.SetLanguage(language);
        }
    }

    private static Control Create(string name)
    {
        var git = new FakeGitService();
        if (name == "MainWindow") return new MainWindow(new MainWindowViewModel(git, new MemorySettingsService(new AppSettings())));
        if (name is "BranchTreeView" or "CommitLogView" or "CommitDetailsView")
        {
            var viewModel = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings()));
            return name switch
            {
                "BranchTreeView" => new BranchTreeView { DataContext = viewModel },
                "CommitLogView" => new CommitLogView { DataContext = viewModel },
                _ => new CommitDetailsView { DataContext = viewModel }
            };
        }
        if (name == "CommitPanelView") return new CommitPanelView { DataContext = new CommitPanelViewModel(git, () => []) };
        if (name == "ProjectFilesView")
        {
            var vm = new ProjectFilesViewModel(new ProjectFilesService());
            vm.Rows.AddRange([new(new("src", true)), new(new("README.md", false))]);
            return new ProjectFilesView { DataContext = vm };
        }
        if (name == "QuestionsPanel")
        {
            var panel = new QuestionsPanel();
            panel.Add(new QuestionItem("project", [new QuestionLocation("src/configuration.txt", "67109fda", "1-3")], "selected code"), createNew: true);
            return panel;
        }
        if (name == "SettingsWindow")
        {
            var vm = new SettingsViewModel(new Branches.App.Ide.EditorService(() => new EditorSettings(), () => { }), new EditorSettings(), null);
            vm.AttachAppearance(new AppearanceSettings(), () => { });
            return new SettingsWindow(vm);
        }
        return (Control)Activator.CreateInstance(typeof(MainWindow).Assembly.GetType("Branches.App.Views." + name)!)!;
    }
}
