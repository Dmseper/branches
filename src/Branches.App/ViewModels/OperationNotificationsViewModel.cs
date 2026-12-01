using System.Collections.ObjectModel;
using System.Globalization;
using Branches.App.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Branches.App.ViewModels;

public sealed class OperationNotification(string title, string? details)
{
    public string Title { get; } = title;
    public string? Details { get; } = details;
    public bool IsError => Details is not null;
    public string TimeLabel { get; } = DateTimeOffset.Now.ToString("G", CultureInfo.CurrentUICulture);

    public string? Summary
    {
        get
        {
            if (Details is null || Details == Title || Details == L.T("common.noDetailsAvailable")) return null;
            var lineEnd = Details.IndexOfAny(['\r', '\n']);
            var firstLine = lineEnd < 0 ? Details : Details[..lineEnd];
            return firstLine == Title ? null : firstLine;
        }
    }

    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);
}

public sealed partial class OperationNotificationsViewModel : ObservableObject
{
    private const int HistoryLimit = 100;
    private readonly ObservableCollection<OperationNotification> _errors = [];
    private OperationNotification? _toast;

    public OperationNotificationsViewModel() => Errors = new(_errors);

    public ReadOnlyObservableCollection<OperationNotification> Errors { get; }

    public OperationNotification? Toast
    {
        get => _toast;
        private set
        {
            if (SetProperty(ref _toast, value)) OnPropertyChanged(nameof(HasToast));
        }
    }

    public bool HasToast => Toast is not null;
    public bool HasErrors => _errors.Count > 0;

    internal void ShowSuccess(string title) => Toast = new(title, null);

    internal void ShowError(string title, string? details)
    {
        var entry = new OperationNotification(title,
            string.IsNullOrWhiteSpace(details) ? L.T("common.noDetailsAvailable") : details);
        if (_errors.Count == HistoryLimit) _errors.RemoveAt(_errors.Count - 1);
        _errors.Insert(0, entry);
        if (_errors.Count == 1) OnPropertyChanged(nameof(HasErrors));
        Toast = entry;
    }

    [RelayCommand]
    private void DismissToast() => Toast = null;
}
