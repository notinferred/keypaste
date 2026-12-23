namespace Keypaste.Core.Clients;

/// <summary>Whether an AI tool found on this computer has keypaste in its own configuration.</summary>
public enum McpToolState
{
    /// <summary>Its configuration holds keypaste's entry.</summary>
    Connected,

    /// <summary>Its configuration holds no keypaste entry.</summary>
    NotConnected,

    /// <summary>keypaste cannot read whether its configuration holds keypaste; Connect still works, because it first removes any earlier entry.</summary>
    CannotTell,

    /// <summary>It is installed, but keypaste cannot start it or cannot tell where its file is, so it cannot be connected.</summary>
    Problem,
}

/// <summary>What the Agents screen says of a found tool.</summary>
/// <param name="State">Whether it is connected.</param>
/// <param name="Reason">Why keypaste cannot tell, or what stands in the way; null otherwise.</param>
public sealed record McpToolPresence(McpToolState State, string? Reason);

/// <summary>One AI tool of the catalogue found on this computer, and what its own configuration says.</summary>
/// <param name="Tool">The catalogue's tool.</param>
/// <param name="Detection">What <see cref="McpClientSetup.Locate"/> found.</param>
/// <param name="Reading">What <see cref="McpClientConfig.Read"/> found, or null for a tool with a problem.</param>
public sealed record McpToolFinding(McpClient Tool, McpClientDetection Detection, McpEntryReading? Reading)
{
    /// <summary>Gets whether the tool is connected, as a person reads it.</summary>
    public McpToolPresence Presence => (Detection.Problem, Reading?.Presence) switch
    {
        ({ } problem, _) => new McpToolPresence(McpToolState.Problem, problem),
        (_, McpEntryPresence.Present) => new McpToolPresence(McpToolState.Connected, Reason: null),
        (_, McpEntryPresence.Absent) => new McpToolPresence(McpToolState.NotConnected, Reason: null),
        _ => new McpToolPresence(McpToolState.CannotTell, Reading?.Reason),
    };
}

/// <summary>Looks for every AI tool the catalogue connects on a machine, starting none of them and changing nothing.</summary>
/// <remarks>
/// A tool is started only once the person picks it (THREATS T-40), so one whose command no longer starts is still found
/// here. Nothing is written or kept: a found tool's configuration is read read-only by <see cref="McpClientConfig.Read"/>,
/// which keeps only whether keypaste is in it and what keypaste's entry starts.
/// </remarks>
public static class McpToolSurvey
{
    /// <summary>Finds the tools of <paramref name="machine"/>'s platform that look installed, and reads whether each holds keypaste.</summary>
    /// <param name="machine">Where to look.</param>
    /// <param name="cancellationToken">Ends the wait at once; no further configuration is read after the cancel.</param>
    /// <returns>One finding per tool found, in catalogue order.</returns>
    /// <exception cref="OperationCanceledException">The wait was cancelled.</exception>
    public static Task<IReadOnlyList<McpToolFinding>> LookAsync(McpClientMachine machine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);

        return Task.Run(() => Look(machine, McpClientConfig.Read, cancellationToken), cancellationToken).WaitAsync(cancellationToken);
    }

    /// <summary>Looks for each tool, reading its configuration through <paramref name="read"/> only when it was found, has no problem and the survey was not cancelled.</summary>
    internal static IReadOnlyList<McpToolFinding> Look(McpClientMachine machine, Func<McpClient, McpClientMachine, McpEntryReading> read, CancellationToken cancellationToken)
    {
        List<McpToolFinding> found = [];

        foreach (var tool in McpClientCatalog.For(machine.Platform))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (McpClientSetup.Locate(tool, machine) is { Found: true } located)
            {
                found.Add(new McpToolFinding(tool, located, located.Problem is null ? read(tool, machine) : null));
            }
        }

        return found;
    }
}
