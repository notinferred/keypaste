using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Metadata;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>A part made the first time it shows and kept from then on, for a view made often whose part is seldom seen; hidden until its IsVisible says otherwise.</summary>
/// <remarks>A hidden control costs as much to make as a shown one: it is given every style that names its type, whether or not it has the style's class.</remarks>
internal sealed class MadeWhenShown : Decorator
{
    // Visible by default, a binding with no item to read yet would show the part, and so make it.
    static MadeWhenShown() => IsVisibleProperty.OverrideDefaultValue<MadeWhenShown>(false);

    [Content]
    [TemplateContent(TemplateResultType = typeof(Control))]
    public object? Part { get; set; }

    // Only here has every binding and style that hides the part been read; before, it would seem shown.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Make();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsVisibleProperty && this.IsAttachedToVisualTree())
        {
            Make();
        }
    }

    private void Make()
    {
        if (IsVisible && Child is null && Part is not null)
        {
            Child = TemplateContent.Load(Part)?.Result;
        }
    }
}
