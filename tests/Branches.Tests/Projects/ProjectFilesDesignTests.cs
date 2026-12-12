using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.Styles;
using Branches.App.ViewModels;
using Branches.App.Views;
using IconPath = Avalonia.Controls.Shapes.Path;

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

    [AvaloniaFact]
    public void LanguageAndComponentFormatsHaveTheirOwnFileGlyphs()
    {
        string[] names =
        [
            "App.vue", "Screen.TSX", "Form.jsx", "index.ts", "index.js", "Card.svelte", "Page.astro",
            "Login.razor", "main.go", "Main.java", "main.rs", "main.c", "Main.CPP", "App.mm", "main.py",
            "Main.kt", "App.swift", "app.rb", "index.php", "main.dart", "Program.fs", "Main.scala",
            "build.gradle", "main.pl", "main.lua", "analysis.r", "main.jl", "app.ex", "app.erl",
            "init.el", "app.clj", "main.ml", "main.hs", "main.zig", "main.nim", "main.cr",
            "main.d", "main.pas", "Main.vb", "main.f90", "main.cob", "main.asm", "setup.ps1",
            "query.sql", "query.graphql", "service.proto", "options.toml"
        ];
        var nodes = names.Select(name => new ProjectFileNodeViewModel(new("src/" + name, false))).ToArray();
        var geometries = new HashSet<Geometry>();
        foreach (var node in nodes)
        {
            Assert.NotNull(node.FileIcon);
            var geometry = node.FileIcon.Geometry;
            Assert.True(geometry.Bounds is { Width: > 0, Height: > 0 }, node.Name);
            Assert.True(geometries.Add(geometry), node.Name);
        }
        Assert.Same(nodes[12].FileIcon, ProjectFileIcon.ForEntry(new("include/vector.hpp", false)));

        using var vm = new ProjectFilesViewModel(new ProjectFilesService());
        vm.Rows.AddRange(nodes[..20]);
        var view = new ProjectFilesView { DataContext = vm };
        var window = new Window { Width = 300, Height = 680, Content = view };
        try
        {
            window.Show();
            DesignSystemTests.Settle(window);
            var list = view.FindControl<ListBox>("ProjectFilesList")!;
            foreach (var node in vm.Rows)
            {
                var icon = VisibleEntryIcon(list, node);
                Assert.Same(node.FileIcon!.Geometry, icon.Data);
                Assert.Same(node.FileIcon.Brush, icon.Stroke);
            }
            DesignSnapshots.Save(window, "files", "language-icons.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CommonFolderNamesGetDistinctGlyphsAndUnknownFoldersKeepTheDefault()
    {
        using var vm = new ProjectFilesViewModel(new ProjectFilesService());
        string[] names = ["app", "services", "API", "assets", "pages", "types", "utils", "src",
            "components", "tests", "config", "docs", "styles", "scripts", "packages", "NGINX", "node_modules",
            "docker", "infra", "db", "migrations", "dist", "locales", ".github"];
        vm.Rows.AddRange(names.Select(name => new ProjectFileNodeViewModel(new($"project/{name}", true))).ToArray());
        var unknown = new ProjectFileNodeViewModel(new("project/archive.custom", true));
        vm.Rows.Add(unknown);
        var view = new ProjectFilesView { DataContext = vm };
        var window = new Window { Width = 300, Height = 800, Content = view };
        try
        {
            window.Show();
            DesignSystemTests.Settle(window);
            var list = view.FindControl<ListBox>("ProjectFilesList")!;
            var glyphs = new HashSet<Geometry>();
            foreach (var node in vm.Rows.Take(names.Length))
            {
                var icon = VisibleEntryIcon(list, node);
                Assert.Same(node.FileIcon!.Brush, icon.Stroke);
                Assert.True(glyphs.Add(Assert.IsAssignableFrom<Geometry>(icon.Data)));
            }
            Assert.Same(DesignResources.Get<Geometry>("IconFolder"), VisibleEntryIcon(list, unknown).Data);
            Assert.Same(vm.Rows[2].FileIcon, ProjectFileIcon.ForEntry(new("another/controllers", true)));
            Assert.Same(vm.Rows.Single(node => node.Name == "packages").FileIcon, ProjectFileIcon.ForEntry(new("monorepo/pkgs", true)));
            Assert.Null(ProjectFileIcon.ForEntry(new("monorepo/nginx", false)));
            Assert.Null(ProjectFileIcon.ForEntry(new("another/API", false)));
            DesignSnapshots.Save(window, "files", "folder-icons.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void FileIconsUseTypeColorsAndKeepFolderAndGenericGlyphs()
    {
        using var vm = new ProjectFilesViewModel(new ProjectFilesService());
        (string Name, Color Color)[] typed =
        [
            ("Program.cs", ThemePalette.FileIcons.CSharp), ("index.TS", ThemePalette.FileIcons.TypeScript),
            ("app.js", ThemePalette.FileIcons.JavaScript), ("script.py", ThemePalette.FileIcons.Python),
            ("index.html", ThemePalette.FileIcons.Html), ("site.css", ThemePalette.FileIcons.Css),
            ("package.json", ThemePalette.FileIcons.Json), ("ci.yml", ThemePalette.FileIcons.Yaml),
            ("Build.props", ThemePalette.FileIcons.Xml), ("README.md", ThemePalette.FileIcons.Markdown),
            ("photo.png", ThemePalette.FileIcons.Image), ("archive.tar.gz", ThemePalette.FileIcons.Archive),
            ("notes.txt", ThemePalette.FileIcons.Text), ("build.sh", ThemePalette.FileIcons.Shell),
            ("dockerfile", ThemePalette.FileIcons.Docker), ("Makefile", ThemePalette.FileIcons.Make),
            (".GITIGNORE", ThemePalette.FileIcons.Git)
        ];
        vm.Rows.AddRange(typed.Select(file => new ProjectFileNodeViewModel(new(file.Name, false))).ToArray());
        vm.Rows.AddRange([new(new("data.unknown", false)), new(new("LICENSE", false)), new(new("folder.cs", true))]);
        var view = new ProjectFilesView { DataContext = vm };
        var window = new Window { Width = 300, Height = 740, Content = view };
        try
        {
            vm.SelectedRow = vm.Rows[0];
            window.Show();
            DesignSystemTests.Settle(window);
            DesignSnapshots.Save(window, "files", "file-type-icons.png");

            var list = view.FindControl<ListBox>("ProjectFilesList")!;
            var glyphs = new HashSet<Geometry>();
            foreach (var (name, color) in typed)
            {
                var icon = VisibleEntryIcon(list, vm.Rows.Single(node => node.Name == name));
                Assert.Equal(color, Assert.IsAssignableFrom<ISolidColorBrush>(icon.Stroke).Color);
                Assert.True(glyphs.Add(Assert.IsAssignableFrom<Geometry>(icon.Data)));
            }
            Assert.Same(DesignResources.Get<Geometry>("IconFile"), VisibleEntryIcon(list, vm.Rows[^3]).Data);
            Assert.Same(DesignResources.Get<Geometry>("IconFile"), VisibleEntryIcon(list, vm.Rows[^2]).Data);
            Assert.Same(DesignResources.Get<Geometry>("IconFolder"), VisibleEntryIcon(list, vm.Rows[^1]).Data);
        }
        finally { window.Close(); }
    }

    private static IconPath VisibleEntryIcon(ListBox list, ProjectFileNodeViewModel node) =>
        Row(list, node).GetVisualDescendants().OfType<Viewbox>().Last()
            .GetVisualDescendants().OfType<IconPath>().Single(icon => icon.IsEffectivelyVisible);

    [AvaloniaFact]
    public void GitStatusColorsNamesAndPreservesTypeIconsAndSelection()
    {
        using var vm = Fixture();
        var folder = vm.Rows[1];
        folder.GitStatus = ProjectFileStatus.Modified;
        (ProjectFileStatus Status, string Brush)[] statuses =
        [
            (ProjectFileStatus.Modified, "FileModifiedBrush"), (ProjectFileStatus.Added, "FileAddedBrush"),
            (ProjectFileStatus.Renamed, "FileModifiedBrush"), (ProjectFileStatus.Deleted, "FileDeletedBrush"),
            (ProjectFileStatus.Untracked, "FileDeletedBrush"), (ProjectFileStatus.Conflicted, "FileDeletedBrush")
        ];
        var files = statuses.Select((entry, index) =>
            new ProjectFileNodeViewModel(new($"File{index + 1}.cs", false), vm.Rows[0]) { GitStatus = entry.Status }).ToArray();
        vm.Rows.AddRange(files);
        vm.SelectedRow = files[0];
        var view = new ProjectFilesView { DataContext = vm };
        var window = new Window { Width = 320, Height = 485, Content = view };
        try
        {
            window.Show();
            DesignSystemTests.Settle(window);
            var list = view.FindControl<ListBox>("ProjectFilesList")!;
            Assert.True(Row(list, files[0]).IsSelected);
            for (var i = 0; i < statuses.Length; i++)
            {
                var file = files[i];
                Assert.Same(DesignResources.Get<IBrush>(statuses[i].Brush), Label(Row(list, file), file.Name).Foreground);
                Assert.Same(file.FileIcon!.Brush, VisibleEntryIcon(list, file).Stroke);
            }
            Assert.Same(DesignResources.Get<IBrush>("FileModifiedBrush"), Label(Row(list, folder), folder.Name).Foreground);
            Assert.Same(folder.FileIcon!.Brush, VisibleEntryIcon(list, folder).Stroke);
            DesignSnapshots.Save(window, "files", "git-status-colors.png");

            files[0].GitStatus = ProjectFileStatus.None;
            DesignSystemTests.Settle(window);
            Assert.Same(DesignResources.Get<IBrush>("TextBrush"), Label(Row(list, files[0]), files[0].Name).Foreground);
            Assert.True(Row(list, files[0]).IsSelected);
            Assert.Same(files[0].FileIcon!.Brush, VisibleEntryIcon(list, files[0]).Stroke);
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
