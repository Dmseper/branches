using System.Collections.ObjectModel;
using Avalonia.Layout;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Branches.App.ViewModels;

/// <summary>
/// Bottom embedded terminal panel: tabs, splits, and shell selection. A new tab opens in the current repository's
/// directory; a WSL repository opens with its distribution's shell. Layout is saved in settings;
/// restored shells restart only when the panel is first shown.
/// </summary>
public sealed partial class TerminalPanelViewModel : ObservableObject
{
    private readonly Func<IReadOnlyList<TerminalProfile>> _detectProfiles;
    private readonly Func<string?> _currentFolder;
    private readonly Action<TerminalSettings> _save;
    private IReadOnlyList<TerminalProfile>? _profiles;
    private TerminalSettings _settings = new();
    private bool _tabsRestored;
    private bool _loading;

    public TerminalPanelViewModel(Func<string?> currentFolder, Action<TerminalSettings> save, Func<IReadOnlyList<TerminalProfile>>? detectProfiles = null)
    {
        _currentFolder = currentFolder;
        _save = save;
        _detectProfiles = detectProfiles ?? TerminalProfileDetector.Detect;
        Tabs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasTabs));
    }

    public ObservableCollection<TerminalTabViewModel> Tabs { get; } = [];

    public bool HasTabs => Tabs.Count > 0;

    [ObservableProperty]
    private TerminalTabViewModel? _selectedTab;

    [ObservableProperty]
    private bool _isVisible;

    [ObservableProperty]
    private double _height = new TerminalSettings().Height;

    public double FontSize => _settings.FontSize;

    /// <summary>Installed shells, discovered on first access rather than at application startup.</summary>
    public IReadOnlyList<TerminalProfile> Profiles => _profiles ??= _detectProfiles();

    /// <summary>Shell for new tabs in Windows directories (WSL directories always use their own distribution).</summary>
    public TerminalProfile DefaultProfile => TerminalLaunchResolver.DefaultFor(null, Profiles, _settings.DefaultProfileId);

    public string? DefaultProfileId
    {
        get => _settings.DefaultProfileId;
        set
        {
            if (_settings.DefaultProfileId == value) return;
            _settings.DefaultProfileId = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DefaultProfile));
            Save();
        }
    }

    /// <summary>Whether any terminals have running processes (ask before exiting).</summary>
    public bool HasRunningProcesses => Tabs.SelectMany(t => t.Panes).Any(p => !p.HasExited);

    public void Load(TerminalSettings settings)
    {
        _loading = true;
        try
        {
            _settings = settings;
            Height = settings.Height;
            OnPropertyChanged(nameof(FontSize));
            OnPropertyChanged(nameof(DefaultProfileId));
            IsVisible = settings.Visible;
        }
        finally
        {
            _loading = false;
        }
        if (IsVisible) EnsureTabs();
    }

    partial void OnIsVisibleChanged(bool value)
    {
        if (value && !_loading) EnsureTabs();
        Save();
    }

    partial void OnHeightChanged(double value) => Save();

    partial void OnSelectedTabChanged(TerminalTabViewModel? value)
    {
        value?.ActivePane.RequestFocus();
        Save();
    }

    public void Toggle()
    {
        IsVisible = !IsVisible;
        if (IsVisible) SelectedTab?.ActivePane.RequestFocus();
    }

    [RelayCommand]
    public void Hide() => IsVisible = false;

    /// <summary>New tab; without a profile, choose a shell for the directory (its WSL distribution for a WSL repository, otherwise the default profile).</summary>
    public TerminalPaneViewModel NewTab(TerminalProfile? profile = null, string? folder = null)
    {
        RestoreSavedTabs();
        folder ??= _currentFolder();
        var pane = CreatePane(profile ?? TerminalLaunchResolver.DefaultFor(folder, Profiles, _settings.DefaultProfileId), folder);
        var tab = AddTab(new TerminalTabViewModel(pane));
        _loading = true;
        IsVisible = true;
        _loading = false;
        SelectedTab = tab;
        Save();
        return pane;
    }

    [RelayCommand]
    private void NewDefaultTab() => NewTab();

    /// <summary>Splits the active terminal: opens a new terminal with the same directory and shell.</summary>
    public TerminalPaneViewModel? Split(Orientation orientation, TerminalProfile? profile = null)
    {
        if (SelectedTab is not { } tab) return null;
        var source = tab.ActivePane;
        var pane = CreatePane(profile ?? source.Profile, source.Folder);
        tab.Split(source, orientation, pane);
        Save();
        return pane;
    }

    [RelayCommand]
    private void SplitRight() => Split(Orientation.Horizontal);

    [RelayCommand]
    private void SplitDown() => Split(Orientation.Vertical);

    [RelayCommand]
    public void CloseActivePane()
    {
        if (SelectedTab?.ActivePane is { } pane) ClosePane(pane);
    }

    public void ClosePane(TerminalPaneViewModel pane)
    {
        var tab = Tabs.FirstOrDefault(t => t.Panes.Contains(pane));
        if (tab is null) return;
        if (!tab.Remove(pane))
        {
            CloseTab(tab);
            return;
        }
        pane.Close();
        tab.ActivePane.RequestFocus();
        Save();
    }

    public void CloseTab(TerminalTabViewModel tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        Tabs.RemoveAt(index);
        foreach (var pane in tab.Panes) pane.Close();
        // Closing the last tab hides the panel, as in IDEA.
        if (Tabs.Count == 0) IsVisible = false;
        else if (SelectedTab == tab || SelectedTab is null) SelectedTab = Tabs[Math.Clamp(index - 1, 0, Tabs.Count - 1)];
        Save();
    }

    public void FocusNextPane() => SelectedTab?.FocusNext();

    /// <summary>Before application exit: terminate all terminal processes.</summary>
    public void CloseAll()
    {
        foreach (var pane in Tabs.SelectMany(t => t.Panes)) pane.Close();
    }

    private void EnsureTabs()
    {
        RestoreSavedTabs();
        if (Tabs.Count == 0) NewTab();
    }

    private void RestoreSavedTabs()
    {
        if (_tabsRestored) return;
        _tabsRestored = true;
        foreach (var state in _settings.Tabs) AddTab(new TerminalTabViewModel(Restore(state.Root)));
        if (Tabs.Count > 0) SelectedTab = Tabs[Math.Clamp(_settings.SelectedTab, 0, Tabs.Count - 1)];
    }

    private TerminalTabViewModel AddTab(TerminalTabViewModel tab)
    {
        tab.RatiosChanged += Save;
        Tabs.Add(tab);
        return tab;
    }

    /// <summary>Node restored from settings. Replace a missing profile (removed distribution) with one suitable for the directory.</summary>
    private TerminalNode Restore(TerminalNodeState state)
    {
        if (!state.IsSplit)
        {
            var folder = state.Folder;
            var profile = Profiles.FirstOrDefault(p => p.Id == state.ProfileId);
            // Open at home when discovery can no longer resolve the distribution from a saved tab.
            if (profile is null && folder is not null && RepositoryLocation.Parse(folder).Distro is { } distro &&
                !Profiles.Any(p => string.Equals(p.Distro, distro, StringComparison.OrdinalIgnoreCase)))
                folder = null;
            return CreatePane(profile ?? TerminalLaunchResolver.DefaultFor(folder, Profiles, _settings.DefaultProfileId), folder);
        }
        var split = new TerminalSplitNode(state.Horizontal ? Orientation.Horizontal : Orientation.Vertical);
        for (var i = 0; i < state.Children.Count; i++) split.Insert(i, Restore(state.Children[i]), state.Ratios[i]);
        return split;
    }

    private TerminalPaneViewModel CreatePane(TerminalProfile profile, string? folder)
    {
        var pane = new TerminalPaneViewModel(profile, folder);
        pane.Exited += OnPaneExited;
        return pane;
    }

    private void OnPaneExited(TerminalPaneViewModel pane, int exitCode)
    {
        if (exitCode == 0) ClosePane(pane);
        else pane.ExitCode = exitCode;
    }

    private void Save()
    {
        if (_loading) return;
        _settings.Visible = IsVisible;
        _settings.Height = Math.Clamp(Height, TerminalSettings.MinHeight, TerminalSettings.MaxHeight);
        // Until the panel has been opened, preserve saved tabs as they are.
        if (_tabsRestored)
        {
            _settings.Tabs = Tabs.Select(t => new TerminalTabState { Root = Snapshot(t.Root) }).ToList();
            _settings.SelectedTab = SelectedTab is null ? 0 : Math.Max(0, Tabs.IndexOf(SelectedTab));
        }
        _save(_settings);
    }

    private static TerminalNodeState Snapshot(TerminalNode node) => node switch
    {
        TerminalSplitNode split => new TerminalNodeState
        {
            Horizontal = split.Orientation == Orientation.Horizontal,
            Children = split.Children.Select(Snapshot).ToList(),
            Ratios = [.. split.Ratios]
        },
        TerminalPaneViewModel pane => new TerminalNodeState { ProfileId = pane.Profile.Id, Folder = pane.Folder },
        _ => new TerminalNodeState()
    };
}
