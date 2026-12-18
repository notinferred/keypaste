namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>A heading in Agents' list, or the look in progress as the list's quiet last row; neither can be chosen.</summary>
internal sealed class AgentListHeading
{
    private readonly Func<string> _title;

    private AgentListHeading(Func<string> title, bool spins)
    {
        _title = title;
        Spins = spins;
    }

    internal static AgentListHeading Connected { get; } = new(() => Resources.Strings.Connected, spins: false);

    internal static AgentListHeading Found { get; } = new(() => Resources.Strings.FoundOnThisComputer, spins: false);

    internal static AgentListHeading Looking { get; } = new(() => Resources.Strings.LookingForAIToolsOnThisComputer, spins: true);

    internal string Title => _title();

    /// <summary>Whether it is the look in progress, drawn with a turning mark.</summary>
    internal bool Spins { get; }

    internal bool IsHeading => !Spins;

    public override string ToString() => Title;
}
