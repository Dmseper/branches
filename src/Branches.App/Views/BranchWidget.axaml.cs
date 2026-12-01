using Avalonia;
using Branches.App.Styles;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.ViewModels;

namespace Branches.App.Views;

/// <summary>What the branch widget requests from the window: level contents, item execution, and settings.</summary>
public interface IBranchWidgetHost
{
    IReadOnlyList<WidgetItem> RootItems(string query);

    /// <summary>Submenu: a repository's branches, or actions for a branch.</summary>
    IReadOnlyList<WidgetItem> SubmenuItems(WidgetItem owner);

    /// <summary>Executes an item (an action or branch checkout); the widget closes first.</summary>
    void Activate(WidgetItem item);

    void ToggleSection(WidgetItem section);

    /// <summary>Items in the "⋮" menu: label, checked state, and action.</summary>
    IReadOnlyList<(string Header, bool IsChecked, Action Toggle)> Options();

    void CloseWidget();
}

/// <summary>
/// IDEA-style branch widget: search, project actions, repositories, and branches; submenus (repository branches and branch actions)
/// open to the right within the same panel. Keys: typing searches, ↑↓ selects, Enter executes or checks out,
/// → opens a submenu, and ← or Esc goes back.
/// </summary>
public partial class BranchWidget : UserControl
{
    private IBranchWidgetHost? _host;
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly List<(SubmenuSlot Slot, ListBox List, WidgetItem Owner)> _submenus = [];

    /// <summary>Keyboard navigation level: 0 for search and the top-level list; 1 and above for submenus.</summary>
    private int _active;

    public BranchWidget()
    {
        InitializeComponent();
        _searchTimer.Tick += (_, _) => Refresh();
        SearchBox.TextChanged += (_, _) =>
        {
            _searchTimer.Stop();
            if (string.IsNullOrWhiteSpace(SearchBox.Text)) Refresh();
            else _searchTimer.Start();
        };
        DetachedFromVisualTree += (_, _) => _searchTimer.Stop();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        Wire(RootList, level: 0);
        SearchBox.GotFocus += (_, _) => _active = 0;
    }

    public void Attach(IBranchWidgetHost host) => _host = host;

    /// <summary>On opening, clear search and focus the search field.</summary>
    public void Open()
    {
        CloseSubmenus(0);
        _active = 0;
        SearchBox.Text = "";
        Refresh();
        Dispatcher.UIThread.Post(() => SearchBox.Focus(), DispatcherPriority.Input);
    }

    /// <summary>Rebuilds levels while preserving selection by title.</summary>
    public void Refresh()
    {
        _searchTimer.Stop();
        if (_host is null) return;
        Fill(RootList, _host.RootItems(SearchBox.Text ?? ""), selectFirst: (SearchBox.Text ?? "").Length > 0);
        foreach (var (_, list, owner) in _submenus.ToList()) Fill(list, _host.SubmenuItems(owner), selectFirst: false);
    }

    /// <summary>Top-level rows (for tests and tooltips).</summary>
    public IReadOnlyList<WidgetItem> RootItems => (RootList.ItemsSource as IReadOnlyList<WidgetItem>) ?? [];

    public int OpenSubmenus => _submenus.Count;

    public IReadOnlyList<WidgetItem> SubmenuItemsAt(int level) =>
        level >= 1 && level <= _submenus.Count ? (_submenus[level - 1].List.ItemsSource as IReadOnlyList<WidgetItem>) ?? [] : [];

    private static void Fill(ListBox list, IReadOnlyList<WidgetItem> items, bool selectFirst)
    {
        var selected = (list.SelectedItem as WidgetItem)?.Title;
        list.ItemsSource = items;
        var keep = items.FirstOrDefault(i => i.IsSelectable && i.Title == selected);
        list.SelectedItem = keep ?? (selectFirst ? FirstSelectable(items, preferBranch: true) : null);
    }

    private static WidgetItem? FirstSelectable(IReadOnlyList<WidgetItem> items, bool preferBranch) =>
        (preferBranch ? items.FirstOrDefault(i => i.Kind == WidgetItemKind.Branch && i.IsSelectable) : null)
        ?? items.FirstOrDefault(i => i.IsSelectable);

