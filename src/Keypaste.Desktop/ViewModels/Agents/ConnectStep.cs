namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>Where the connect sheet is.</summary>
internal enum ConnectStep
{
    /// <summary>Choosing the tool.</summary>
    Tools = 0,

    /// <summary>Choosing what it can see, whose button connects.</summary>
    See = 1,

    /// <summary>Set up, and waiting for the tool to load keypaste.</summary>
    Load = 2,
}
