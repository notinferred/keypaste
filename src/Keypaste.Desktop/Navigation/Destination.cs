using Keypaste.Desktop.Resources;
namespace Keypaste.Desktop.Navigation;

/// <summary>The screens the shell can show.</summary>
internal enum DestinationKind
{
    /// <summary>Every entry in the vault: logins, keys, notes. The sidebar calls it All items.</summary>
    Entries = 0,

    /// <summary>A project's variables, reached from its sidebar row or Items' "+" menu.</summary>
    EnvSets = 1,

    /// <summary>What agents are asking for and have been granted. The sidebar calls it Agents.</summary>
    AgentActivity = 2,

    /// <summary>The audit log, Security's Activity log.</summary>
    Log = 3,

    /// <summary>Settings.</summary>
    Settings = 4,

    /// <summary>The recycle bin, and the way back out of it.</summary>
    Trash = 5,

    /// <summary>The share links made from this vault, Security's Shared links.</summary>
    Sharing = 6,

    /// <summary>The paths and version this app uses, opened from Settings › About.</summary>
    Diagnostics = 9,

    /// <summary>Security: keys left in notes, dropped project tags, weak passwords and reminders to review.</summary>
    Recommendations = 11,

    /// <summary>What isn't set up yet and can be on this computer, at the sidebar's foot only while it lists something.</summary>
    Suggestions = 12,
}

/// <summary>
/// One screen, and everything the sidebar and the keyboard need to know about it.
/// </summary>
/// <param name="Kind">Which screen.</param>
/// <param name="Says">What the sidebar, or the Back button of a screen under it, shows.</param>
/// <param name="Icon">The interface icon's ID, drawn from <c>Icon.&lt;name&gt;</c> in Theme/Icons/Icons.axaml.</param>
/// <param name="OwnsHeader">
/// Whether the screen draws its own title and padding; for one that does not, the shell draws an h1
/// with its title above it.
/// </param>
/// <param name="Parent">The screen a screen sits under, or null for a place of the sidebar's own.</param>
/// <param name="InSidebar">Whether the screen is reached from its place's own list, a vault's sidebar or Settings' sections, rather than by Back.</param>
/// <param name="ComesAndGoes">Whether the sidebar shows the place only at times, so no digit or menu reaches it.</param>
internal sealed record Destination(
    DestinationKind Kind,
    Func<string> Says,
    string Icon,
    bool OwnsHeader = false,
    DestinationKind? Parent = null,
    bool InSidebar = false,
    bool ComesAndGoes = false)
{
    internal string Title => Says();

    /// <summary>The digit that reaches it with the platform's command modifier, or 0 for a screen under a place and a place that comes and goes.</summary>
    internal int Shortcut => Destinations.ShortcutOf(this);

    /// <summary>Whether it is a place of the sidebar's own rather than a screen under one.</summary>
    internal bool IsPlace => Parent is null;

    /// <summary>Whether Back leaves it: a screen under a place that the sidebar does not list.</summary>
    internal bool HasBack => !IsPlace && !InSidebar;
}

/// <summary>The screens: the four places in the digits' order, Suggestions, then the screens under them.</summary>
internal static class Destinations
{
    /// <summary>Every screen the app has.</summary>
    internal static IReadOnlyList<Destination> All { get; } =
    [
        new(DestinationKind.Entries, () => Strings.AllItems, "layers", OwnsHeader: true),
        new(DestinationKind.AgentActivity, () => Strings.Agents, "shield", OwnsHeader: true),
        new(DestinationKind.Recommendations, () => Strings.Security, "scan", OwnsHeader: true),
        new(DestinationKind.Settings, () => Strings.Settings, "settings", OwnsHeader: true),
        new(DestinationKind.Suggestions, () => Strings.Suggestions, "info", OwnsHeader: true, ComesAndGoes: true),
        new(DestinationKind.EnvSets, () => Strings.Projects, "braces", OwnsHeader: true, Parent: DestinationKind.Entries, InSidebar: true),
        new(DestinationKind.Trash, () => Strings.Trash, "trash", OwnsHeader: true, Parent: DestinationKind.Entries, InSidebar: true),
        new(DestinationKind.Log, () => Strings.ActivityLog, "activity", OwnsHeader: true, Parent: DestinationKind.Recommendations, InSidebar: true),
        new(DestinationKind.Sharing, () => Strings.SharedLinks, "link", OwnsHeader: true, Parent: DestinationKind.Recommendations, InSidebar: true),
        new(DestinationKind.Diagnostics, () => Strings.Diagnostics, "bug", OwnsHeader: true, Parent: DestinationKind.Settings, InSidebar: true),
    ];

    /// <summary>The four places always there, in the order the digits count.</summary>
    internal static IReadOnlyList<Destination> Places { get; } = [.. All.Where(d => d.IsPlace && !d.ComesAndGoes)];

    internal static Destination Of(DestinationKind kind) => All.Single(d => d.Kind == kind);

    /// <summary>The place a screen is under, however deep, or the screen itself when it is a place.</summary>
    internal static Destination PlaceOf(Destination destination) =>
        destination.Parent is { } parent ? PlaceOf(Of(parent)) : destination;

    /// <summary>The screen Back goes to: the one a screen sits under, or the screen itself when it is a place.</summary>
    internal static Destination UpOf(Destination destination) =>
        destination.Parent is { } parent ? Of(parent) : destination;

    internal static int ShortcutOf(Destination destination)
    {
        var position = 0;

        foreach (var place in Places)
        {
            position++;

            if (place.Kind == destination.Kind)
            {
                return position;
            }
        }

        return 0;
    }
}
