using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.Styles;
using Branches.App.ViewModels;

namespace Branches.App.Views;

public partial class FileContentView
{
    private Flyout? _annotationFlyout;

    private void BlameMenu_Opening(object? sender, CancelEventArgs e) => e.Cancel = _model?.CanAnnotate != true && !_textSelection.HasSelection;

    private async void ToggleBlame_Click(object? sender, RoutedEventArgs e)
    {
        if (_model is { } model) await model.ToggleBlameAsync();
    }

    private void ChangeMarker_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DiffHunk hunk } button) return;
        var content = CreateAnnotationPanel();
        AddVersion(DiffLineKind.Removed, L.T("fileView.lineBefore"), "DiffRemovedBrush");
        AddVersion(DiffLineKind.Added, L.T("fileView.lineAfter"), "DiffAddedBrush");
        ShowAnnotation(button, content);

        void AddVersion(DiffLineKind kind, string label, string brush)
        {
            content.Children.Add(new TextBlock { Text = label, FontWeight = FontWeight.SemiBold });
            var lines = hunk.Lines.Where(line => line.Kind == kind).ToList();
            if (lines.Count == 0)
            {
                content.Children.Add(SecondaryText(L.T("fileView.noLines")));
                return;
            }
            var text = new SelectableTextBlock
            {
                Text = string.Join('\n', lines.Select(line => line.Text)),
                TextWrapping = TextWrapping.NoWrap,
                FontFamily = DesignResources.Get<FontFamily>("MonoFont")
            };
            content.Children.Add(new Border
            {
                Background = DesignResources.Get<IBrush>(brush),
                CornerRadius = DesignResources.Get<CornerRadius>("RadiusMd"),
                Padding = DesignResources.Get<Thickness>("InsetSmall"),
                Child = new ScrollViewer
                {
                    MaxHeight = 160,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = text
                }
            });
        }
    }

    private async void BlameAuthor_Click(object? sender, RoutedEventArgs e)
    {
        if (_model is not { } model || sender is not Button { DataContext: CodeLineRow { Blame: { Hash: not null } line } } button)
            return;

        var content = CreateAnnotationPanel();
        content.Children.Add(new TextBlock
        {
            Text = line.Subject, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
            MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis
        });
        content.Children.Add(SecondaryText($"{line.Author} · {line.Date.ToLocalTime().ToString("g", CultureInfo.CurrentUICulture)}"));
        content.Children.Add(new SelectableTextBlock { Text = line.Hash, FontFamily = DesignResources.Get<FontFamily>("MonoFont"), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(SecondaryText($"{line.Path}:{line.OriginalNumber}"));
        var body = new TextBlock { Text = L.T("common.loading"), TextWrapping = TextWrapping.Wrap };
        content.Children.Add(new ScrollViewer { MaxHeight = 176, Content = body });
        var flyout = ShowAnnotation(button, content);

        using var cancellation = new CancellationTokenSource();
        flyout.Closed += Cancel;
        try
        {
            var (details, diff) = await model.ReadBlameCommitAsync(line, cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            body.Text = details.Body;
            body.IsVisible = !string.IsNullOrWhiteSpace(details.Body);
            if (diff is not null)
            {
                var action = new Button { Name = "ShowBlameDiff", Content = L.T("fileView.blameShowDiff"), HorizontalAlignment = HorizontalAlignment.Left };
                action.Click += (_, _) =>
                {
                    if (TopLevel.GetTopLevel(this) is not Window owner) return;
                    flyout.Hide();
                    var window = new DiffWindow(diff) { Questions = Questions };
                    window.CaptureProject(QuestionPanel.SourceProject);
                    window.Show(owner);
                };
                content.Children.Add(action);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is GitOperationException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            body.Text = ex is GitOperationException git ? GitErrorFormatter.Describe(git).Title : ex.Message;
            body.Foreground = DesignResources.Get<IBrush>("ErrorTextBrush");
        }
        finally { flyout.Closed -= Cancel; }

        void Cancel(object? sender, EventArgs e) => cancellation.Cancel();
    }

    private StackPanel CreateAnnotationPanel() => new()
    {
        Spacing = DesignResources.Get<double>("GapIcon"),
        Width = Math.Clamp(Bounds.Width - 40, 220, 420)
    };

    private static TextBlock SecondaryText(string text) => new()
    {
        Text = text,
        Foreground = DesignResources.Get<IBrush>("SecondaryTextBrush"),
        TextWrapping = TextWrapping.Wrap
    };

    private Flyout ShowAnnotation(Button anchor, Control content)
    {
        _annotationFlyout?.Hide();
        var flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.SlideX |
                PopupPositionerConstraintAdjustment.FlipY | PopupPositionerConstraintAdjustment.SlideY,
            Content = content
        };
        _annotationFlyout = flyout;
        anchor.Flyout = flyout;
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(anchor.Flyout, flyout)) anchor.Flyout = null;
            if (ReferenceEquals(_annotationFlyout, flyout)) _annotationFlyout = null;
        };
        flyout.ShowAt(anchor);
        return flyout;
    }
}
