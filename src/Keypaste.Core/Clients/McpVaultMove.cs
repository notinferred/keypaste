using System.Text.Json;
using System.Text.Json.Nodes;
using Keypaste.Core.Processes;
using Keypaste.Core.Settings;

namespace Keypaste.Core.Clients;

/// <summary>What moving a vault's file did to one AI tool whose registration named the file's old place.</summary>
/// <param name="Client">The tool.</param>
/// <param name="Problem">Why its registration does not name the new place, or null once it does.</param>
public sealed record McpRepointing(McpClient Client, string? Problem)
{
    /// <summary>Whether the tool now starts the bridge with the vault's new place.</summary>
    public bool Repointed => Problem is null;

    /// <summary>Gets where the first original of the tool's file is kept, for a tool configured by file whose file has one; otherwise null.</summary>
    public string? Backup { get; init; }

    /// <summary>Gets whether keypaste's entry was taken out of the tool and not added back, so the tool starts no keypaste now.</summary>
    public bool Removed { get; init; }
}

/// <summary>Points the AI tools whose registrations name a vault's old file at where the vault is now.</summary>
/// <remarks>
/// <para>
/// A tool is rewritten only when keypaste's own entry in it names the old file with <c>--vault</c> and is exactly what setup
/// writes for the vaults it names under this home: the same bridge, label, exposure and pins, and no other member, such as
/// an <c>env</c>, a working folder, a tool filter, a timeout or Codex's <c>enabled</c>, which a rewrite would drop. Anything
/// else was not written by keypaste as it stands, so it is left alone and named instead.
/// </para>
/// <para>
/// The new registration is setup's, for the same vaults with the new file in the old one's place, and it is written by
/// setup's own plan (<see cref="McpClientSetup.TryConnect"/>, <see cref="McpClientSetup.Apply(McpSetupPlan, IProcessRunner)"/>):
/// the tool's own command where it ships one, otherwise an edit of keypaste's entry alone that keeps the first original and
/// is refused if the entry changed since it was read.
/// </para>
/// </remarks>
public static class McpVaultMove
{
    private const string _labelOption = "--client-label";
    private const string _exposeOption = "--expose";

    /// <summary>The tools on <paramref name="machine"/> whose registration names <paramref name="vault"/> with <c>--vault</c>; reads their files and starts nothing.</summary>
    /// <param name="machine">Where the tools and their files are.</param>
    /// <param name="vault">The vault's file.</param>
    /// <returns>The tools, in the catalog's order.</returns>
    public static IReadOnlyList<McpClient> Pinned(McpClientMachine machine, string vault)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentException.ThrowIfNullOrEmpty(vault);

