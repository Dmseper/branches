using Avalonia.Controls;
using Avalonia.Interactivity;
using Branches.App.Models;
using Branches.App.Localization;

namespace Branches.App.Views;

/// <summary>Push dialog: destination, outgoing commits, set-upstream, and force push behind a separate checkbox with confirmation.</summary>
public partial class PushDialog : Window
{
    private readonly BranchInfo _branch;
    private readonly PushPreview _preview;
    private readonly Func<string, Task<string?>>? _validator;

    public PushDialog() : this(new BranchInfo("main", BranchKind.Local), new PushPreview(["origin"], null, null, [], false)) { }

    public PushDialog(BranchInfo branch, PushPreview preview, Func<string, Task<string?>>? validator = null)
    {
        InitializeComponent();
        _branch = branch;
        _preview = preview;
        _validator = validator;

        HeaderText.Text = L.T("push.title", branch.Name);
        RemoteBox.ItemsSource = preview.Remotes;
        RemoteBox.SelectedItem = preview.UpstreamRemote is { } r && preview.Remotes.Contains(r) ? r
            : preview.Remotes.Contains("origin") ? "origin"
            : preview.Remotes.FirstOrDefault();
        BranchBox.Text = preview.UpstreamBranch ?? branch.Name;

        var hasUpstream = preview.UpstreamRemote is not null;
        // A branch without an upstream should track a remote branch, so check this by default; an already tracked branch needs no option.
        UpstreamBox.IsVisible = !hasUpstream;
        UpstreamBox.IsChecked = !hasUpstream;

        CommitsList.ItemsSource = preview.Commits;
        CommitsHeader.Text = preview.Commits.Count == 0
            ? (hasUpstream ? L.T("push.allCommitsAlreadyServer") : L.T("push.noCommitsPush"))
            : L.T("push.commitsPush", preview.Commits.Count, (preview.IsTruncated ? "+" : ""));
        TruncatedText.IsVisible = preview.IsTruncated;

        PushButton.IsEnabled = preview.Remotes.Count > 0;
        if (preview.Remotes.Count == 0)
        {
            ErrorText.Text = L.T("push.repositoryNoRemotesAdd");
            ErrorText.IsVisible = true;
        }

        ForceBox.IsCheckedChanged += (_, _) => ForceWarning.IsVisible = ForceBox.IsChecked == true;
        BranchBox.TextChanged += (_, _) => ErrorText.IsVisible = false;
    }

    private async void Push_Click(object? sender, RoutedEventArgs e)
    {
        var remote = RemoteBox.SelectedItem as string;
        var remoteBranch = BranchBox.Text?.Trim() ?? "";
        if (remote is null || remoteBranch.Length == 0) return;

        PushButton.IsEnabled = false;
        try
        {
            if (_validator is not null && await _validator(remoteBranch) is { } error)
            {
                ErrorText.Text = error;
                ErrorText.IsVisible = true;
                BranchBox.Focus();
                return;
            }

            var force = ForceBox.IsChecked == true;
            if (force)
            {
                var confirmed = await new ConfirmDialog(
                    L.T("push.forcePushTitle"),
                    L.T("push.branchServerOverwrittenVersion", remote, remoteBranch, _branch.Name),
                    L.T("push.forcePushButton"), danger: true).ShowDialog<bool>(this);
                if (!confirmed) return;
            }

            var setUpstream = UpstreamBox.IsVisible && UpstreamBox.IsChecked == true;
            Close(new PushRequest(remote, _branch.Name, remoteBranch, setUpstream, force));
        }
        finally
        {
            PushButton.IsEnabled = true;
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
