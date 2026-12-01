using Avalonia;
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

internal static class WidgetFixture
{
    public const string TrackedBranch = "hotfix/RFS-1203-mobile-menu";
    public const string LongBranch = "feature/RFS-1206-rework-the-mobile-navigation-for-small-screens-and-landscape-mode";

    public static readonly string Backend = TestPaths.P(TestPaths.P(@"C:\p\svk-digital-backend"));
    public static readonly string Docker = TestPaths.P(TestPaths.P(@"C:\p\svk-digital-docker"));
    public static readonly string Vue = TestPaths.P(TestPaths.P(@"C:\p\vue"));

    private static ProjectMember Member(string path, int index, params BranchInfo[] branches)
    {
        var name = Path.GetFileName(path);
        var stamped = branches.Select(b => b with { Repository = path }).ToList();
        return new ProjectMember(path, name, index)
        {
            State = new RepositoryState(path, name, stamped.FirstOrDefault(b => b.IsCurrent)?.Name, false, true, stamped)
        };
    }

    public static List<ProjectMember> Project() =>
    [
        Member(Backend, 0, new("SVK-362", BranchKind.Local, true, "origin/SVK-362", Ahead: 2), new("master", BranchKind.Local, false, "origin/master"),
            new("main", BranchKind.Local), new("origin/master", BranchKind.Remote), new("origin/dev", BranchKind.Remote)),
        Member(Docker, 1, new("main", BranchKind.Local, true, "origin/main"), new("origin/main", BranchKind.Remote)),
        Member(Vue, 2, new("SVK-362", BranchKind.Local, true), new("dev", BranchKind.Local, false, "origin/dev"), new("main", BranchKind.Local),
            new("origin/dev", BranchKind.Remote), new("v1.0", BranchKind.Tag))
    ];

    public static List<ProjectMember> Single() =>
    [
        Member(TestPaths.P(@"C:\repo"), 0, new("main", BranchKind.Local, true, "origin/main"), new("feature/one", BranchKind.Local),
            new("origin/main", BranchKind.Remote), new("upstream/main", BranchKind.Remote), new("v1.0", BranchKind.Tag))
    ];

    public static List<ProjectMember> OverflowingProject() =>
    [
        .. Project().Take(2),
        Member(Vue, 2,
        [
            new(TrackedBranch, BranchKind.Local, true, "origin/" + TrackedBranch, Ahead: 1),
            new(LongBranch, BranchKind.Local, false, "origin/" + LongBranch),
            .. Enumerable.Range(1, 50).Select(i => new BranchInfo($"origin/archive-{i:00}", BranchKind.Remote))
        ])
    ];

    public static BranchWidgetContext Context(List<ProjectMember> members, Dictionary<string, bool>? collapsed = null,
        Dictionary<ProjectMember, IReadOnlyList<BranchInfo>>? recent = null, Func<BranchInfo, bool>? favorite = null) => new()
    {
        Members = members,
        IsFavorite = favorite ?? (_ => false),
        Collapsed = collapsed ?? [],
        Recent = recent ?? [],
        Gesture = id => id == "push" ? "Ctrl+Shift+K" : ""
    };
}

public sealed class BranchWidgetBuilderTests
{
    private static List<string> Titles(IEnumerable<WidgetItem> items) =>
        items.Select(i => i.Kind switch { WidgetItemKind.Separator => "—", WidgetItemKind.Section => "# " + i.Title, _ => i.Title }).ToList();

    [AvaloniaFact]
    public void Project_ShowsActionsRepositoriesCommonAndPerRepositoryBranches()
    {
        var items = BranchWidgetBuilder.Root(WidgetFixture.Context(WidgetFixture.Project()), "");

        Assert.Equal(
        [
            "Update Project…", "Push…", "—", "Новая ветка…", "Переключиться на метку или ревизию…", "—",
            "svk-digital-backend", "svk-digital-docker", "vue", "—",
            "# Общие локальные ветки", "main",
            "# Локальные ветки в svk-digital-backend", "SVK-362", "master",
            "# Локальные ветки в vue", "SVK-362", "dev",
            "# Удалённые ветки в svk-digital-backend", "origin", "dev", "master",
            "# Удалённые ветки в svk-digital-docker", "origin", "main",
            "# Удалённые ветки в vue", "origin", "dev"
        ], Titles(items));

        var repository = items.First(i => i.Kind == WidgetItemKind.Repository);
        Assert.Equal("SVK-362", repository.Detail);
        Assert.True(repository.HasSubmenu);
        Assert.Equal("Ctrl+Shift+K", items.Single(i => i.ActionId == "push").Gesture);
    }

