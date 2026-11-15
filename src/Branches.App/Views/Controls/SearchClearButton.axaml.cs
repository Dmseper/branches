using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Branches.App.Views.Controls;

/// <summary>Clears the search field without losing its binding or input focus.</summary>
public partial class SearchClearButton : UserControl
{
    public static readonly StyledProperty<TextBox?> TargetProperty =
        AvaloniaProperty.Register<SearchClearButton, TextBox?>(nameof(Target));

    public TextBox? Target
    {
        get => GetValue(TargetProperty);
        set => SetValue(TargetProperty, value);
    }

    public SearchClearButton() => InitializeComponent();

    private void Clear_Click(object? sender, RoutedEventArgs e)
    {
        if (Target is not { } target) return;
        target.SetCurrentValue(TextBox.TextProperty, "");
        target.Focus();
        e.Handled = true;
    }
}
