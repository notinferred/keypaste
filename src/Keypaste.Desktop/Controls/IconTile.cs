using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A header tile or list icon: the item's website's icon where the icon library has one, else its kind's. A warning keeps its tint
/// behind it.
/// </summary>
/// <remarks>An icon a vault stores for an item is never opened or drawn; the file keeps it.</remarks>
[PseudoClasses(":site")]
internal sealed class IconTile : TemplatedControl
{
    /// <summary>The kind's icon, a library ID as <see cref="KpIcon.Icon"/> takes.</summary>
    internal static readonly StyledProperty<string?> IconProperty =
        AvaloniaProperty.Register<IconTile, string?>(nameof(Icon));

    /// <summary>A tool's mark as <see cref="KpIcon.Mark"/> takes, drawn in place of the kind's icon.</summary>
    internal static readonly StyledProperty<string?> MarkProperty =
        AvaloniaProperty.Register<IconTile, string?>(nameof(Mark));

    /// <summary>The drawn edge length of the icon, in pixels.</summary>
    internal static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<IconTile, double>(nameof(Size));

    /// <summary>The item's web address, whose website's icon takes the place of the kind's once it is known.</summary>
    internal static readonly StyledProperty<string?> WebsiteProperty =
        AvaloniaProperty.Register<IconTile, string?>(nameof(Website));

    /// <summary>The website's icon, or null while the kind's shows.</summary>
    internal static readonly StyledProperty<Geometry?> SiteIconProperty =
        AvaloniaProperty.Register<IconTile, Geometry?>(nameof(SiteIcon));

    /// <summary>Where websites' icons come from, set on the shell for every tile in it.</summary>
    internal static readonly AttachedProperty<SiteIcons?> SiteIconsProperty =
        AvaloniaProperty.RegisterAttached<IconTile, Control, SiteIcons?>("SiteIcons", inherits: true);

    private IDisposable? _waiting;
    private bool _attached;

    internal string? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    internal string? Mark
    {
        get => GetValue(MarkProperty);
        set => SetValue(MarkProperty, value);
    }

    internal double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    internal string? Website
    {
        get => GetValue(WebsiteProperty);
        set => SetValue(WebsiteProperty, value);
    }

    internal Geometry? SiteIcon
    {
        get => GetValue(SiteIconProperty);
        private set => SetValue(SiteIconProperty, value);
    }

    public static SiteIcons? GetSiteIcons(Control control) => control.GetValue(SiteIconsProperty);

    public static void SetSiteIcons(Control control, SiteIcons? icons) => control.SetValue(SiteIconsProperty, icons);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        ShowSite();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        ShowSite();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == WebsiteProperty || change.Property == SiteIconsProperty)
        {
            ShowSite();
        }
        else if (change.Property == SiteIconProperty)
        {
            PseudoClasses.Set(":site", SiteIcon is not null);
        }
    }

    // A known icon is set at once, so a row scrolled into view never shows its kind's first.
    private void ShowSite()
    {
        _waiting?.Dispose();
        _waiting = null;
        Geometry? known = null;

        if (_attached && Website is { Length: > 0 } website && GetSiteIcons(this) is { } icons)
        {
            var asking = true;
            _waiting = icons.Show(website, icon =>
            {
                if (asking)
                {
                    known = icon;
                }
                else
                {
                    SiteIcon = icon;
                }
            });
            asking = false;
        }

        SiteIcon = known;
    }
}
