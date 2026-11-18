using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class ProjectFilesDesignTests
{
    public static IEnumerable<object[]> Layouts => new[] { false, true }.SelectMany(compact =>
        new[] { 1d, 1.25, 1.5, 2d }.Select(scale => new object[] { compact, scale, 400 })
        .Concat(new[] { new object[] { compact, 1d, 180 }, new object[] { compact, 1.5, 1100 } }));

    [AvaloniaTheory]
    [MemberData(nameof(Layouts))]
    public void TreeRowsShareDensityAndAlignAllContent(bool compact, double scale, int width)
    {
        ThemeService.Apply(new AppearanceSettings { Compact = compact, ReduceMotion = true });
        using var vm = Fixture();
        var view = new ProjectFilesView { DataContext = vm };
        var window = new Window { Width = width, Height = 500, Content = view };
        window.SetRenderScaling(scale);
        try
        {
            window.Show(); DesignSystemTests.Settle(window);
            DesignSnapshots.Save(window, "files", FormattableString.Invariant($"tree-{compact}-{scale}-{width}.png"));
            CheckRows(window, vm, compact ? 24 : 28);
            var list = view.FindControl<ListBox>("ProjectFilesList")!;
            var folder = Row(list, vm.Rows[1]);
            var file = Row(list, vm.Rows[^1]);
            Assert.InRange(Math.Abs(Label(folder, "apps").TranslatePoint(default, list)!.Value.X -
                Label(file, "package.json").TranslatePoint(default, list)!.Value.X), 0, .1);
            var before = folder.Bounds;
            vm.SelectedRow = vm.Rows[1];
            window.MouseMove(folder.TranslatePoint(new Point(folder.Bounds.Width / 2, folder.Bounds.Height / 2), window)!.Value);
            DesignSystemTests.Settle(window);
            Assert.Equal(before, folder.Bounds);
            CheckRows(window, vm, compact ? 24 : 28);
        }
        finally { window.Close(); ThemeService.Apply(new AppearanceSettings { ReduceMotion = true }); }
    }

    [AvaloniaFact]
    public void DensitySwitchUpdatesAlreadyRenderedRows()
    {
        using var vm = Fixture();
        var window = new Window { Width = 400, Height = 500, Content = new ProjectFilesView { DataContext = vm } };
        try
        {
            window.Show();
            foreach (var compact in new[] { false, true, false })
            {
                ThemeService.ApplyDensity(compact); DesignSystemTests.Settle(window);
                CheckRows(window, vm, compact ? 24 : 28);
            }
        }
        finally { window.Close(); ThemeService.ApplyDensity(false); }
    }

    [AvaloniaFact]
    public void SearchResultPathAlignsWithItsFilename()
    {
        using var vm = new ProjectFilesViewModel(new ProjectFilesService());
        vm.Rows.Add(new(new("src/Alpha.cs", false), showPath: true));
        var view = new ProjectFilesView { DataContext = vm };
        var window = new Window { Width = 400, Height = 400, Content = view };
        try
        {
            window.Show(); DesignSystemTests.Settle(window);
            var texts = view.FindControl<ListBox>("ProjectFilesList")!.GetVisualDescendants().OfType<TextBlock>().ToList();
            var name = texts.Single(t => t.Text == "Alpha.cs");
            var path = texts.Single(t => t.Text == "src/Alpha.cs");
            Assert.InRange(Math.Abs(name.TranslatePoint(default, view)!.Value.X - path.TranslatePoint(default, view)!.Value.X), 0, .1);
        }
        finally { window.Close(); }
    }

    private static void CheckRows(Window window, ProjectFilesViewModel vm, double height)
    {
        var list = window.GetVisualDescendants().OfType<ListBox>().Single();
        var centerTolerance = .5 / window.RenderScaling + .01; // At most half a physical pixel after layout rounding.
        foreach (var node in vm.Rows)
        {
            var row = Row(list, node);
            Assert.InRange(row.Bounds.Height, height - .1, height + .1);
            var label = Label(row, node.Name);
            var icon = row.GetVisualDescendants().OfType<Viewbox>().Last();
            Assert.InRange(icon.Bounds.Height, 15.9, 16.1);
            var labelCenter = label.TranslatePoint(new Point(0, label.Bounds.Height / 2), row)!.Value.Y;
            var iconCenter = icon.TranslatePoint(new Point(0, icon.Bounds.Height / 2), row)!.Value.Y;
            Assert.InRange(Math.Abs(labelCenter - iconCenter), 0, centerTolerance);
            Assert.InRange(Math.Abs(labelCenter - row.Bounds.Height / 2), 0, centerTolerance);
            if (node.CanExpand)
            {
                var arrow = row.GetVisualDescendants().OfType<Button>().Single();
                Assert.NotEmpty(arrow.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>());
                var arrowCenter = arrow.TranslatePoint(new Point(0, arrow.Bounds.Height / 2), row)!.Value.Y;
                Assert.InRange(Math.Abs(labelCenter - arrowCenter), 0, centerTolerance);
            }
        }
    }

    private static ListBoxItem Row(ListBox list, ProjectFileNodeViewModel node) =>
        list.GetVisualDescendants().OfType<ListBoxItem>().Single(r => ReferenceEquals(r.DataContext, node));
    private static TextBlock Label(Control row, string name) => row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == name && t.IsEffectivelyVisible);
    private static ProjectFilesViewModel Fixture()
    {
        var vm = new ProjectFilesViewModel(new ProjectFilesService());
        var root = new ProjectFileNodeViewModel(new("", true), title: "Northstar") { IsExpanded = true };
        var apps = new ProjectFileNodeViewModel(new("apps", true), root) { IsExpanded = true };
        var web = new ProjectFileNodeViewModel(new("apps/web", true), apps) { IsExpanded = true };
        vm.Rows.AddRange([root, apps, web, new(new("apps/web/index.ts", false), web),
            new(new("docs", true), root), new(new("README.md", false), root), new(new("package.json", false), root)]);
        return vm;
    }
}
