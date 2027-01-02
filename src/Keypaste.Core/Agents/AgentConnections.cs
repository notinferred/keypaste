using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Keypaste.Core.Home;

namespace Keypaste.Core.Agents;

/// <summary>
/// The random ID each agent has on this computer since the person last connected or disconnected it. A vault keeps the same ID in its sealed
/// rules, and takes the agent as connected only while the two are the same, so disconnecting it here ends what it had in every vault, a
/// locked one's at its next unlock.
/// </summary>
/// <remarks>
/// <para>
/// Any program the person runs can write the file. While it can't be read, or no longer says anything of an agent, that agent counts as not
/// connected, and what a vault holds for it stays there unfollowed (<see cref="UntoldAgents"/>): only an ID the person's disconnecting put in
/// place of the agent's ends it for good.
/// </para>
/// <para>An earlier copy put back brings back what a vault that wasn't unlocked in between still holds for the agent.</para>
/// </remarks>
public sealed class AgentConnections
{
    /// <summary>The file's name in keypaste's home.</summary>
    internal const string FileName = "agent-connections.json";

    private const int _maximumBytes = 1024 * 1024;

    private static readonly bool[] _either = [true, false];

    private enum State
    {
        Connected,
        Disconnected,
        Untold,
    }

    private readonly string _path;

    private AgentConnections(string path) => _path = path;

    // Stands for each agent once a file that couldn't be read was replaced, since that one may have said it was disconnected.
    private const string _any = AgentNames.Any;

    /// <summary>A home's file.</summary>
    /// <param name="home"><c>KEYPASTE_HOME</c>, or null for the default home.</param>
    /// <returns>The IDs in it.</returns>
    public static AgentConnections In(string? home) => Beside(KeypasteHome.HomeIdPath(home));

    /// <summary>The file beside a home's identity.</summary>
    /// <param name="homeIdPath">Where the identity is.</param>
    internal static AgentConnections Beside(string homeIdPath) => new(Path.Combine(Path.GetDirectoryName(homeIdPath)!, FileName));

    /// <summary>
    /// These rules without the agents that were disconnected since the vault last had them, and what those could do. Those nobody can say that
    /// of are left out too, and are kept as <see cref="AgentRules.Untold"/>.
    /// </summary>
    /// <param name="rules">The vault's rules.</param>
    /// <returns>The rules, the same where none was.</returns>
    internal AgentRules Without(AgentRules rules)
    {
        if (rules.Agents.Count == 0)
        {
            return rules;
        }

        var read = Read();
        var states = rules.Agents.ToLookup(agent => StateOf(read, agent), agent => agent.Name);
        var held = states[State.Disconnected].Aggregate(rules, (left, agent) => left.Disconnecting(agent));
        return !states.Contains(State.Untold) ? held
            : states[State.Untold].Aggregate(held, (left, agent) => left.Disconnecting(agent, isUntold: true)) is var left ? left with { Untold = UntoldAgents.Of(held, left) } : held;
    }

    /// <summary>Whether the file can be read and says of each agent of these rules whether it is connected.</summary>
    /// <param name="rules">The vault's rules, or null for none.</param>
    internal bool Tells(AgentRules? rules) => Read() is { } read && rules?.Agents.Any(agent => StateOf(read, agent) == State.Untold) != true;

    /// <summary>These rules with the ID of each agent connected in this change, and with what is kept of those nobody can say are connected.</summary>
    /// <param name="rules">The rules to be written.</param>
    /// <param name="before">The rules the change was made to, or null where they start over.</param>
    /// <param name="marked">The rules with each agent's ID.</param>
    /// <param name="problem">Why there is none, otherwise empty.</param>
    /// <returns>Whether every agent has one.</returns>
    internal bool TryMark(AgentRules rules, AgentRules? before, out AgentRules marked, out string problem)
    {
        (marked, problem) = (rules, string.Empty);

        if (rules.Untold is { } untold && !untold.TryAddTo(rules, before, out marked, out problem))
        {
            return false;
        }

        List<string> unmarked = [.. rules.Agents.Where(agent => agent.Connection is null).Select(agent => agent.Name)];

        if (unmarked.Count == 0)
        {
            return true;
        }

        if (!TryChange(held => unmarked.ForEach(name => held.TryAdd(name, new AgentConnection(NewId(), WasDisconnected: false))), overUnopened: false, out var now, out problem))
        {
            return false;
        }

        marked = marked with { Agents = [.. marked.Agents.Select(agent => unmarked.Contains(agent.Name) ? agent with { Connection = now[agent.Name].Id } : agent)] };
        return true;
    }

