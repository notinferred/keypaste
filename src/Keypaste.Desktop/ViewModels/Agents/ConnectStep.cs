namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>Where the connect sheet is.</summary>
internal enum ConnectStep
{
    /// <summary>Choosing the tool.</summary>
    Tools = 0,

    /// <summary>What connecting changes, whose buttons connect or copy.</summary>
    Changes = 1,

    /// <summary>Connecting again, in the vault alone, an agent the person said isn't theirs.</summary>
    Again = 2,
}
