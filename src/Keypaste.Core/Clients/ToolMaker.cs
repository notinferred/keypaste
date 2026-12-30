namespace Keypaste.Core.Clients;

/// <summary>Who makes an AI tool, as its code signatures name them.</summary>
/// <param name="Token">What the agent rules name it by, which never changes once a release wrote it.</param>
/// <param name="Name">What a person reads.</param>
/// <param name="MacTeam">Their Apple team ID, or null when the tool was not tried on macOS, where its maker is then unknown.</param>
/// <param name="WindowsOrganization">The organization on their Windows certificate, whole.</param>
public sealed record ToolMaker(string Token, string Name, string? MacTeam, string WindowsOrganization)
{
    private const string _organization = "2.5.4.10";

    internal static ToolMaker Anthropic { get; } = new("anthropic", "Anthropic", "Q6L2SF6YDW", "Anthropic, PBC");

    internal static ToolMaker OpenAI { get; } = new("openai", "OpenAI", "2DC432GLL2", "OpenAI OpCo, LLC");

    internal static ToolMaker Anysphere { get; } = new("anysphere", "Anysphere", null, "Anysphere, Inc.");

    /// <summary>Node.js, which runs some tools and any script alike, so its signature says nothing of who made what it runs.</summary>
    internal static ToolMaker Node { get; } = new("node", "Node.js", "HX7739G8FX", "OpenJS Foundation");

    private static readonly ToolMaker[] _all = [Anthropic, OpenAI, Anysphere, Node];

    /// <summary>The maker of the tool an agent is named after, where this system can check that it signed the program; null for any other name, and where it can't.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>The maker, or null.</returns>
    public static ToolMaker? CheckedHere(string agent) =>
        McpClientCatalog.Find(agent)?.Maker is { } maker && (OperatingSystem.IsWindows() || (OperatingSystem.IsMacOS() && maker.MacTeam is not null)) ? maker : null;

    /// <summary>Whether the settings of the tool an agent is named after can be for any program that uses its name: none of its runs, or not all of them, can be checked here.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>Whether they can.</returns>
    internal static bool CanBeAnyProgram(string agent) => CheckedHere(agent) is null || McpClientCatalog.Find(agent) is { AlsoRunsOnNode: true };

    /// <summary>The maker of a token, or null for one this keypaste doesn't know.</summary>
    internal static ToolMaker? OfToken(string? token) => Array.Find(_all, maker => string.Equals(maker.Token, token, StringComparison.Ordinal));

    /// <summary>The maker a check found, or null where it found none.</summary>
    internal static ToolMaker? Proven(AgentMaker found) => found.Check == MakerCheck.Matches ? Array.Find(_all, maker => string.Equals(maker.Name, found.Name, StringComparison.Ordinal)) : null;

    /// <summary>Whether a valid signature's signer, a Windows certificate's subject or a macOS team ID, is this maker.</summary>
    /// <param name="signer">The signer.</param>
    /// <returns>Whether it is, matched whole.</returns>
    internal bool Signed(string signer) => (MacTeam is not null && string.Equals(signer, MacTeam, StringComparison.Ordinal)) || string.Equals(OrganizationOf(signer), WindowsOrganization, StringComparison.Ordinal);

    // Read as a certificate's name rather than searched, so no other part of the subject can pass for the organization.
    private static string? OrganizationOf(string subject)
    {
        try
        {
            return new System.Security.Cryptography.X509Certificates.X500DistinguishedName(subject).EnumerateRelativeDistinguishedNames()
                .Where(part => !part.HasMultipleElements && part.GetSingleElementType().Value == _organization)
                .Select(part => part.GetSingleElementValue())
                .ToList() is [var only] ? only : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