    private void Wire(ListBox list, int level)
    {
        list.ContainerPrepared += (_, e) => e.Container.Classes.Set("separator", list.Items[e.Index] is WidgetItem { IsSeparator: true });
        list.GotFocus += (_, _) => _active = level;
        list.Tapped += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not WidgetItem item) return;
            // Clicking a branch or repository opens its submenu (as in IDEA); clicking a section collapses it; clicking an action executes it.
            if (item.HasSubmenu) OpenSubmenu(list, item, level);
            else Activate(item, level);
            e.Handled = true;
        };
    }

    private (ListBox List, int Level) Focused()
    {
        _active = Math.Clamp(_active, 0, _submenus.Count);
        return _active == 0 ? (RootList, 0) : (_submenus[_active - 1].List, _active);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // Navigation and Enter use the latest query even if the typing delay has not elapsed yet.
        if (_searchTimer.IsEnabled && e.Key is Key.Enter or Key.Down or Key.Up or Key.Right) Refresh();
        var (list, level) = Focused();
        var inSearch = level == 0 && SearchBox.IsKeyboardFocusWithin;
        switch (e.Key)
        {
            case Key.Escape:
                if (_submenus.Count > 0) BackTo(_submenus.Count - 1);
                else _host?.CloseWidget();
                e.Handled = true;
                break;
            case Key.Down or Key.Up when inSearch:
                Move(RootList, e.Key == Key.Down ? 1 : -1);
                e.Handled = true;
                break;
            case Key.Down or Key.Up:
                Move(list, e.Key == Key.Down ? 1 : -1);
                e.Handled = true;
                break;
            case Key.Enter:
                if (list.SelectedItem is WidgetItem selected)
                {
                    if (selected.Kind == WidgetItemKind.Repository) OpenSubmenu(list, selected, level);
                    else Activate(selected, level);
                }
                e.Handled = true;
                break;
            case Key.Right when !inSearch || SearchBox.CaretIndex >= (SearchBox.Text?.Length ?? 0):
                if (list.SelectedItem is WidgetItem { HasSubmenu: true } owner) OpenSubmenu(list, owner, level);
                else if (list.SelectedItem is WidgetItem { IsCollapsible: true, IsExpanded: false } collapsed) Activate(collapsed, level);
                e.Handled = true;
                break;
            case Key.Left when !inSearch || level > 0:
                if (level > 0) BackTo(level - 1);
                else if (list.SelectedItem is WidgetItem { IsCollapsible: true, IsExpanded: true } expanded) Activate(expanded, level);
                e.Handled = true;
                break;
        }
    }

    /// <summary>Moves selection, skipping separators and unavailable rows.</summary>
    private static void Move(ListBox list, int delta)
    {
        if (list.ItemsSource is not IReadOnlyList<WidgetItem> items || items.Count == 0) return;
        var index = list.SelectedItem is WidgetItem current ? IndexOf(items, current) : (delta > 0 ? -1 : items.Count);
        for (var i = index + delta; i >= 0 && i < items.Count; i += delta)
        {
            if (!items[i].IsSelectable) continue;
            list.SelectedItem = items[i];
            list.ScrollIntoView(items[i]);
            return;
        }
    }

    private static int IndexOf(IReadOnlyList<WidgetItem> items, WidgetItem item)
    {
        for (var i = 0; i < items.Count; i++)
            if (ReferenceEquals(items[i], item)) return i;
        return -1;
    }

    private void Activate(WidgetItem item, int level)
    {
        if (_host is null || !item.IsSelectable) return;
        if (item.IsCollapsible)
        {
            _host.ToggleSection(item);
            Refresh();
            return;
        }
        if (item.Kind == WidgetItemKind.Repository)
        {
            OpenSubmenu(level == 0 ? RootList : _submenus[level - 1].List, item, level);
            return;
        }
        _host.Activate(item);
    }

    private void OpenSubmenu(ListBox from, WidgetItem owner, int level)
    {
        if (_host is null) return;
        var items = _host.SubmenuItems(owner);
        CloseSubmenus(level);
        if (items.Count == 0) return;
        from.SelectedItem = owner;

        var list = new ListBox
        {
            ItemsSource = items,
            ItemTemplate = (IDataTemplate)Resources["WidgetRow"]!,
            Background = Avalonia.Media.Brushes.Transparent,
            MaxHeight = DesignResources.Get<double>("WidgetMaxHeight")
        };
        list.Classes.Add("widget");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        var panel = new Border
        {
            Width = DesignResources.Get<double>(owner.IsRepository ? "WidgetRepositoryWidth" : "WidgetSubmenuWidth"),
            Child = list
        };
        panel.Classes.Add("widget");
        var slot = new SubmenuSlot(panel, OffsetOf(from, owner))
        {
            Margin = new Thickness(DesignResources.Get<double>("GapMicro"), 0, 0, 0)
        };
        Wire(list, level + 1);
        Levels.Children.Add(slot);
        _submenus.Add((slot, list, owner));
        _active = _submenus.Count;
        list.SelectedItem = FirstSelectable(items, preferBranch: false);
        Dispatcher.UIThread.Post(() => { list.Focus(); list.BringIntoView(); }, DispatcherPriority.Input);
    }

    /// <summary>Aligns a submenu with the row that opened it.</summary>
    private double OffsetOf(ListBox from, WidgetItem owner)
    {
        if (from.ContainerFromItem(owner) is Control container && container.TranslatePoint(new Point(0, 0), Levels) is { } point)
            return Math.Max(0, point.Y - 6);
        return 0;
    }

    private void CloseSubmenus(int keep)
    {
        while (_submenus.Count > keep)
        {
            var last = _submenus[^1];
            Levels.Children.Remove(last.Slot);
            _submenus.RemoveAt(_submenus.Count - 1);
        }
    }

    private void BackTo(int level)
    {
        CloseSubmenus(level);
        _active = level;
        var list = level == 0 ? RootList : _submenus[level - 1].List;
        Dispatcher.UIThread.Post(() => { list.Focus(); list.BringIntoView(); }, DispatcherPriority.Input);
    }

    private void Options_Click(object? sender, RoutedEventArgs e)
    {
        if (_host is null) return;
        var flyout = new MenuFlyout { Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedRight };
        foreach (var (header, isChecked, toggle) in _host.Options())
        {
            var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox, IsChecked = isChecked };
            item.Click += (_, _) =>
            {
                toggle();
                Refresh();
            };
            flyout.Items.Add(item);
        }
        flyout.ShowAt(OptionsButton);
    }

    // Preserve the row alignment when there is room, and move tall submenus up to keep their lists in view.
    private sealed class SubmenuSlot : Decorator
    {
        private readonly double _preferredTop;

        public SubmenuSlot(Control panel, double preferredTop)
        {
            Child = panel;
            _preferredTop = preferredTop;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var panelSize = base.MeasureOverride(availableSize);
            return new Size(panelSize.Width, Math.Min(panelSize.Height + _preferredTop, availableSize.Height));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var height = Math.Min(Child!.DesiredSize.Height, finalSize.Height);
            var top = Math.Min(_preferredTop, finalSize.Height - height);
            Child.Arrange(new Rect(0, top, finalSize.Width, height));
            return finalSize;
        }
    }
}
