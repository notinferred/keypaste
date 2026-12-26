using System.Globalization;
using Keypaste.Desktop.Navigation;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>A place at the sidebar's foot, Suggestions, Security, Agents or Settings: its icon, its count and, for Agents, its answering status.</summary>
internal sealed partial class NavItem : ObservableObject
{
    internal NavItem(Destination destination)
    {
        Destination = destination;
    }

    internal Destination Destination { get; }

    internal string Title => Destination.Title;

    internal string Icon => Destination.Icon;

    /// <summary>The row's automation id, which no language changes.</summary>
    internal string AutomationId => $"Rail{Destination.Kind}";

    /// <summary>The number at the right of the row, or empty. Warnings have a mark of their own.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBadge), nameof(ShowsWaiting), nameof(ShowsCount), nameof(RailName))]
    internal partial string Count { get; set; } = string.Empty;

    /// <summary>Whether the row reports if agents can reach this vault.</summary>
    internal bool HasDot { get; init; }

    /// <summary>While the vault in view is locked, its lock screen says what agents get.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsDot), nameof(DotWords), nameof(RailName), nameof(RailTip))]
    internal partial bool DotHidden { get; set; }

    /// <summary>Only a refusal or a stopped service needs a warning mark.</summary>
    internal bool ShowsDot => HasDot && !DotHidden && (DotStopped || DotDanger);

    /// <summary>Whether this app is answering agents for the vault.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DotWords), nameof(RailName), nameof(RailTip), nameof(DotStopped), nameof(ShowsDot))]
    internal partial bool DotLive { get; set; }

    /// <summary>Whether the mark is a red diamond: this app holds the vault and refuses every agent request.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DotWords), nameof(RailName), nameof(RailTip), nameof(DotStopped), nameof(ShowsDot))]
    internal partial bool DotDanger { get; set; }

    /// <summary>Whether the mark is a ring: this app is not answering agents for the vault.</summary>
    internal bool DotStopped => !DotLive && !DotDanger;

    /// <summary>Whether Agents carries the agent mark (DESIGN, Sidebar row): an agent holds access to this vault.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RailName), nameof(RailTip))]
    internal partial bool HasAgentMark { get; set; }

    /// <summary>Whether the badge shows: Security's count of what needs review, Agents' of the requests waiting.</summary>
    internal bool HasBadge => Count.Length > 0;

    /// <summary>Whether the count is of requests waiting for the person, on Agents, which stands out rather than counting quietly.</summary>
    internal bool ShowsWaiting => HasDot && HasBadge;

    /// <summary>Whether the count shows quietly, as a place's does.</summary>
    internal bool ShowsCount => !HasDot && HasBadge;

    /// <summary>The accessible name and tooltip say the status even while there is no warning mark.</summary>
    internal string DotWords => !HasDot || DotHidden ? string.Empty : DotDanger ? "Refusing agents" : DotLive ? "Answering agents" : "Not answering agents";

    /// <summary>What the row adds to its state, as its tooltip and automation help text, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RailTip))]
    internal partial string? Detail { get; set; }

    /// <summary>How many requests are waiting for an answer, which the row's accessible name says.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RailName))]
    internal partial int Waiting { get; set; }

    /// <summary>The row for a screen reader: the icon rail hides counts, so the name includes status and counts.</summary>
    internal string RailName => string.Join(", ", new[] { Title, DotWords, HasAgentMark ? Resources.Strings.AnAgentHasAccess : string.Empty, Waiting > 0 ? string.Create(CultureInfo.InvariantCulture, $"{Waiting} waiting") : string.Empty, HasDot ? string.Empty : Count }.Where(part => part.Length > 0));

    /// <summary>The row's tooltip: the place, and what the row would say beside it if there were room.</summary>
    internal string RailTip => string.Join(" · ", new[] { Title, DotWords, HasAgentMark ? Resources.Strings.AnAgentHasAccess : string.Empty, Detail ?? string.Empty }.Where(part => part.Length > 0));

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    public override string ToString() => string.Join(", ", new[] { Title, Count, DotWords }.Where(part => part.Length > 0));
}