    [AvaloniaFact]
    public void CommonBranch_KeepsAllRepositories_AndCurrentBranchUsesTheRepositoryColour()
    {
        var members = WidgetFixture.Project();
        var items = BranchWidgetBuilder.Root(WidgetFixture.Context(members), "");

        var main = items.First(i => i.Kind == WidgetItemKind.Branch && i.Title == "main");
        Assert.Equal(3, main.Node!.Branches.Count);
        Assert.True(main.IsCurrent);
        Assert.Same(members[1].Brush, main.IconBrush);

        var svk = items.First(i => i.Kind == WidgetItemKind.Branch && i.Title == "SVK-362");
        Assert.Equal("origin/SVK-362 ↑2", svk.Detail);
        Assert.Single(svk.Node!.Branches);
    }

    [AvaloniaFact]
    public void SingleRepository_HasRecentLocalRemoteGroupedByRemote_AndCollapsedTags()
    {
        var members = WidgetFixture.Single();
        var recent = new Dictionary<ProjectMember, IReadOnlyList<BranchInfo>> { [members[0]] = [members[0].State!.Branches[1]] };
        var items = BranchWidgetBuilder.Root(WidgetFixture.Context(members, recent: recent), "");

        Assert.Equal(
        [
            "Update Project…", "Push…", "—", "Новая ветка…", "Переключиться на метку или ревизию…", "—",
            "# Недавние ветки", "feature/one",
            "# Локальные ветки", "main", "feature/one",
            "# Удалённые ветки", "origin", "main", "upstream", "main",
            "# Метки"
        ], Titles(items));
        Assert.False(items.Last().IsExpanded);
    }

    [AvaloniaFact]
    public void Search_FiltersBranchesActionsAndRepositories_AndExpandsCollapsedSections()
    {
        var context = WidgetFixture.Context(WidgetFixture.Single(), collapsed: new() { [TestPaths.P(@"C:\repo|local")] = true });

        Assert.DoesNotContain(BranchWidgetBuilder.Root(context, ""), i => i.Title == "feature/one");
        var found = BranchWidgetBuilder.Root(context, "feat");
        Assert.Equal(["# Локальные ветки", "feature/one"], Titles(found));

        Assert.Equal(["Push…"], Titles(BranchWidgetBuilder.Root(context, "push")));
        Assert.Equal(["v1.0"], BranchWidgetBuilder.Root(context, "v1").Where(i => i.Kind == WidgetItemKind.Branch).Select(i => i.Title));

        var project = BranchWidgetBuilder.Root(WidgetFixture.Context(WidgetFixture.Project()), "docker");
        Assert.Single(project, i => i.Kind == WidgetItemKind.Repository);
    }

    [AvaloniaFact]
    public void CollapsedSection_HidesItsRows_AndFolderCanBeCollapsedSeparately()
    {
        var context = WidgetFixture.Context(WidgetFixture.Single(), collapsed: new() { [TestPaths.P(@"C:\repo|remote/origin")] = true });
        var items = BranchWidgetBuilder.Root(context, "");

        var origin = items.Single(i => i.Kind == WidgetItemKind.Folder && i.Title == "origin");
        Assert.False(origin.IsExpanded);
        var index = items.ToList().IndexOf(origin);
        Assert.Equal("upstream", items[index + 1].Title);
    }

    [AvaloniaFact]
    public void RepositorySubmenu_ActsOnThatRepository()
    {
        var members = WidgetFixture.Project();
        var items = BranchWidgetBuilder.Repository(WidgetFixture.Context(members), members[2]);

        Assert.Same(members[2], items.Single(i => i.ActionId == "newBranch").Member);
        Assert.Contains(items, i => i.Kind == WidgetItemKind.Section && i.Title == "Локальные ветки в vue");
        Assert.Contains(items, i => i.Kind == WidgetItemKind.Section && i.Title == "Метки в vue");
        Assert.All(items.Where(i => i.Kind == WidgetItemKind.Branch), i => Assert.Equal(WidgetFixture.Vue, i.Node!.Branch!.Repository));
    }

