using Keypaste.Core.Audit;

namespace Keypaste.Core.Clients;

/// <summary>What keypaste knows of who made the program that asks.</summary>
public enum MakerCheck
{
    /// <summary>Nothing: it has no signature keypaste can use, or it could not be read.</summary>
    Unknown = 0,

    /// <summary>A maker keypaste knows signed it.</summary>
    Matches = 1,

    /// <summary>It uses the name of a maker's tool, and that maker did not sign it.</summary>
    Differs = 2,
}

/// <summary>Who made the AI tool that asks, as the card, Agents and Activity all say it. What a tool may do without asking goes only to its maker's program where one can be checked (THREATS.md T-3).</summary>
/// <param name="Check">What was found.</param>
/// <param name="Name">The maker that signed it, or that should have; empty when unknown.</param>
public sealed record AgentMaker(MakerCheck Check, string Name)
{
    /// <summary>Nobody can say who made it.</summary>
    public static AgentMaker Unknown { get; } = new(MakerCheck.Unknown, string.Empty);

    /// <summary>What is said of it.</summary>
    public string Words => Check switch
    {
        MakerCheck.Matches => $"Signed by {Name}",
        MakerCheck.Differs => $"Not signed by {Name}. It may be something else.",
        _ => "Any program can use this name.",
    };

    /// <summary>What was found of the program that asks under a name.</summary>
    /// <param name="name">The name its settings are kept under, or null.</param>
    /// <param name="signature">What its signature checked out as, or null when it was not read or the system has none.</param>
    /// <param name="signer">Its signer, or null.</param>
    /// <returns>The maker.</returns>
    public static AgentMaker Of(string? name, CallerSignature? signature, string? signer)
    {
        var tool = name is null ? null : McpClientCatalog.Find(name);
        var expected = tool?.Maker;

        if (signature == CallerSignature.Valid && signer is not null
            && McpClientCatalog.All.Select(tool => tool.Maker).OfType<ToolMaker>().FirstOrDefault(maker => maker.Signed(signer)) is { } maker
            && (expected is null || maker == expected))
        {
            return new AgentMaker(MakerCheck.Matches, maker.Name);
        }

        // A program updated in place while it runs no longer matches its file, so a failed check says nothing either way.
        var cannotTell = expected is null
            || signature is null or CallerSignature.Unknown or CallerSignature.Invalid
            || (expected.MacTeam is null && OperatingSystem.IsMacOS())
            || (tool!.AlsoRunsOnNode && signature == CallerSignature.Valid && signer is not null && ToolMaker.Node.Signed(signer));

        return cannotTell ? Unknown : new AgentMaker(MakerCheck.Differs, expected!.Name);
    }

    /// <summary>What was found of the program that asks through the bridge on this connection.</summary>
    internal static AgentMaker Of(string? name, AuditCaller? asker) => Of(name, asker?.Signature, asker?.Signer);
}
