using Keypaste.Core;
using Keypaste.Desktop.Navigation;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>One row of a place's list, such as a Settings section or Security's Shared links, whose words are read each time for the language in force.</summary>
/// <param name="name">The list's words for it.</param>
/// <param name="icon">The interface icon its row and its pane's tile draw.</param>
/// <param name="screen">The screen that shows it: the place itself, or a screen of its own drawn in the same frame.</param>
/// <param name="automationId">Its row's automation id, which no language changes.</param>
/// <param name="startsGroup">Whether a hairline sets it apart from the rows above it.</param>
internal sealed class PlaceSection(Func<string> name, string icon, DestinationKind screen, string automationId, bool startsGroup = false)
{
    /// <summary>A heading among Security's findings, such as Reused, which names the rows under it and is never chosen.</summary>
    internal static PlaceSection Heading(string kind) => new(() => kind, string.Empty, DestinationKind.Recommendations, string.Empty) { IsHeading = true };

    /// <summary>A finding's row in Security's list, opening its page under Findings (210).</summary>
    internal static PlaceSection Of(Security.FindingRow finding)
    {
        ArgumentNullException.ThrowIfNull(finding);

        return new(() => finding.Title, finding.Icon, DestinationKind.Recommendations, "Finding:" + finding.Key) { Finding = finding };
    }

    /// <summary>Whether it is a heading over rows rather than a row.</summary>
    internal bool IsHeading { get; private init; }

    /// <summary>The finding it opens, or null for a section.</summary>
    internal Security.FindingRow? Finding { get; private init; }

    /// <summary>What its row says at its end, such as a finding's vault.</summary>
    internal string Sub => Finding?.Sub ?? string.Empty;

    /// <summary>Whether its words are a machine name, drawn in the monospace.</summary>
    internal bool IsMachineName => Finding?.IsMachineName == true;

    /// <summary>Whether a row's words are muted, as a dismissed finding's are.</summary>
    internal bool IsMuted => Finding?.IsDismissed == true;

    internal string Icon => icon;

    internal StoredIcon? StoredIcon => Finding?.StoredIcon;

    internal DestinationKind Screen => screen;

    internal string AutomationId => automationId;

    internal bool StartsGroup => startsGroup;

    internal string Title => name();

    public override string ToString() => name();
}