    [AvaloniaFact]
    public void Favorites_GetAStarAndComeFirstAfterTheCurrent()
    {
        var context = WidgetFixture.Context(WidgetFixture.Project(), favorite: b => b.Name == "master");
        var items = BranchWidgetBuilder.Root(context, "");
        var backend = items.SkipWhile(i => i.Title != "Локальные ветки в svk-digital-backend").Skip(1).TakeWhile(i => i.Kind == WidgetItemKind.Branch).ToList();
        Assert.Equal(["SVK-362", "master"], backend.Select(i => i.Title));
        Assert.NotNull(backend[1].IconFill);
    }

    [AvaloniaFact]
    public void NoSeparatorsAtTheEdgesOrTwiceInARow()
    {
        var items = BranchWidgetBuilder.Root(WidgetFixture.Context(WidgetFixture.Project()), "zzz");
        Assert.DoesNotContain(items, i => i.IsSeparator);
        Assert.Empty(items);
    }
}

public sealed class BranchWidgetUiTests
{
    [AvaloniaTheory]
    [InlineData(600, 400)]
    [InlineData(1000, 800)]
    public void RepositoryBranchesScrollWithinTheirOwnPanel(int width, int height)
    {
        var (window, widget, _) = Open(WidgetFixture.OverflowingProject());
        try
        {
            window.Width = width;
            window.Height = height;
            widget.MaxWidth = width;
            widget.MaxHeight = height - 40;
            var list = OpenRepositorySubmenu(window, widget);
            var viewport = widget.FindControl<ScrollViewer>("WidgetViewport")!;
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            var top = scroll.TranslatePoint(new Point(0, 0), viewport)!.Value.Y;

            Assert.True(viewport.Extent.Height <= viewport.Viewport.Height + .1,
                $"Vertical overflow in the shared viewport: {viewport.Extent} vs {viewport.Viewport}");
            Assert.True(top >= 0 && top + scroll.Bounds.Height <= viewport.Viewport.Height + .1);
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);

            var point = scroll.TranslatePoint(new Point(scroll.Viewport.Width / 2, scroll.Viewport.Height / 2), window)!.Value;
            window.MouseWheel(point, new Vector(0, -2));
            DesignSystemTests.Settle(window);
            Assert.True(scroll.Offset.Y > 0);
            Assert.Equal(0, viewport.Offset.Y);

            var last = list.ItemCount - 1;
            list.ScrollIntoView(last);
            DesignSystemTests.Settle(window);
            var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(last));
            Assert.Equal("archive-50", Assert.IsType<WidgetItem>(row.DataContext).Title);
            var rowTop = row.TranslatePoint(new Point(0, 0), scroll)!.Value.Y;
            Assert.InRange(rowTop, 0, scroll.Viewport.Height - row.Bounds.Height + .1);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void RepositoryRowsShowCompleteBranchNamesAlongsideUpstreamDetails()
    {
        var (window, widget, _) = Open(WidgetFixture.OverflowingProject());
        try
        {
            var list = OpenRepositorySubmenu(window, widget);
            TextBlock Title(string name)
            {
                var item = widget.SubmenuItemsAt(1).Single(i => i.Title == name);
                var row = Assert.IsType<ListBoxItem>(list.ContainerFromItem(item));
                Assert.Contains(row.GetVisualDescendants().OfType<TextBlock>(), text => text.IsVisible && text.Text == item.Detail);
                return row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == name);
            }

            Assert.False(Assert.Single(Title(WidgetFixture.TrackedBranch).TextLayout.TextLines).HasCollapsed);
            var longTitle = Title(WidgetFixture.LongBranch);
            Assert.All(longTitle.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
            Assert.True(longTitle.TextLayout.TextLines.Count > 1);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void NestedLevelsRemainReachableInsideANarrowPopup()
    {
        var (window, widget, _) = Open();
        try
        {
            window.Width = 600; window.Height = 400; widget.MaxWidth = 600; widget.MaxHeight = 360;
            var list = widget.FindControl<ListBox>("RootList")!;
            list.SelectedItem = widget.RootItems.First(i => i.Kind == WidgetItemKind.Repository);
            list.Focus(); Press(window, Key.Right); DesignSystemTests.Settle(window);
            var viewport = widget.FindControl<ScrollViewer>("WidgetViewport");
            Assert.NotNull(viewport);
            Assert.True(viewport.Extent.Width > viewport.Viewport.Width);
            Assert.True(viewport.Bounds.Width <= 600);
            Assert.Equal(1, widget.OpenSubmenus);
        }
        finally { window.Close(); }
    }

    private sealed class Host(List<ProjectMember> members) : IBranchWidgetHost
    {
        public Dictionary<string, bool> Collapsed { get; } = [];
        public List<WidgetItem> Activated { get; } = [];
        public bool Closed { get; private set; }
        public bool Sync { get; private set; } = true;

        private BranchWidgetContext Context => WidgetFixture.Context(members, Collapsed);
        public IReadOnlyList<WidgetItem> RootItems(string query) => BranchWidgetBuilder.Root(Context, query);

        public IReadOnlyList<WidgetItem> SubmenuItems(WidgetItem owner) => owner switch
        {
            { Kind: WidgetItemKind.Repository, Member: { } member } => BranchWidgetBuilder.Repository(Context, member),
            { Kind: WidgetItemKind.Branch } => [new WidgetItem { Kind = WidgetItemKind.Action, ActionId = "branch:Merge", Title = "Влить", Node = owner.Node }],
            _ => []
        };

        public void Activate(WidgetItem item) => Activated.Add(item);
        public void ToggleSection(WidgetItem section) => Collapsed[section.SectionKey!] = section.IsExpanded;
        public IReadOnlyList<(string Header, bool IsChecked, Action Toggle)> Options() => [("Синхронное управление ветками", Sync, () => Sync = !Sync)];
        public void CloseWidget() => Closed = true;
    }

    private static (Window Window, BranchWidget Widget, Host Host) Open(List<ProjectMember>? members = null)
    {
        var host = new Host(members ?? WidgetFixture.Project());
        var widget = new BranchWidget();
        var window = new Window { Content = widget, Width = 1000, Height = 800 };
        window.Show();
        widget.Attach(host);
        widget.Open();
        Pump();
        return (window, widget, host);
    }

    private static void Pump()
    {
        for (var i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, key switch
        {
            Key.Down => PhysicalKey.ArrowDown, Key.Up => PhysicalKey.ArrowUp, Key.Left => PhysicalKey.ArrowLeft, Key.Right => PhysicalKey.ArrowRight,
            Key.Enter => PhysicalKey.Enter, _ => PhysicalKey.Escape
        }, null);
        Pump();
    }

    private static ListBox OpenRepositorySubmenu(Window window, BranchWidget widget)
    {
        var root = widget.FindControl<ListBox>("RootList")!;
        root.SelectedItem = widget.RootItems.Single(i => i.Kind == WidgetItemKind.Repository && i.Title == "vue");
        root.Focus();
        Press(window, Key.Right);
        DesignSystemTests.Settle(window);
        return widget.GetVisualDescendants().OfType<ListBox>().Single(list => list != root);
    }

    private static WidgetItem? Selected(BranchWidget widget, int level = 0)
    {
        var list = level == 0 ? widget.FindControl<ListBox>("RootList")! : null;
        return list?.SelectedItem as WidgetItem;
    }

    [AvaloniaFact]
    public void ArrowsSkipSeparators_AndEnterRunsTheAction()
    {
        var (window, widget, host) = Open();
        Assert.True(widget.FindControl<TextBox>("SearchBox")!.IsFocused);

        Press(window, Key.Down);
        Assert.Equal("Update Project…", Selected(widget)!.Title);
        Press(window, Key.Down);
        Press(window, Key.Down);
        Assert.Equal("Новая ветка…", Selected(widget)!.Title);

        Press(window, Key.Enter);
        Assert.Equal("newBranch", Assert.Single(host.Activated).ActionId);
    }

    [AvaloniaFact]
    public async Task TypingBurst_DelaysFiltering_AndClearCancelsPendingQuery()
    {
        var (window, widget, _) = Open();
        var box = widget.FindControl<TextBox>("SearchBox")!;
        var original = widget.RootItems;
        box.Text = "d";
        box.Text = "dev";
        Pump();
        Assert.Same(original, widget.RootItems);

        await Task.Delay(400);
        Pump();
        Assert.Equal("dev", Selected(widget)!.Title);
        Assert.DoesNotContain(widget.RootItems, i => i.Kind == WidgetItemKind.Branch && i.Title == "main");

        box.Text = "missing";
        Pump();
        var clear = box.GetVisualDescendants().OfType<Branches.App.Views.Controls.SearchClearButton>().Single();
        Assert.True(clear.IsVisible);
        clear.GetVisualDescendants().OfType<Button>().Single().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.Equal("", box.Text);
        Assert.True(box.IsFocused);
        Assert.False(clear.IsVisible);
        Assert.Contains(widget.RootItems, i => i.Kind == WidgetItemKind.Branch && i.Title == "main");
        await Task.Delay(400);
        Pump();
        Assert.Contains(widget.RootItems, i => i.Kind == WidgetItemKind.Branch && i.Title == "main");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Typing_FiltersAndPreselectsTheFirstBranch_EnterChecksItOut()
    {
        var (window, widget, host) = Open();
        widget.FindControl<TextBox>("SearchBox")!.Text = "dev";
        await Task.Delay(400);
        Pump();

        Assert.Equal(WidgetItemKind.Branch, Selected(widget)!.Kind);
        Press(window, Key.Enter);
        var activated = Assert.Single(host.Activated);
        Assert.Equal("dev", activated.Title);
    }

    [AvaloniaFact]
    public void EnterBeforeSearchDelay_ChecksOutTheLatestMatchingBranch()
    {
        var (window, widget, host) = Open();
        widget.FindControl<TextBox>("SearchBox")!.Text = "dev";
        Pump();
        Press(window, Key.Enter);
        Assert.Equal("dev", Assert.Single(host.Activated).Title);
        window.Close();
    }

    [AvaloniaFact]
    public void RightOpensTheRepositorySubmenu_LeftAndEscapeGoBack_EscapeAgainCloses()
    {
        var (window, widget, host) = Open();
        var list = widget.FindControl<ListBox>("RootList")!;
        list.SelectedItem = widget.RootItems.First(i => i.Kind == WidgetItemKind.Repository && i.Title == "vue");
        list.Focus();
        Pump();

        Press(window, Key.Right);
        Assert.Equal(1, widget.OpenSubmenus);
        Assert.Contains(widget.SubmenuItemsAt(1), i => i.Title == "Локальные ветки в vue");

        Press(window, Key.Left);
        Assert.Equal(0, widget.OpenSubmenus);

        Press(window, Key.Right);
        Press(window, Key.Escape);
        Assert.Equal(0, widget.OpenSubmenus);
        Assert.False(host.Closed);
        Press(window, Key.Escape);
        Assert.True(host.Closed);
    }

    [AvaloniaFact]
    public void BranchSubmenu_ListsActions_AndRunsTheChosenOne()
    {
        var (window, widget, host) = Open();
        var list = widget.FindControl<ListBox>("RootList")!;
        var main = widget.RootItems.First(i => i.Kind == WidgetItemKind.Branch && i.Title == "main");
        list.SelectedItem = main;
        list.Focus();
        Pump();

        Press(window, Key.Right);
        Assert.Equal("Влить", Assert.Single(widget.SubmenuItemsAt(1)).Title);
        Press(window, Key.Enter);
        var action = Assert.Single(host.Activated);
        Assert.Equal("branch:Merge", action.ActionId);
        Assert.Same(main.Node, action.Node);
    }

    [AvaloniaFact]
    public void EnterOnASection_CollapsesIt()
    {
        var (window, widget, host) = Open(WidgetFixture.Single());
        var list = widget.FindControl<ListBox>("RootList")!;
        list.SelectedItem = widget.RootItems.First(i => i.Kind == WidgetItemKind.Section && i.Title == "Локальные ветки");
        list.Focus();
        Pump();

        Press(window, Key.Enter);

        Assert.True(host.Collapsed[TestPaths.P(@"C:\repo|local")]);
        Assert.DoesNotContain(widget.RootItems, i => i.Kind == WidgetItemKind.Branch && i.Title == "feature/one" && i.Level == 1 && i.Node!.Branch!.Kind == BranchKind.Local);
        Assert.Empty(host.Activated);
    }
}
