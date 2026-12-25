using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// An item's header: its tile, its name and its buttons. Where the name would be cut, a button whose words carry the class <c>gives-way</c> shows only
/// its icon and says its words in a tooltip, until the name has room beside the words again. A name still cut says itself whole in a tooltip.
/// </summary>
internal sealed class ItemHeaderLine : Grid
{
    // Each button's width with its words, kept while they are hidden, since hidden words have none.
    private readonly Dictionary<Button, double> _withWords = [];

    private TextBlock? _name;

    protected override Type StyleKeyOverride => typeof(Grid);

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var arranged = base.ArrangeOverride(arrangeSize);

        if (this.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.Classes.Contains("item-title") && text.IsEffectivelyVisible) is not { } name)
        {
            return arranged;
        }

        if (_name != name)
        {
            _name?.PropertyChanged -= OnNameChanged;
            _name = name;
            name.PropertyChanged += OnNameChanged;
        }

        var isCut = name.TextLayout.TextLines.Any(line => line.HasCollapsed);
        ToolTip.SetTip(name, isCut ? name.Text : null);

        var buttons = this.GetVisualDescendants().OfType<Button>().Where(button => button.IsVisible && GivesWay(button)).ToList();

        if (isCut)
        {
            foreach (var button in buttons.Where(button => !_withWords.ContainsKey(button)))
            {
                _withWords[button] = button.DesiredSize.Width;
                ShowIconAlone(button, true);
            }
        }
        else
        {
            var hidden = buttons.Where(_withWords.ContainsKey).ToList();

            if (name.Bounds.Width - name.DesiredSize.Width >= hidden.Sum(button => _withWords[button] - button.DesiredSize.Width))
            {
                foreach (var button in hidden)
                {
                    _withWords.Remove(button);
                    ShowIconAlone(button, false);
                }
            }
        }

        return arranged;
    }

    // Another name can be cut to the width this one had, which alone would not lay the header out again.
    private void OnNameChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == TextBlock.TextProperty)
        {
            InvalidateArrange();
        }
    }

    private static bool GivesWay(Button button) =>
        button.Content is Panel words && words.Children.Any(part => part.Classes.Contains("gives-way"));

    private static void ShowIconAlone(Button button, bool alone)
    {
        button.Classes.Set("icon", alone);
        ToolTip.SetTip(button, alone ? AutomationProperties.GetName(button) : null);
    }
}