    /// <summary>What a vault keeps of the agents connected in it: a fingerprint of each one's ID and of whether it sees less than a newly connected one, and of whether all agents do, none of which can be read from it.</summary>
    /// <param name="rules">The vault's rules.</param>
    /// <param name="key">The vault's agent-rules key.</param>
    /// <param name="home">This home's identity, so another computer finds none of its agents by it.</param>
    internal static string Recorded(AgentRules rules, byte[] key, string home) =>
        string.Join(' ', rules.Agents.Where(agent => agent.Connection is not null).Select(agent => Fingerprint(agent.Name, agent.Connection!, SeenChoice.IsLessThanNew(rules.Sentences, Who.Agent(agent.Name)), key, home))
            .Concat(SeenChoice.IsLessThanNew(rules.Sentences, Who.AllAgents) ? [AllSeeLess(key, home)] : []));

    /// <summary>Whether a vault's record says that all agents saw less than a newly connected one.</summary>
    /// <param name="recorded">What <see cref="Recorded"/> gave, or null.</param>
    /// <param name="key">The vault's agent-rules key.</param>
    /// <param name="home">This home's identity.</param>
    internal static bool AllSawLess(string? recorded, byte[] key, string home) =>
        (recorded ?? string.Empty).Split(' ').Contains(AllSeeLess(key, home), StringComparer.Ordinal);

