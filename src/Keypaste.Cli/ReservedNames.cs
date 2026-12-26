namespace Keypaste.Cli;

/// <summary>
/// The CLI's removed spellings, apart from its command tree so <see cref="Program.StartsBridge"/> can refuse one
/// without building every command.
/// </summary>
internal static class ReservedNames
{
    /// <summary>Where a job that used a scoped token or a bundle learns what to do instead, which changes when machine identities replace them.</summary>
    private const string _ciInstead = "to run in CI, see Run in CI in keypaste's docs";

    /// <summary>Where agents' requests are answered since <c>keypaste approve</c> left: only the app, which a terminal cannot stand in for.</summary>
    private const string _appAnswers = "the keypaste app answers agents; open it";

    /// <summary>Where a person says what agents get, which only the app changes.</summary>
    private const string _appSets = "set what agents get in the keypaste app's Agents";

    /// <summary>
    /// Every removed spelling, refused with the one that replaced it and running nothing. A command's name is a permanent ID:
    /// a removed one redirects here for good and is never given to another command. <c>run</c>, <c>hook</c>, <c>stage</c> and
    /// <c>project use</c>, removed in 1.1.0, are the exception: they redirect nowhere and stay unknown.
    /// </summary>
    /// <remarks>A subcommand comes before its bare noun, so the noun's line catches only what none of them names.</remarks>
    internal static ReservedName[] All { get; } =
    [
        ReservedName.Removed("keypaste approve", _appAnswers),
        ReservedName.Removed("keypaste agent", _appAnswers),
        ReservedName.Removed("keypaste mcp serve", _appAnswers),
        ReservedName.Renamed("keypaste mcp setup", "keypaste setup"),
        ReservedName.Removed("keypaste mcp policy", _appSets),
        ReservedName.Renamed("keypaste clients", "keypaste agents"),
        ReservedName.Removed("keypaste agents ls", _appSets),
        ReservedName.Removed("keypaste agents set", _appSets),
        ReservedName.Removed("keypaste agents forget", _appSets),
        new(["setup"], "keypaste setup: --label was removed in 1.0.1; setup names each agent after its AI tool") { Flag = "--label" },
        new(["setup"], $"keypaste setup: --expose was removed in 1.0.1; {_appSets} instead") { Flag = "--expose" },
        new(["get"], "keypaste get: --show is now --reveal") { Flag = "--show" },
        ReservedName.Renamed("keypaste add", "keypaste set"),
        ReservedName.Renamed("keypaste search", "keypaste ls <text>"),
        ReservedName.Renamed("keypaste rotate", "keypaste set --generate, which changes the vault, not the site"),
        ReservedName.Renamed("keypaste field ls", "keypaste show"),
        ReservedName.Removed("keypaste field mv", "rename the field in the keypaste app"),
        ReservedName.Renamed("keypaste field rm", "keypaste rm <item> --field <name>"),
        new(["field"], "keypaste: keypaste field is now keypaste show and rm --field; rename a field in the keypaste app"),
        ReservedName.Renamed("keypaste attachment ls", "keypaste show"),
        ReservedName.Renamed("keypaste attachment add", "keypaste set <item> --attach <file>"),
        ReservedName.Renamed("keypaste attachment replace", "keypaste set <item> --attach <file>"),
        ReservedName.Renamed("keypaste attachment rm", "keypaste rm <item> --attachment <name>"),
        ReservedName.Renamed("keypaste attachment save", "keypaste get <item> --attachment <name> -o <file>"),
        ReservedName.Renamed("keypaste attachment", "keypaste show, set --attach, rm --attachment and get --attachment -o"),
        ReservedName.Renamed("keypaste env pull", "keypaste project import"),
        ReservedName.Renamed("keypaste env ls", "keypaste project ls, or project show <project>"),
        ReservedName.Renamed("keypaste env set", "keypaste project set"),
        ReservedName.Renamed("keypaste env rm", "keypaste project rm"),
        ReservedName.Renamed("keypaste env export", "keypaste project export"),
        ReservedName.Renamed("keypaste env diff", "keypaste project diff"),
        ReservedName.Renamed("keypaste env tag", "keypaste project tag"),
        ReservedName.Renamed("keypaste env untag", "keypaste project untag"),
        ReservedName.Renamed("keypaste env", "keypaste project"),
        new(["token"], $"keypaste token: removed in 1.0.1; {_ciInstead}"),
        ReservedName.Removed("keypaste account delete", "to delete your account, email contact@keypaste.com from its address"),

        // Held rather than removed: no release had it, and moving items may take it later.
        new(["mv"], "keypaste: keypaste mv is not a command; rename an item or a field in the keypaste app"),
    ];

    /// <summary>The removed spelling a command line starts with, which runs nothing, or null.</summary>
    internal static ReservedName? Of(string[] args) => All.FirstOrDefault(name => name.Matches(args));
}

/// <summary>A removed spelling: the words a command line starts with, and a flag it no longer takes when one is named.</summary>
/// <param name="Words">The words after <c>keypaste</c> that the removed spelling starts with.</param>
/// <param name="Said">The one line printed instead of running it.</param>
internal sealed record ReservedName(string[] Words, string Said)
{
    /// <summary>
    /// A flag the verb no longer takes, alone or as <c>flag=value</c>, anywhere before the line's first <c>--</c>, or null when the words
    /// alone are removed.
    /// </summary>
    internal string? Flag { get; init; }

    /// <summary>A removed command, naming the one that replaced it.</summary>
    /// <param name="removed">The removed command as a person types it, <c>keypaste</c> first.</param>
    /// <param name="replacement">What to type instead.</param>
    internal static ReservedName Renamed(string removed, string replacement) =>
        new(removed.Split(' ')[1..], $"keypaste: {removed} is now {replacement}");

    /// <summary>A removed command with no replacement here, saying where its job is done instead.</summary>
    /// <param name="removed">The removed command as a person types it, <c>keypaste</c> first.</param>
    /// <param name="instead">Where to do it now.</param>
    internal static ReservedName Removed(string removed, string instead) =>
        new(removed.Split(' ')[1..], $"keypaste: {removed} was removed; {instead}");

    /// <summary>Whether a command line starts with this spelling.</summary>
    internal bool Matches(string[] args) =>
        args.Length >= Words.Length
        && Words.SequenceEqual(args.Take(Words.Length), StringComparer.Ordinal)
        && (Flag is null || args.TakeWhile(arg => arg != "--").Any(arg => arg == Flag || arg.StartsWith(Flag + "=", StringComparison.Ordinal)));
}
