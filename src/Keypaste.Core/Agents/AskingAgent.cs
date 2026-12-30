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
        _ => Run is { } run ? string.Create(CultureInfo.InvariantCulture, $"run {run.Pid} {run.Started} {run.Token?.ToHex()}") : string.Empty,
    };

    /// <summary>What its requests wait and are bounded under, so a program that isn't the tool takes none of the tool's turns.</summary>
    internal string Key => Name is { } name ? $"agent\0{name}\0{Proof}" : $"connection\0{ConnectionId}";
}
