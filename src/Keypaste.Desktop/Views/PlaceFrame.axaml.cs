using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;

namespace Keypaste.Desktop.Views;

/// <summary>
/// A place drawn in the three panes: its sections in the list, the open one in the item pane under its tile, name and one line (DESIGN, final OC-2).
/// Settings and Security draw every screen of theirs in it, so a section that is a screen of its own still reads as the same place.
/// </summary>
internal sealed partial class PlaceFrame : UserControl
{
    internal static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<PlaceFrame, string?>(nameof(Title));

    internal static readonly StyledProperty<string?> CountProperty =
        AvaloniaProperty.Register<PlaceFrame, string?>(nameof(Count));

    internal static readonly StyledProperty<IReadOnlyList<PlaceSection>> SectionsProperty =
        AvaloniaProperty.Register<PlaceFrame, IReadOnlyList<PlaceSection>>(nameof(Sections), []);

    internal static readonly StyledProperty<PlaceSection?> SectionProperty =
        AvaloniaProperty.Register<PlaceFrame, PlaceSection?>(nameof(Section), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    internal static readonly StyledProperty<bool> SectionIsOpenProperty =
        AvaloniaProperty.Register<PlaceFrame, bool>(nameof(SectionIsOpen), defaultValue: true, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    internal static readonly StyledProperty<string?> HeadingProperty =
        AvaloniaProperty.Register<PlaceFrame, string?>(nameof(Heading));

    internal static readonly StyledProperty<bool> HeadingIsMachineNameProperty =
        AvaloniaProperty.Register<PlaceFrame, bool>(nameof(HeadingIsMachineName));

    internal static readonly StyledProperty<bool> PlainTileProperty =
        AvaloniaProperty.Register<PlaceFrame, bool>(nameof(PlainTile));

    internal static readonly StyledProperty<bool> WarnTileProperty =
        AvaloniaProperty.Register<PlaceFrame, bool>(nameof(WarnTile));

    internal static readonly StyledProperty<string?> SubheadingProperty =
        AvaloniaProperty.Register<PlaceFrame, string?>(nameof(Subheading));

    internal static readonly StyledProperty<string?> IconProperty =
        AvaloniaProperty.Register<PlaceFrame, string?>(nameof(Icon));

    internal static readonly StyledProperty<object?> HeaderActionsProperty =
        AvaloniaProperty.Register<PlaceFrame, object?>(nameof(HeaderActions));

    internal static readonly StyledProperty<object?> ListActionsProperty =
        AvaloniaProperty.Register<PlaceFrame, object?>(nameof(ListActions));

    internal static readonly StyledProperty<object?> ListHeadProperty =
        AvaloniaProperty.Register<PlaceFrame, object?>(nameof(ListHead));

    internal static readonly StyledProperty<object?> ListFootProperty =
        AvaloniaProperty.Register<PlaceFrame, object?>(nameof(ListFoot));

    internal static readonly StyledProperty<object?> PageProperty =
        AvaloniaProperty.Register<PlaceFrame, object?>(nameof(Page));

    internal static readonly StyledProperty<DestinationKind> ScreenProperty =
        AvaloniaProperty.Register<PlaceFrame, DestinationKind>(nameof(Screen), DestinationKind.Settings);

    internal static readonly StyledProperty<bool> PageScrollsProperty =
        AvaloniaProperty.Register<PlaceFrame, bool>(nameof(PageScrolls), defaultValue: true);

    internal static readonly DirectProperty<PlaceFrame, object?> ScrolledPageProperty =
        AvaloniaProperty.RegisterDirect<PlaceFrame, object?>(nameof(ScrolledPage), frame => frame.ScrolledPage);

    internal static readonly DirectProperty<PlaceFrame, object?> FixedPageProperty =
        AvaloniaProperty.RegisterDirect<PlaceFrame, object?>(nameof(FixedPage), frame => frame.FixedPage);

    internal static readonly DirectProperty<PlaceFrame, string?> SectionHeadingProperty =
        AvaloniaProperty.RegisterDirect<PlaceFrame, string?>(nameof(SectionHeading), frame => frame.SectionHeading);

    internal static readonly DirectProperty<PlaceFrame, string?> SectionIconProperty =
        AvaloniaProperty.RegisterDirect<PlaceFrame, string?>(nameof(SectionIcon), frame => frame.SectionIcon);

    internal static readonly DirectProperty<PlaceFrame, IReadOnlyList<PlaceSection>> ListedSectionsProperty =
        AvaloniaProperty.RegisterDirect<PlaceFrame, IReadOnlyList<PlaceSection>>(nameof(ListedSections), frame => frame.ListedSections);

    private readonly ListBox _sections;
    private bool _choosing;
    private IReadOnlyList<PlaceSection> _listed = [];

    public PlaceFrame()
    {
        AvaloniaXamlLoader.Load(this);

        var split = this.FindControl<ListDetail>("Split")!;
        _sections = this.FindControl<ListBox>("PlaceSections")!;
        _sections.ContainerPrepared += (_, e) =>
        {
            // A heading names the rows under it, and a rule sets groups apart; neither can be chosen.
            var heading = e.Container.DataContext is PlaceSection { IsHeading: true };
            e.Container.Focusable = !heading;
            e.Container.IsEnabled = !heading;
            e.Container.Classes.Set("heading", heading);
            e.Container.Classes.Set("rule", e.Container.DataContext is PlaceSection { IsRule: true });
        };
        _sections.SelectionChanged += (_, _) =>
        {
            if (!_choosing)
            {
                Choose(_sections.SelectedItem as PlaceSection);
            }
        };

        // Choosing the section already selected is no change, so a press or Return on its row reopens it, or leaves a screen under it.
        _sections.AddHandler(TappedEvent, (_, _) => Reopen());
        _sections.AddHandler(
            KeyUpEvent,
            (_, e) =>
            {
                if (e.Key is Key.Enter or Key.Space)
                {
                    Reopen();
                }
            });

        this.FindControl<Button>("BackToSections")!.Click += (_, _) => SectionIsOpen = false;

        split.PropertyChanged += (_, e) =>
        {
            if (e.Property == ListDetail.ShowsBackProperty)
            {
                Dispatcher.UIThread.Post(
                    () =>
                    {
                        if (TopLevel.GetTopLevel(this) is Window { IsVisible: true } window && KeyboardIsHere(window))
                        {
                            Control next = split.ShowsBack ? this.FindControl<Button>("BackToSections")! : _sections;
                            next.Focus(NavigationMethod.Tab);
                        }
                    },
                    DispatcherPriority.Loaded);
            }
        };
    }

    /// <summary>The place's name, at the head of its list.</summary>
    internal string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>The count beside the place's name, such as Security's findings, or none.</summary>
    internal string? Count
    {
        get => GetValue(CountProperty);
        set => SetValue(CountProperty, value);
    }

    /// <summary>The list as drawn: <see cref="Sections"/> with a rule before each that starts a group.</summary>
    internal IReadOnlyList<PlaceSection> ListedSections => _listed;

    internal IReadOnlyList<PlaceSection> Sections
    {
        get => GetValue(SectionsProperty);
        set => SetValue(SectionsProperty, value);
    }

    /// <summary>The section in view; one shown by a screen of its own is fixed by that screen.</summary>
    internal PlaceSection? Section
    {
        get => GetValue(SectionProperty);
        set => SetValue(SectionProperty, value);
    }

    /// <summary>Whether the section stands where a narrow window would otherwise show the list.</summary>
    internal bool SectionIsOpen
    {
        get => GetValue(SectionIsOpenProperty);
        set => SetValue(SectionIsOpenProperty, value);
    }

    /// <summary>The open section's name in its header, where it is not the section's own, such as the vault's name for This vault.</summary>
    internal string? Heading
    {
        get => GetValue(HeadingProperty);
        set => SetValue(HeadingProperty, value);
    }

    /// <summary>Whether the header's tile is the neutral one, the control fill with its icon muted, as Settings' drawings draw it.</summary>
    internal bool PlainTile
    {
        get => GetValue(PlainTileProperty);
        set => SetValue(PlainTileProperty, value);
    }

    /// <summary>Whether the header's tile is the warning one, as a finding's drawing draws it.</summary>
    internal bool WarnTile
    {
        get => GetValue(WarnTileProperty);
        set => SetValue(WarnTileProperty, value);
    }

    /// <summary>Whether the heading is a machine name, drawn in the monospace.</summary>
    internal bool HeadingIsMachineName
    {
        get => GetValue(HeadingIsMachineNameProperty);
        set => SetValue(HeadingIsMachineNameProperty, value);
    }

    /// <summary>The one muted line under the heading.</summary>
    internal string? Subheading
    {
        get => GetValue(SubheadingProperty);
        set => SetValue(SubheadingProperty, value);
    }

    /// <summary>The tile's icon, where it is not the section's own.</summary>
    internal string? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>The header's buttons at its right, such as Check for updates.</summary>
    internal object? HeaderActions
    {
        get => GetValue(HeaderActionsProperty);
        set => SetValue(HeaderActionsProperty, value);
    }

    /// <summary>The list header's buttons at its right, such as Agents' +.</summary>
    internal object? ListActions
    {
        get => GetValue(ListActionsProperty);
        set => SetValue(ListActionsProperty, value);
    }

    /// <summary>What sits above the list's rows, such as a vault chooser.</summary>
    internal object? ListHead
    {
        get => GetValue(ListHeadProperty);
        set => SetValue(ListHeadProperty, value);
    }

    /// <summary>What sits under the list's rows.</summary>
    internal object? ListFoot
    {
        get => GetValue(ListFootProperty);
        set => SetValue(ListFootProperty, value);
    }

    /// <summary>The section's content, under its header.</summary>
    internal object? Page
    {
        get => GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    /// <summary>The screen drawing the frame, such as Diagnostics under Settings' About.</summary>
    internal DestinationKind Screen
    {
        get => GetValue(ScreenProperty);
        set => SetValue(ScreenProperty, value);
    }

    /// <summary>Whether the frame scrolls the page; false for a page that scrolls itself.</summary>
    internal bool PageScrolls
    {
        get => GetValue(PageScrollsProperty);
        set => SetValue(PageScrollsProperty, value);
    }

    internal object? ScrolledPage => PageScrolls ? Page : null;

    internal object? FixedPage => PageScrolls ? null : Page;

    internal string? SectionHeading => Heading ?? Section?.Title;

    internal string? SectionIcon => Icon ?? Section?.Icon;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        base.OnPropertyChanged(change);

        if (change.Property == SectionProperty && _sections is not null)
        {
            Select(Section);
        }

        if (change.Property == SectionProperty || change.Property == HeadingProperty)
        {
            RaisePropertyChanged(SectionHeadingProperty, null, SectionHeading);
        }

        if (change.Property == PageProperty || change.Property == PageScrollsProperty)
        {
            RaisePropertyChanged(ScrolledPageProperty, null, ScrolledPage);
            RaisePropertyChanged(FixedPageProperty, null, FixedPage);
        }

        if (change.Property == SectionProperty || change.Property == IconProperty)
        {
            RaisePropertyChanged(SectionIconProperty, null, SectionIcon);
        }

        if (change.Property == SectionsProperty)
        {
            var listed = _listed;
            _listed = PlaceSection.Listed(Sections);
            RaisePropertyChanged(ListedSectionsProperty, listed, _listed);
        }

        if (change.Property == SectionsProperty && _sections is not null)
        {
            Dispatcher.UIThread.Post(() => Select(Section), DispatcherPriority.Loaded);
        }
    }

    private void Select(PlaceSection? section)
    {
        _choosing = true;

        try
        {
            _sections.SelectedItem = section;
        }
        finally
        {
            _choosing = false;
        }
    }

    private void Reopen()
    {
        if (Section is { } section && section.Screen != Screen)
        {
            (this.FindAncestorOfType<ShellView>()?.DataContext as ShellViewModel)?.OpenSection(section);
            return;
        }

        SectionIsOpen = true;
    }

    private void Choose(PlaceSection? chosen)
    {
        if (chosen is null || chosen == Section || chosen.IsHeading)
        {
            return;
        }

        // Settings' sections and Security's findings open on the screen in view.
        if (chosen.Screen == Screen && Screen is DestinationKind.Settings or DestinationKind.Recommendations)
        {
            Section = chosen;
            SectionIsOpen = true;
            return;
        }

        // Another screen draws the section, so the list keeps showing this one until the shell moves there.
        Select(Section);
        (this.FindAncestorOfType<ShellView>()?.DataContext as ShellViewModel)?.OpenSection(chosen);
    }

    private bool KeyboardIsHere(Window window) => window.FocusManager?.GetFocusedElement() is not Visual focused || this.IsVisualAncestorOf(focused);
}
