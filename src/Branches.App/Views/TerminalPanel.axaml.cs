using System.Collections.Specialized;
using Avalonia;
using Branches.App.Styles;
using Branches.App.Views.Controls;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Branches.App.Localization;
using Branches.App.ViewModels;

namespace Branches.App.Views;

/// <summary>
/// Bottom terminal panel. Each tab has its own layer in <c>TabsHost</c>, with only the selected layer visible: switching
/// tabs therefore neither detaches terminals nor restarts shells. The split layout is rebuilt from the tab's tree
/// on each change, with the existing terminals moved into the new layout.
/// </summary>
public partial class TerminalPanel : UserControl
{
    private readonly Dictionary<TerminalPaneViewModel, TerminalPaneView> _panes = [];
    private readonly Dictionary<TerminalTabViewModel, Border> _layers = [];
    private MainWindowViewModel? _main;
    private TerminalPanelViewModel? _viewModel;

    public TerminalPanel()
    {
        InitializeComponent();
    }

    internal bool HasRunningProcesses => _panes.Values.Any(view => view.HasRunningProcesses);

    public void Attach(MainWindowViewModel main)
    {
        _main = main;
        _viewModel = main.Terminal;
        DataContext = _viewModel;
        _viewModel.Tabs.CollectionChanged += OnTabsChanged;
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TerminalPanelViewModel.SelectedTab)) ShowSelectedTab();
        };
        foreach (var tab in _viewModel.Tabs) AddLayer(tab);
        ShowSelectedTab();
    }

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var tab in e.OldItems?.OfType<TerminalTabViewModel>() ?? []) RemoveLayer(tab);
        if (e.Action == NotifyCollectionChangedAction.Reset)
            foreach (var tab in _layers.Keys.Except(_viewModel!.Tabs).ToList()) RemoveLayer(tab);
        foreach (var tab in e.NewItems?.OfType<TerminalTabViewModel>() ?? []) AddLayer(tab);
        ShowSelectedTab();
    }

    private void AddLayer(TerminalTabViewModel tab)
    {
        if (_layers.ContainsKey(tab)) return;
        var layer = new Border();
        _layers[tab] = layer;
        TabsHost.Children.Add(layer);
        tab.LayoutChanged += () => Rebuild(tab);
        tab.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TerminalTabViewModel.ActivePane)) HighlightActive(tab);
        };
        Rebuild(tab);
    }

    private void RemoveLayer(TerminalTabViewModel tab)
    {
        if (!_layers.Remove(tab, out var layer)) return;
        TabsHost.Children.Remove(layer);
        foreach (var pane in tab.Panes) Release(pane);
    }

    private void ShowSelectedTab()
    {
        foreach (var (tab, layer) in _layers) layer.IsVisible = tab == _viewModel?.SelectedTab;
    }

    /// <summary>
    /// Rebuilds the tab layout. Retained terminals are moved without restarting; closed terminals are disposed.
    /// </summary>
    private void Rebuild(TerminalTabViewModel tab)
    {
        if (!_layers.TryGetValue(tab, out var layer)) return;
        var panes = tab.Panes;
        foreach (var gone in _panes.Keys.Where(p => !panes.Contains(p) && !OtherTabsContain(tab, p)).ToList()) Release(gone);

        var moved = panes.Where(_panes.ContainsKey).Select(p => _panes[p]).ToList();
        foreach (var view in moved)
        {
            view.BeginReparent();
            Detach(view);
        }
        var content = Build(tab, tab.Root);
        var minimum = MinimumSize(tab.Root);
        // Keep a direct Grid parent for pane reparenting; ContentPresenter parents detach asynchronously.
        var viewportContent = new Grid { MinWidth = minimum.Width, MinHeight = minimum.Height };
        viewportContent.Children.Add(content);
        layer.Child = new MinimumViewport
        {
            Name = "SplitViewport", Content = viewportContent,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        foreach (var view in moved) view.EndReparent();
        HighlightActive(tab);
    }

    private bool OtherTabsContain(TerminalTabViewModel tab, TerminalPaneViewModel pane) =>
        _layers.Keys.Any(t => t != tab && t.Panes.Contains(pane));

    private static void Detach(Control view)
    {
        switch (view.Parent)
        {
            case Panel panel:
                panel.Children.Remove(view);
                break;
            case Decorator decorator:
                decorator.Child = null;
                break;
        }
    }

    private Control Build(TerminalTabViewModel tab, TerminalNode node)
    {
        if (node is TerminalPaneViewModel pane) return PaneView(tab, pane);

        var split = (TerminalSplitNode)node;
        var horizontal = split.Orientation == Orientation.Horizontal;
        var grid = new Grid();
        for (var i = 0; i < split.Children.Count; i++)
        {
            if (i > 0)
            {
                var splitter = new GridSplitter
                {
                    ResizeDirection = horizontal ? GridResizeDirection.Columns : GridResizeDirection.Rows,
                    ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                    Background = Avalonia.Media.Brushes.Transparent
                };
                if (horizontal) splitter.Width = DesignResources.Get<double>("SplitterSize");
                else splitter.Height = DesignResources.Get<double>("SplitterSize");
                splitter.DragCompleted += (_, _) =>
                {
                    split.SetRatios(horizontal
                        ? grid.ColumnDefinitions.Where((_, index) => index % 2 == 0).Select(c => c.ActualWidth).ToList()
                        : grid.RowDefinitions.Where((_, index) => index % 2 == 0).Select(r => r.ActualHeight).ToList());
                    tab.NotifyRatiosChanged();
                };
                AddCell(grid, horizontal, GridLength.Auto, 0, splitter);
            }
            var child = Build(tab, split.Children[i]);
            var childMinimum = MinimumSize(split.Children[i]);
            AddCell(grid, horizontal, new GridLength(split.Ratios[i], GridUnitType.Star),
                horizontal ? childMinimum.Width : childMinimum.Height, child);
        }
        return grid;
    }

    private Size MinimumSize(TerminalNode node)
    {
        if (node is TerminalPaneViewModel pane)
        {
            if (_panes.TryGetValue(pane, out var view)) return view.MinimumLayoutSize;
            return new Size(DesignResources.Get<double>("TerminalPaneMinWidth"), DesignResources.Get<double>("TerminalPaneMinHeight"));
        }
        var split = (TerminalSplitNode)node;
        var children = split.Children.Select(MinimumSize).ToArray();
        var separators = (children.Length - 1) * DesignResources.Get<double>("SplitterSize");
        return split.Orientation == Orientation.Horizontal
            ? new Size(children.Sum(c => c.Width) + separators, children.Max(c => c.Height))
            : new Size(children.Max(c => c.Width), children.Sum(c => c.Height) + separators);
    }

    private static void AddCell(Grid grid, bool horizontal, GridLength length, double minimum, Control content)
    {
        if (horizontal)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(length) { MinWidth = minimum });
            Grid.SetColumn(content, grid.ColumnDefinitions.Count - 1);
        }
        else
        {
            grid.RowDefinitions.Add(new RowDefinition(length) { MinHeight = minimum });
            Grid.SetRow(content, grid.RowDefinitions.Count - 1);
        }
        grid.Children.Add(content);
    }

    private TerminalPaneView PaneView(TerminalTabViewModel tab, TerminalPaneViewModel pane)
    {
        if (_panes.TryGetValue(pane, out var existing)) return existing;
        var view = new TerminalPaneView(pane, _viewModel!.FontSize, () => tab.ActivePane = pane);
        view.MinimumSizeChanged += () =>
        {
            if (!_layers.TryGetValue(tab, out var layer) || layer.Child is not MinimumViewport { Content: Control content }) return;
            var size = MinimumSize(tab.Root);
            content.MinWidth = size.Width;
            content.MinHeight = size.Height;
        };
        view.CloseRequested += () => _viewModel.ClosePane(pane);
        pane.Closed += () => Release(pane);
        _panes[pane] = view;
        return view;
    }

    private void Release(TerminalPaneViewModel pane)
    {
        if (!_panes.Remove(pane, out var view)) return;
        Detach(view);
        view.Shutdown();
    }

    /// <summary>Active terminal border: only for splits, since the input target is already clear with a single terminal.</summary>
    private void HighlightActive(TerminalTabViewModel tab)
    {
        foreach (var pane in tab.Panes)
            if (_panes.TryGetValue(pane, out var view)) view.IsActive = tab.HasSplits && pane == tab.ActivePane;
    }

    private void CloseTab_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is TerminalTabViewModel tab) _viewModel?.CloseTab(tab);
        e.Handled = true;
    }

    /// <summary>The "+▾" menu: shells, default shell, and, in projects with multiple repositories, the new terminal's directory.</summary>
    private void Profiles_Opening(object? sender, EventArgs e)
    {
        if (_viewModel is not { } terminal || sender is not MenuFlyout menu) return;
        menu.Items.Clear();
        foreach (var profile in terminal.Profiles)
        {
            var item = new MenuItem { Header = profile.DisplayName };
            item.Click += (_, _) => terminal.NewTab(profile).RequestFocus();
            menu.Items.Add(item);
        }

        if (_main?.SelectedRepository is { IsProject: true, Members.Count: > 0 } project)
        {
            menu.Items.Add(new Separator());
            AddDirectories(menu, project.Members, path => terminal.NewTab(folder: path).RequestFocus());
        }

        menu.Items.Add(new Separator());
        var defaults = new MenuItem { Header = L.T("terminal.defaultShell") };
        foreach (var profile in terminal.Profiles.Where(p => !p.IsWsl))
        {
            var item = new MenuItem
            {
                Header = profile.DisplayName,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = profile.Id == terminal.DefaultProfile.Id
            };
            item.Click += (_, _) => terminal.DefaultProfileId = profile.Id;
            defaults.Items.Add(item);
        }
        menu.Items.Add(defaults);
    }

    internal void AddDirectories(MenuFlyout menu, IReadOnlyList<ProjectMember> members, Action<string> open)
    {
        if (members.Count > ChoiceDialog.InlineLimit)
        {
            var title = L.T("branchActions.chooseRepository");
            var picker = new MenuItem { Header = title };
            picker.Click += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(this) is not Window owner) return;
                var choices = members.Select(member => member.Path).ToArray();
                var index = await new ChoiceDialog(title, title, choices).ChooseAsync(owner);
                if (index >= 0) open(choices[index]);
            };
            menu.Items.Add(picker);
            return;
        }

        foreach (var member in members)
        {
            var item = new MenuItem { Header = L.T("terminal.newTabIn", member.Name) };
            ToolTip.SetTip(item, member.Path);
            item.Click += (_, _) => open(member.Path);
            menu.Items.Add(item);
        }
    }
}