    /// <summary>The agents a vault's record says were connected in it and that are still connected on this computer. It says nothing of what they may do.</summary>
    /// <param name="recorded">What <see cref="Recorded"/> gave, or null.</param>
    /// <param name="key">The vault's agent-rules key.</param>
    /// <param name="home">This home's identity.</param>
    internal IReadOnlyList<KnownAgent> Known(string? recorded, byte[] key, string home)
    {
        var fingerprints = (recorded ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

        return fingerprints.Count == 0 || Read() is not { } held ? [] :
        [
            .. from each in held
               where each.Key != _any
               from sawLess in _either
               where fingerprints.Contains(Fingerprint(each.Key, each.Value.Id, sawLess, key, home))
               select new KnownAgent(each.Key) { Connection = each.Value.Id, SawLess = sawLess },
        ];
    }

    /// <summary>Whether an agent has an ID on this computer.</summary>
    /// <param name="agent">Its name.</param>
    /// <returns>False too when the file can't be read.</returns>
    public bool Knows(string agent) => Read()?.ContainsKey(agent) == true;

    /// <summary>Gives an agent another ID, which no vault holds until the person connects it there again.</summary>
    /// <param name="agent">Its name.</param>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>Whether it is disconnected.</returns>
    public bool TryDisconnect(string agent, out string problem) =>
        TryChange(held => held[agent] = new AgentConnection(NewId(), WasDisconnected: true), overUnopened: true, out _, out problem);

    // An agent from a keypaste that kept no IDs is connected until it is disconnected once, or may have been.
    private static State StateOf(Dictionary<string, AgentConnection>? held, KnownAgent agent) => held?.GetValueOrDefault(agent.Name) switch
    {
        { } known when known.Id == agent.Connection => State.Connected,
        { WasDisconnected: true } => State.Disconnected,
        _ => agent.Connection is null && held?.ContainsKey(_any) == false ? State.Connected : State.Untold,
    };

    private static string Fingerprint(string name, string id, bool seesLess, byte[] key, string home) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"keypaste agent connection 1\n{home}\n{name}\n{id}\n{(seesLess ? "less" : "as new")}")));

    private static string AllSeeLess(byte[] key, string home) => Fingerprint(_any, string.Empty, seesLess: true, key, home);

    private static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    // None where there is no file, null where it can't be read.
    private Dictionary<string, AgentConnection>? Read() => Read(out _);

    private Dictionary<string, AgentConnection>? Read(out bool isUnopened)
    {
        isUnopened = false;

        try
        {
            var file = new FileInfo(_path);

            return !file.Exists ? []
                : file.Length <= _maximumBytes && JsonSerializer.Deserialize(File.ReadAllBytes(_path), AgentConnectionsJson.Default.DictionaryStringAgentConnection) is { } read && read.Values.All(each => each is { Id: not null }) ? read
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // A text that is none, such as half a character, is the InvalidOperationException.
            isUnopened = ex is IOException or UnauthorizedAccessException;
            return null;
        }
    }

    private bool TryChange(Action<Dictionary<string, AgentConnection>> change, bool overUnopened, [NotNullWhen(true)] out Dictionary<string, AgentConnection>? now, out string problem)
    {
        now = null;
        using var held = AgentRulesFile.Hold(_path, out problem);

        if (held is null)
        {
            return false;
        }

        var read = Read(out var isUnopened);

        // It may open again with what it says of the others, which only a disconnection doesn't wait for.
        if (isUnopened && !overUnopened)
        {
            problem = $"{_path} can't be opened now";
            return false;
        }

        read ??= new(StringComparer.Ordinal) { [_any] = new AgentConnection(NewId(), WasDisconnected: true) };
        change(read);

        if (Written(read) is not { } written)
        {
            problem = $"{_path} would be too large to be read again";
            return false;
        }

        try
        {
            HomeFiles.Replace(_path, written);
            now = read;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{_path} could not be written: {ex.Message}";
            return false;
        }
    }

    // A text that is none, such as half a character, is read and can't be written.
    private static bool CanBeWritten(JsonElement part)
    {
        try
        {
            _ = JsonSerializer.SerializeToUtf8Bytes(part, AgentConnectionsJson.Default.JsonElement);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return false;
        }
    }

    // What is read again, without a part that can't be written: past the most a file is read at, the largest of what a later keypaste added goes, so a disconnection never waits on it.
    private static byte[]? Written(Dictionary<string, AgentConnection> held)
    {
        foreach (var each in held.Values)
        {
            (each.Later ?? []).Where(part => !CanBeWritten(part.Value)).Select(part => part.Key).ToList().ForEach(part => each.Later!.Remove(part));
        }

        while (true)
        {
            var written = JsonSerializer.SerializeToUtf8Bytes(held, AgentConnectionsJson.Default.DictionaryStringAgentConnection);
            var over = written.Length - _maximumBytes;

            if (over <= 0)
            {
                return written;
            }

            var added = held.Values.SelectMany(each => (each.Later ?? []).Select(part => (Connection: each, part.Key, Size: part.Value.GetRawText().Length))).OrderByDescending(part => part.Size).ToList();

            if (added.Count == 0)
            {
                return null;
            }

            foreach (var (connection, key, size) in added)
            {
                connection.Later!.Remove(key);
                over -= size;

                if (over <= 0)
                {
                    break;
                }
            }
        }
    }
}

/// <summary>One agent's connection on this computer.</summary>
/// <param name="Id">The ID.</param>
/// <param name="WasDisconnected">Whether the person disconnected it once, so a vault that never held an ID for it doesn't count it as connected.</param>
internal sealed record AgentConnection(string Id, bool WasDisconnected)
{
    /// <summary>What a later keypaste added to it, never read here and written back. A new ID starts without it, as another connection.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Later { get; set; }
}

[JsonSerializable(typeof(Dictionary<string, AgentConnection>))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class AgentConnectionsJson : JsonSerializerContext;
