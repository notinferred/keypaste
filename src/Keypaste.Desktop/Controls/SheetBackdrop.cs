using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Metadata;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>A sheet's backdrop that builds its view on first open and keeps it for later visits.</summary>
internal sealed class SheetBackdrop : Border
{
    [TemplateContent(TemplateResultType = typeof(Control))]
    public object? View { get; set; }

    protected override Type StyleKeyOverride => typeof(Border);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShowView();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsVisibleProperty && this.IsAttachedToVisualTree())
        {
            ShowView();
        }
    }

    private void ShowView()
    {
        if (IsVisible && Child is null && View is not null)
        {
            Child = TemplateContent.Load(View)?.Result;
        }
    }
}
