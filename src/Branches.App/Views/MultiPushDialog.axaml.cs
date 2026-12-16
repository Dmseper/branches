using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Branches.App.Styles;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Branches.App.Models;
using Branches.App.Localization;

namespace Branches.App.Views;

/// <summary>What to show in the Push dialog for one project repository.</summary>
public sealed record PushEntry(string RepositoryPath, string RepositoryName, IBrush Brush, BranchInfo Branch, PushPreview Preview);

/// <summary>
/// Push in a project with multiple repositories: each repository's branch, destination, and commits. Returns a list of requests,
/// each with its own repository. Force push requires a separate checkbox and a second confirmation.
/// </summary>
public partial class MultiPushDialog : Window
{
    private sealed class Row(PushEntry entry)
    {
        public PushEntry Entry { get; } = entry;
        public bool Included { get; set; } = entry.Preview.Commits.Count > 0 || entry.Preview.UpstreamRemote is null;
        public bool Enabled => Entry.Preview.Remotes.Count > 0;
    }

    private readonly List<Row> _entries;

    public MultiPushDialog() : this([]) { }

    public MultiPushDialog(IReadOnlyList<PushEntry> entries)
    {
        InitializeComponent();
        _entries = entries.Select(entry => new Row(entry)).ToList();
        RepositoryTabNavigation.Attach(EntriesPanel, index => _entries[index].Enabled);
        EntriesPanel.ItemTemplate = new FuncDataTemplate<Row>((row, _) => row is null ? null : CreateEntry(row));
        EntriesPanel.ItemsSource = _entries;
        ForceBox.IsCheckedChanged += (_, _) => ForceWarning.IsVisible = ForceBox.IsChecked == true;
    }

    private Control CreateEntry(Row row)
    {
        var entry = row.Entry;
        var (remote, remoteBranch) = Target(entry);
        var isNew = entry.Preview.UpstreamRemote is null;
        var count = entry.Preview.Commits.Count;
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        header.Children.Add(new Rectangle { Width = DesignResources.Get<double>("MarkerSize"), Height = DesignResources.Get<double>("MarkerSize"), Margin = DesignResources.Get<Avalonia.Thickness>("GapRightActions"), Fill = entry.Brush, VerticalAlignment = VerticalAlignment.Center });
        var label = new TextBlock
        {
            Text = $"{entry.RepositoryName}: {entry.Branch.Name} → {remote}/{remoteBranch}" + (isNew ? L.T("push.newBranchSuffix") : "") +
                   $" · {(count == 0 ? L.T("push.nothingPush") : L.T("push.commitCount", count, (entry.Preview.IsTruncated ? "+" : "")))}",
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetColumn(label, 1);
        header.Children.Add(label);
        ToolTip.SetTip(label, label.Text);
        // If there is nothing to push and the branch is already on the server, leave the repository unchecked by default.
        var box = new CheckBox { Content = header, HorizontalContentAlignment = HorizontalAlignment.Stretch, IsChecked = row.Included, IsEnabled = row.Enabled };
        box.IsCheckedChanged += (_, _) =>
        {
            row.Included = box.IsChecked == true;
            ErrorText.IsVisible = false;
        };
        var block = new StackPanel { Spacing = DesignResources.Get<double>("GapMicro"), Margin = DesignResources.Get<Avalonia.Thickness>("GapBottomActions") };
        block.Children.Add(box);
        foreach (var commit in entry.Preview.Commits.Take(30))
            block.Children.Add(new TextBlock
            {
                Text = $"{commit.ShortHash}  {commit.Subject}  ({commit.Author})",
                FontFamily = this.FindResource("MonoFont") as FontFamily ?? FontFamily.Default,
                FontSize = DesignResources.Get<double>("FontSmall"),
                Margin = DesignResources.Get<Avalonia.Thickness>("NestedContentIndent"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (IBrush?)this.FindResource("SecondaryTextBrush")
            });
        if (entry.Preview.Commits.Count > 30)
            block.Children.Add(new TextBlock { Text = L.T("common.andMoreItems", entry.Preview.Commits.Count - 30), Margin = DesignResources.Get<Avalonia.Thickness>("NestedContentIndent"), FontSize = DesignResources.Get<double>("FontSmall") });
        if (entry.Preview.Remotes.Count == 0)
            block.Children.Add(new TextBlock { Text = L.T("push.repositoryNoRemote"), Margin = DesignResources.Get<Avalonia.Thickness>("NestedContentIndent"), FontSize = DesignResources.Get<double>("FontSmall") });
        return block;
    }

    private static (string Remote, string Branch) Target(PushEntry entry)
    {
        var remotes = entry.Preview.Remotes;
        var remote = entry.Preview.UpstreamRemote ?? (remotes.Contains("origin") ? "origin" : remotes.FirstOrDefault() ?? "origin");
        return (remote, entry.Preview.UpstreamBranch ?? entry.Branch.Name);
    }

    private async void Push_Click(object? sender, RoutedEventArgs e)
    {
        var chosen = _entries.Where(x => x.Included && x.Enabled).Select(x => x.Entry).ToList();
        if (chosen.Count == 0)
        {
            ErrorText.Text = L.T("common.selectLeastOneRepository");
            ErrorText.IsVisible = true;
            return;
        }

        var force = ForceBox.IsChecked == true;
        if (force)
        {
            var confirmed = await new ConfirmDialog(L.T("push.forcePushTitle"),
                L.T("push.branchesServerOverwrittenRepositories", string.Join(", ", chosen.Select(c => c.RepositoryName))),
                L.T("push.forcePushButton"), danger: true).ShowDialog<bool>(this);
            if (!confirmed) return;
        }

        var setUpstream = UpstreamBox.IsChecked == true;
        Close(chosen.Select(entry =>
        {
            var (remote, branch) = Target(entry);
            return new PushRequest(remote, entry.Branch.Name, branch, setUpstream && entry.Preview.UpstreamRemote is null, force, entry.RepositoryPath);
        }).ToList());
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
