namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>Where the connect sheet is.</summary>
internal enum ConnectStep
{
    /// <summary>Choosing the tool.</summary>
    Tools = 0,

    /// <summary>What connecting changes, and choosing what it can see, whose buttons connect or copy.</summary>
    See = 1,

    /// <summary>Set up or copied, and waiting for the tool to load keypaste.</summary>
    Load = 2,
}
