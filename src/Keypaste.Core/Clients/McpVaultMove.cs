using Keypaste.Core.Processes;
using Keypaste.Core.Settings;

namespace Keypaste.Core.Clients;

/// <summary>What moving a vault's file did to one AI tool whose registration named the file's old place.</summary>
/// <param name="Client">The tool.</param>
/// <param name="Problem">Why its registration still names the old place, or null once it names the new one.</param>
public sealed record McpRepointing(McpClient Client, string? Problem)
{
    /// <summary>Whether the tool now starts the bridge with the vault's new place.</summary>
    public bool Repointed => Problem is null;
}

/// <summary>Points the AI tools whose registrations name a vault's old file at where the vault is now.</summary>
/// <remarks>
/// <para>
/// A tool is rewritten only when keypaste's own entry in it names the old file with <c>--vault</c>, and only when that
/// entry is exactly what setup would write for the vaults it names under this home: the same bridge, label, exposure and
/// pins. Anything else in it was not written by keypaste as it stands, so it is left alone and named instead.
/// </para>
/// <para>
/// The new registration is setup's, for the same vaults with the new file in the old one's place, and it is written by
/// setup's own plan (<see cref="McpClientSetup.TryConnect"/>, <see cref="McpClientSetup.Apply(McpSetupPlan, IProcessRunner)"/>):
/// the tool's own command where it ships one, otherwise an edit of keypaste's entry alone that keeps the first original.
/// </para>
/// </remarks>
public static class McpVaultMove
{
    private const string _labelOption = "--client-label";
    private const string _exposeOption = "--expose";

    /// <summary>Points every tool on <paramref name="machine"/> whose registration names <paramref name="from"/> at <paramref name="to"/>.</summary>
    /// <param name="machine">Where the tools and their files are.</param>
    /// <param name="runner">Runs each tool's own command.</param>
    /// <param name="home"><c>KEYPASTE_HOME</c>, or the app's home; null or empty when unset.</param>
    /// <param name="approverOverride"><c>KEYPASTE_APPROVER</c>; null or empty when unset.</param>
    /// <param name="from">The vault's old file.</param>
    /// <param name="to">Where the vault is now.</param>
    /// <returns>One line per tool whose registration named the old file, in the catalog's order; none for the others.</returns>
    public static IReadOnlyList<McpRepointing> Repoint(
        McpClientMachine machine,
        IProcessRunner runner,
        string? home,
        string? approverOverride,
        string from,
        string to)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentException.ThrowIfNullOrEmpty(from);
        ArgumentException.ThrowIfNullOrEmpty(to);

        var full = Path.GetFullPath(to);
        List<McpRepointing> repointed = [];

        foreach (var client in McpClientCatalog.For(machine.Platform))
        {
            if (McpClientConfig.Read(client, machine).Launch is not { } launch
                || McpVaultReach.Of(launch.Arguments, chosenVault: null) is not { AllVaults: false } reach
                || !reach.VaultPaths.Any(vault => ChosenVault.Same(vault, from)))
            {
                continue;
            }

            repointed.Add(new McpRepointing(client, Rewrite(client, machine, runner, home, approverOverride, launch, reach.VaultPaths, from, full)));
        }

        return repointed;
    }

    /// <summary>What a person runs to point <paramref name="client"/> at <paramref name="vault"/> themselves.</summary>
    public static string SetupCommand(McpClient client, string vault)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrEmpty(vault);

        return $"keypaste setup --tool {client.Id} --vault \"{vault}\"";
    }

    // Why the tool still names the old file, or null once setup's plan has written the new one.
    private static string? Rewrite(
        McpClient client,
        McpClientMachine machine,
        IProcessRunner runner,
        string? home,
        string? approverOverride,
        McpEntryLaunch launch,
        IReadOnlyList<string> vaults,
        string from,
        string to)
    {
        var arguments = launch.Arguments;
        var server = new McpServerCommand(launch.Command, [.. arguments.TakeWhile(argument => !argument.StartsWith('-'))]);
        var label = Values(arguments, _labelOption).LastOrDefault();
        var expose = Values(arguments, _exposeOption);

        if (label is null
            || !McpServerLocator.TryPin(machine, home, approverOverride, vaults, chosenVault: null, out var was)
            || !McpServerRegistration.TryCreate(server, was, label, expose, out var written, out _)
            || !written.CommandLine().SequenceEqual([launch.Command, .. arguments], StringComparer.Ordinal))
        {
            return "its entry is not what keypaste setup writes, so keypaste left it alone";
        }

        List<string> moved = [];

        foreach (var vault in vaults.Select(vault => ChosenVault.Same(vault, from) ? to : vault))
        {
            if (!moved.Any(kept => ChosenVault.Same(kept, vault)))
            {
                moved.Add(vault);
            }
        }

        if (!McpServerLocator.TryPin(machine, home, approverOverride, moved, chosenVault: null, out var pins)
            || !McpServerRegistration.TryCreate(server, pins, label, expose, out var registration, out _))
        {
            return "keypaste cannot pin the vault's new place for it";
        }

        var detection = McpClientSetup.Detect(client, machine, runner);

        if (!McpClientSetup.TryConnect(client, detection, registration, link: null, out var plan, out var refusal))
        {
            return refusal;
        }

        var result = McpClientSetup.Apply(plan, runner);

        return result.Status switch
        {
            McpSetupStatus.Done => null,
            McpSetupStatus.NotInstalled => $"{client.DisplayName} could not be started",
            _ => result.Said ?? $"{client.DisplayName} refused",
        };
    }

    private static List<string> Values(IReadOnlyList<string> arguments, string option)
    {
        List<string> values = [];

        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i].StartsWith(option + "=", StringComparison.Ordinal))
            {
                values.Add(arguments[i][(option.Length + 1)..]);
            }
            else if (string.Equals(arguments[i], option, StringComparison.Ordinal) && i + 1 < arguments.Count)
            {
                values.Add(arguments[++i]);
            }
        }

        return values;
    }
}
