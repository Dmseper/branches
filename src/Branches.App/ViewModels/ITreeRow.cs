using System.ComponentModel;

namespace Branches.App.ViewModels;

public interface ITreeRow : INotifyPropertyChanged
{
    IReadOnlyList<ITreeRow> Children { get; }
    ITreeRow? Parent { get; set; }
    bool IsExpanded { get; set; }
    int Depth { get; }

    // A programmatic selection must be visible before ListBox resolves its index.
    internal static void Reveal(ITreeRow? row)
    {
        for (var parent = row?.Parent; parent is not null; parent = parent.Parent)
            parent.IsExpanded = true;
    }
}
