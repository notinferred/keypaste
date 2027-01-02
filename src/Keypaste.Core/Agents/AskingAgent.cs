using System.Globalization;
using Keypaste.Core.Clients;
using Keypaste.Local;

namespace Keypaste.Core.Agents;

/// <summary>Who asks, as one connection says and as keypaste checked it: every request on that connection is decided by this and never by what the request says.</summary>
/// <param name="Label">The name its bridge gives, which any program can give.</param>
/// <param name="ConnectionId">The connection.</param>
public sealed record AskingAgent(string? Label, string ConnectionId)
{
    /// <summary>The agent's name, or null for one without a name of its own.</summary>
    public string? Name => AgentNames.IsNamed(Label) ? Label : null;

    /// <summary>Who made the program that asks.</summary>
    public AgentMaker Maker { get; init; } = AgentMaker.Unknown;

    /// <summary>The run of the program that asks, which no other run equals even under a reused process number, or null where the system didn't say.</summary>
    public InputPeer? Run { get; init; }

    /// <summary>Where its program is, for a person to read, or null.</summary>
    public string? Program { get; init; }

    /// <summary>The folder it says it runs in, for a person to read, or null.</summary>
    public string? Folder { get; init; }

    /// <summary>What was checked of it, as text: its maker, or that it isn't that maker's, or else its run.</summary>
    internal string Proof => Maker.Check switch
    {
        MakerCheck.Matches => $"by {Maker.Name}",
        MakerCheck.Differs => $"not by {Maker.Name}",
        _ => RunText,
    };

    /// <summary>The one bridge process the system showed at the other end of the connection, or null where it didn't say.</summary>
    internal string? Bridge { get; init; }

    /// <summary>
    /// The agent window its requests come from: the bridge process and the run at that bridge's input, as the system shows them, and never a name
    /// the program gives. Where the system shows no bridge process it is this one connection, so nothing another connection asked is joined.
    /// </summary>
    internal string Window => Bridge is { } bridge ? $"{bridge}\0{RunText}" : $"connection\0{ConnectionId}";

    private string RunText => Run is { } run ? string.Create(CultureInfo.InvariantCulture, $"run {run.Pid} {run.Started} {run.Token?.ToHex()}") : string.Empty;
}
