namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>A tool the Connect sheet found, as its row ticks it: its name, what keypaste found, and whether it is the one being connected.</summary>
internal sealed partial class ConnectChoice : ObservableObject
{
    internal ConnectChoice(AgentRow row)
    {
        Row = row;
        Status = row.OffersConnect ? Resources.Strings.Found : row.State;
    }

    /// <summary>The tool's row on Agents.</summary>
    internal AgentRow Row { get; }

    /// <summary>The tool's name.</summary>
    internal string Title => Row.Title;

    /// <summary>What keypaste found: Found, or the state of one it can't connect here.</summary>
    internal string Status { get; }

    /// <summary>Whether it can be chosen: a tool keypaste can connect.</summary>
    internal bool CanChoose => Row.OffersConnect;

    /// <summary>Whether it is the tool the sheet connects.</summary>
    [ObservableProperty]
    internal partial bool IsChosen { get; set; }
}
