using Avalonia.Markup.Xaml;

namespace Branches.App.Localization;

/// <summary>Translates text in markup: <c>Text="{l:T 'Switch'}"</c>.</summary>
public sealed class TExtension(string text) : MarkupExtension
{
    public string Text { get; } = text;

    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
}
