using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Controls;

/// <summary>Links on one line with a dot between each two that show, whichever those are, and none at either end. The view writes only the links, and a screen reader reads only them.</summary>
internal sealed class LinkRow : StackPanel
{
    public LinkRow() => Orientation = Orientation.Horizontal;

    protected override void OnInitialized()
    {
        base.OnInitialized();

        foreach (var link in Children)
        {
            link.PropertyChanged += OnLinkChanged;
        }

        for (var at = Children.Count - 1; at > 0; at--)
        {
            var dot = new TextBlock { Text = UseText.DetailSeparator };
            AutomationProperties.SetAccessibilityView(dot, AccessibilityView.Raw);
            Children.Insert(at, dot);
        }

        ShowDots();
    }

    private void OnLinkChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty)
        {
            ShowDots();
        }
    }

    // The links are the even children, each after the first with its dot before it.
    private void ShowDots()
    {
        var follows = false;

        for (var at = 0; at < Children.Count; at += 2)
        {
            var isShown = Children[at].IsVisible;

            if (at > 0)
            {
                Children[at - 1].IsVisible = follows && isShown;
            }

            follows |= isShown;
        }
    }
}