        return [.. McpClientCatalog.For(machine.Platform).Where(client => PinnedLaunch(client, machine, vault) is not null)];
    }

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
            if (PinnedLaunch(client, machine, from) is not { } pinned)
            {
                continue;
            }

            try
            {
                repointed.Add(Rewrite(client, machine, runner, home, approverOverride, pinned, from, full));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                repointed.Add(new McpRepointing(client, $"keypaste could not read or change its configuration: {ex.Message}"));
            }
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

    // The tool's launch and the vaults it names, when it names vault with --vault; reading a file that can't be read names nothing.
    private static (McpEntryLaunch Launch, IReadOnlyList<string> Vaults)? PinnedLaunch(McpClient client, McpClientMachine machine, string vault) =>
        McpClientConfig.Read(client, machine).Launch is { } launch
        && McpVaultReach.Of(launch.Arguments, chosenVault: null) is { AllVaults: false } reach
        && reach.VaultPaths.Any(named => ChosenVault.Same(named, vault))
            ? (launch, reach.VaultPaths)
            : null;

    private static McpRepointing Rewrite(
        McpClient client,
        McpClientMachine machine,
        IProcessRunner runner,
        string? home,
        string? approverOverride,
        (McpEntryLaunch Launch, IReadOnlyList<string> Vaults) pinned,
        string from,
        string to)
    {
        var (launch, vaults) = pinned;
        var arguments = launch.Arguments;
        var server = new McpServerCommand(launch.Command, [.. arguments.TakeWhile(argument => !argument.StartsWith('-', StringComparison.Ordinal))]);
        var label = Values(arguments, _labelOption).LastOrDefault();
        var expose = Values(arguments, _exposeOption);

        if (label is null
            || !McpServerLocator.TryPin(machine, home, approverOverride, vaults, chosenVault: null, out var was)
            || !McpServerRegistration.TryCreate(server, was, label, expose, out var written, out _)
            || !written.CommandLine().SequenceEqual([launch.Command, .. arguments], StringComparer.Ordinal)
            || WholeEntry(client, machine, written) is not { } entry)
        {
            return new McpRepointing(client, "its keypaste entry holds more than keypaste setup writes, so keypaste left it alone");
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
            return new McpRepointing(client, "keypaste cannot pin the vault's new place for it");
        }

        var detection = McpClientSetup.Detect(client, machine, runner);

        if (!McpClientSetup.TryConnect(client, detection, registration, link: null, out var plan, out var refusal))
        {
            return new McpRepointing(client, refusal);
        }

        // An edit replaces only the entry read here; a tool's own command is run only while its entry is still that.
        plan = plan with { Steps = [.. plan.Steps.Select(step => step is McpConfigEdit edit ? edit with { Replaces = entry.Json } : step)] };

        if (client.Wiring == McpWiring.OwnCli && !Unchanged(WholeEntry(client, machine, written), entry))
        {
            return new McpRepointing(client, "its keypaste entry changed while keypaste read it, so keypaste left it alone");
        }

        var result = McpClientSetup.Apply(plan, runner);
        var backup = detection.ConfigPath is { } path && File.Exists(McpConfigFile.BackupPath(path)) ? McpConfigFile.BackupPath(path) : null;

        return result.Status switch
        {
            McpSetupStatus.Done => new McpRepointing(client, Problem: null) { Backup = backup },
            McpSetupStatus.NotInstalled => new McpRepointing(client, $"{client.DisplayName} could not be started") { Removed = result.Removed },
            _ => new McpRepointing(client, result.Said ?? $"{client.DisplayName} refused") { Backup = backup, Removed = result.Removed },
        };
    }

    // keypaste's whole entry when it holds nothing setup does not write for written, with its JSON for a file tool's edit to check against; otherwise null.
    private static (JsonObject? Json, bool Toml)? WholeEntry(McpClient client, McpClientMachine machine, McpServerRegistration written)
    {
        if (client.Configuration is not { } location || location.MovedOn(machine) is not null || location.PathOn(machine) is not { } path
            || McpConfigFile.ReadWhole(path) is not { } text)
        {
            return null;
        }

        try
        {
            if (location.Format == McpConfigFormat.Toml)
            {
                return CodexConfigScan.Scan(CodexToolTables.Without(text), location.ServersKey, out _, out var launch, out var holdsMore) == McpEntryPresence.Present
                    && !holdsMore
                    && launch is not null
                    && launch.Equals(new McpEntryLaunch(written.Server.Path, [.. written.CommandLine().Skip(1)]))
                        ? (null, true)
                        : null;
            }

            if (McpConfigFile.EntryIn(text, location.ServersKey) is not { } entry)
            {
                return null;
            }

            var expected = written.FileEntry(client.Wiring == McpWiring.ConfigFile ? client.TypedEntry : entry.ContainsKey("type"));

            // A tool's own add may also write that the entry is stdio and that it sets no variables, which say nothing more.
            var compared = (JsonObject)entry.DeepClone();

            if (client.Wiring == McpWiring.OwnCli && compared["env"] is JsonObject { Count: 0 })
            {
                compared.Remove("env");
            }

            return JsonNode.DeepEquals(compared, expected) ? (entry, false) : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(text);
        }
    }

    private static bool Unchanged((JsonObject? Json, bool Toml)? now, (JsonObject? Json, bool Toml) then) =>
        now is { } read && read.Toml == then.Toml && JsonNode.DeepEquals(read.Json, then.Json);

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
