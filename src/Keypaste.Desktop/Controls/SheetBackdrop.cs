using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Metadata;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>A sheet's backdrop that builds its view on first open and keeps it for later visits.</summary>
internal sealed class SheetBackdrop : Border
{
    internal static readonly StyledProperty<ICommand?> OutsideCommandProperty = AvaloniaProperty.Register<SheetBackdrop, ICommand?>(nameof(OutsideCommand));

    /// <summary>What a press on the backdrop itself, outside the sheet, does; null to do nothing.</summary>
    internal ICommand? OutsideCommand
    {
        get => GetValue(OutsideCommandProperty);
        set => SetValue(OutsideCommandProperty, value);
    }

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

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (ReferenceEquals(e.Source, this) && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && OutsideCommand?.CanExecute(null) == true)
        {
            e.Handled = true;
            OutsideCommand.Execute(null);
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
