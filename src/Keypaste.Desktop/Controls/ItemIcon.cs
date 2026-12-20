using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Keypaste.Core;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// An item's icon (DESIGN, List row and Item header): the icon its vault stores, in its own colours, else its kind's icon; <c>:stored</c>
/// while it shows the stored one, which <c>Classes="tile"</c> draws on the plain control fill in place of the kind's tint.
/// </summary>
/// <remarks>
/// Only a stored icon <see cref="StoredIconPicture"/> accepts and decodes is drawn, at no more than <see cref="Size"/>; any other
/// leaves the kind's icon. Nothing is ever fetched.
/// </remarks>
internal sealed class ItemIcon : TemplatedControl
{
    /// <summary>The kind's icon, a library ID as <see cref="KpIcon.Icon"/> takes.</summary>
    internal static readonly StyledProperty<string?> IconProperty =
        AvaloniaProperty.Register<ItemIcon, string?>(nameof(Icon));

    /// <summary>The icon the vault stores for the item, or null for none.</summary>
    internal static readonly StyledProperty<StoredIcon?> StoredProperty =
        AvaloniaProperty.Register<ItemIcon, StoredIcon?>(nameof(Stored));

    /// <summary>The drawn edge length of either icon, in pixels.</summary>
    internal static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<ItemIcon, double>(nameof(Size), 16d);

    /// <summary>The stored icon as decoded, or null while the kind's icon shows.</summary>
    internal static readonly DirectProperty<ItemIcon, Bitmap?> PictureProperty =
        AvaloniaProperty.RegisterDirect<ItemIcon, Bitmap?>(nameof(Picture), icon => icon.Picture);

    private Bitmap? _picture;

    internal string? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    internal StoredIcon? Stored
    {
        get => GetValue(StoredProperty);
        set => SetValue(StoredProperty, value);
    }

    internal double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    internal Bitmap? Picture
    {
        get => _picture;
        private set
        {
            SetAndRaise(PictureProperty, ref _picture, value);
            PseudoClasses.Set(":stored", value is not null);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if ((change.Property == StoredProperty || change.Property == SizeProperty) && VisualRoot is not null)
        {
            Draw();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Draw();
    }

    // Decoded for the screen's pixels where the icon stands, so it is sharp at 2× and never decoded larger than it is drawn.
    private void Draw()
    {
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        Picture = Stored is { } stored && Size > 0 ? StoredIconPicture.Decode(stored, (int)Math.Ceiling(Size * scaling)) : null;
    }
}
