using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Keypaste.Core.Home;
using Keypaste.Core.Internal;
using Keypaste.Core.Upgrades;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Agents;

/// <summary>Where a vault's owner reads the rules every agent's request is decided by.</summary>
public interface IAgentRules
{
    /// <summary>Rules that are always <see cref="AgentRules.Defaults"/>, kept nowhere.</summary>
    static IAgentRules Defaults { get; } = new Fixed(AgentRules.Defaults);

    /// <summary>The rules now.</summary>
    /// <param name="rules">The rules, when they could be read.</param>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>False when the file holds what keypaste cannot read, which refuses every agent request.</returns>
    bool TryRead([NotNullWhen(true)] out AgentRules? rules, out string problem);

    /// <summary>Rules that never change, for a test or a process that keeps none.</summary>
    /// <param name="rules">The rules.</param>
    /// <returns>A source answering them.</returns>
    static IAgentRules Of(AgentRules rules) => new Fixed(rules ?? throw new ArgumentNullException(nameof(rules)));

    /// <summary>Why the rules on file are ignored and the defaults hold, or null when nothing is ignored.</summary>
    string? Ignored => null;

    /// <summary>Where the vault was when the rules it had there are ignored since it may be a copy, as <see cref="Home.VaultIdentity.Key"/> names that path, or null.</summary>
    string? MovedFrom => null;

    /// <summary>Changes the rules as the vault's owner does, sealing what it writes.</summary>
    /// <param name="change">The new rules from those that hold now.</param>
    /// <param name="problem">Why nothing changed, otherwise empty.</param>
    /// <returns>Whether the rules now hold the change.</returns>
    bool TryChange(Func<AgentRules, AgentRules> change, out string problem)
    {
        problem = "this keypaste process keeps no agent rules";
        return false;
    }

    /// <summary>Starts the rules over while the file's are ignored or can't be read, keeping that file aside, once the person said so.</summary>
    /// <param name="said">Why the rules were ignored when the person was asked, or null when they couldn't be read; nothing changes when that is no longer so.</param>
    /// <param name="problem">Why nothing changed, otherwise empty.</param>
    /// <returns>Whether the rules started over.</returns>
    bool TryStartOver(string? said, out string problem)
    {
        problem = "this keypaste process keeps no agent rules";
        return false;
    }

    /// <summary>Takes along all the rules the vault had at another path, once the person said it moved from there and isn't a copy.</summary>
    /// <param name="problem">Why nothing changed, otherwise empty.</param>
    /// <returns>Whether they hold here now.</returns>
    bool TryMove(out string problem)
    {
        problem = "this keypaste process keeps no agent rules";
        return false;
    }

    /// <summary>
    /// Writes again, sealed and in this keypaste's form, a file whose seal holds and that an earlier keypaste wrote in its own: one still
    /// naming the sites a browser filled a login on, or keeping a run switch for each agent where Every agent now holds the one most follow.
    /// The agents that used the vault then are listed as connected in it, seeing no more than they were set up to.
    /// </summary>
    /// <param name="mayWrite">Asked only once there is something to write, and nothing is written unless it says yes.</param>
    /// <param name="agents">Finds those agents; asked only where the vault has no file in this keypaste's form.</param>
    /// <param name="problem">Why it was not written when it needed to be, otherwise empty.</param>
    /// <returns>Whether it was written.</returns>
    bool TryRewriteEarlierForm(Func<bool> mayWrite, Func<IReadOnlyList<EarlierAgent>> agents, out string problem)
    {
        problem = string.Empty;
        return false;
    }

    private sealed class Fixed(AgentRules rules) : IAgentRules
    {
        public bool TryRead([NotNullWhen(true)] out AgentRules? read, out string problem)
        {
            read = rules;
            problem = string.Empty;
            return true;
        }
    }
}

/// <summary>What <c>agents.toml</c> says, before its seal is checked.</summary>
/// <param name="Rules">The rules the file says, <see cref="AgentRules.Defaults"/> when there is no file.</param>
/// <param name="Seal">The seal the file carries, or null.</param>
/// <param name="Present">Whether there is a file at all.</param>
public sealed record RulesFileRead(AgentRules Rules, string? Seal, bool Present)
{
    /// <summary>The text the seal covers, as the keypaste that wrote the file rendered it: the rules' sections, then any <c>[[fill]]</c> sections an earlier keypaste wrote.</summary>
    public string Covered { get; init; } = AgentRulesFile.Canonical(Rules);

    /// <summary>
    /// Whether an earlier keypaste wrote the file in a form this one writes differently: without its format version, with <c>[[fill]]</c>
    /// sections, which nothing reads, or with each agent's run as a number, which this keypaste reads as the same rules.
    /// </summary>
    public bool HoldsEarlierForm => !string.Equals(Covered, AgentRulesFile.Canonical(Rules), StringComparison.Ordinal);

    /// <summary>
    /// How many of the file's rules the upgrade to rules by type left out, for a file without the current format version: the usernames
    /// switch, each rule by category and each remembered answer but an Always block (<see cref="AgentRulesUpgrade"/>).
    /// </summary>
    public int Reset { get; init; }

    /// <summary>What a file without a format version says in full, which <see cref="Rules"/> leaves out; null for any other.</summary>
    internal EarlierRules? Earlier { get; init; }
}

/// <summary>
/// One vault's agent rules under the keypaste home, <c>agents/&lt;vault&gt;.toml</c>: Every agent's switches in <c>[[rules]]</c>, each
/// rule by type in a <c>[[rule]]</c>, what agents may do as sentences in the sections <see cref="AccessSentenceSections"/> lists, each known agent's run in its <c>[[agent]]</c>, each field type this computer's app confirmed in a
/// <c>[[confirmed]]</c>, and the seal its owner wrote, which <see cref="SealedAgentRules"/> checks; and
/// <c>agents.id</c>, this home's random identity, which the seal covers so a file copied from another home is not valid here.
/// </summary>
/// <remarks>
/// <para>
/// A file that cannot be read or parsed refuses every agent request and is never rewritten, so a rule a person wrote is
/// not silently lost or lifted.
/// </para>
/// <para>
/// The file carries its own format version, <c>format</c> in <c>[[rules]]</c>. A file without it, which an earlier build wrote with rules by
/// category, is read with those rules and every remembered answer but an Always block left out (<see cref="AgentRulesUpgrade"/>), so every
/// type starts at its default, and its seal is checked over the text as that build wrote it; the owner writes it again in this form once.
/// A file with any other version than this build's is not read, which refuses every agent request: a newer keypaste's, or one of a build that was never released.
/// </para>
/// <para>
/// keypaste 1.0.0 kept no run for every agent and wrote each agent's run as the number 0 or 1. Such a file is read as the same rules:
/// 1 as that agent's own On, 0 as following Every agent, whose run such a file leaves off, so no agent may run more than it could. Its
/// seal is checked over the text as 1.0.0 rendered it, and the owner writes it again in this form once (<see cref="IAgentRules.TryRewriteEarlierForm"/>).
/// </para>
/// </remarks>
/// <param name="path">The rules, from <see cref="KeypasteHome.AgentsPath"/>.</param>
/// <param name="homeIdPath">This home's identity, from <see cref="KeypasteHome.HomeIdPath"/>.</param>
public sealed class AgentRulesFile(string path, string homeIdPath)
{
    // How long a change waits for another keypaste's change to the same rules to end.
    private static readonly TimeSpan _lockWait = TimeSpan.FromSeconds(10);

    private const string _sealTable = "seal";
    private const string _macKey = "mac";
    private const string _rulesTable = "rules";
    private const string _agentTable = "agent";
    private const string _linkedHostsKey = "hosts_and_references";
    private const string _nameKey = "name";
    private const string _runKey = "run";
    private const string _connectionKey = "connection";
    private const string _on = "on";
    private const string _off = "off";
    private const string _alwaysTable = "always";
    private const string _pickTable = "pick";
    private const string _agentKey = "agent";
    private const string _itemKey = "item";
    private const string _fieldKey = "field";
    private const string _customFieldKey = "custom_field";
    private const string _ruleKey = "rule";
    private const string _fillTable = AgentRulesUpgrade.FillTable;
    private const string _pairingKey = AgentRulesUpgrade.FillPairingKey;
    private const string _pairedKey = AgentRulesUpgrade.FillPairedKey;
    private const string _originKey = AgentRulesUpgrade.FillOriginKey;
    private const string _siteKey = AgentRulesUpgrade.FillSiteKey;
    private const string _ruleTable = "rule";
    private const string _typesTable = "types";
    private const string _recordsKey = "records";
    private const string _fullKey = "full";

    // How many field type records one [[types]] section holds, so its line stays within a line's length.
    private const int _recordsPerSection = 28;
    private const string _typeKey = "type";
    private const string _vaultKey = "vault";
    private const string _thisVault = "this";
    private const string _projectKey = "project";

    // The most [[fill]] sections an earlier keypaste wrote, each remembering a login filled on a site.
    private const int _retiredFills = 128;

    // Room for every agent, every remembered answer, each naming a field or an attachment and a name up to a request's length, and an earlier keypaste's [[fill]] sections.
    private static readonly TomlLimits _limits = TomlLimits.Policy with
    {
        Tables = AgentRules.MaximumAgents + AgentRules.MaximumRemembered + AgentRules.MaximumRules + (AgentRules.MaximumRecords / _recordsPerSection) + _retiredFills + 3
            + (AccessSentenceSections.Maximum * 4),
        Pairs = AccessSentenceSections.Keys,
        Lines = 2048 + (AccessSentenceSections.Maximum * AccessSentenceSections.Keys) + (_retiredFills * 6) + (AgentRules.MaximumRules * 7) + (AgentRules.MaximumRecords / _recordsPerSection * 3),
        Bytes = 1024 * 1024,
        Items = _recordsPerSection,
        LineLength = 8192,
        StringLength = 8000,
    };

    /// <summary>The file the rules are read from and written to.</summary>
    public string Path { get; } = path ?? throw new ArgumentNullException(nameof(path));

    /// <summary>This home's identity, which every vault's rules in the home share.</summary>
    public string HomeIdPath { get; } = homeIdPath ?? throw new ArgumentNullException(nameof(homeIdPath));

    /// <summary>The next rules, sealed and whole, beside the file until the vault has counted them and they take its place.</summary>
    private string NextPath => Path + ".next";

    /// <summary>The folder rules that were started over are kept in, which nothing reads again.</summary>
    internal const string AsideDirectoryName = "old";

    // More files than anyone's vaults make is another program's doing, and is not read through.
    private const int _mostOthers = 256;

    // How many of a vault's rules files that were started over are kept.
    private const int _keptAside = 3;

    /// <summary>Whether a change left its next rules beside the file, so the change is under way or stopped part-way through.</summary>
    internal bool HasNext => File.Exists(NextPath);

    /// <summary>Takes the one lock every change to these rules is read, made and written under, waiting a while for another keypaste to end its own.</summary>
    /// <param name="problem">Why it could not be taken, otherwise empty.</param>
    /// <returns>The held lock, which ends with its process too, or null.</returns>
    internal IDisposable? Hold(out string problem) => Hold(Path, _lockWait, out problem);

    /// <summary>Takes the lock only when nothing holds it now.</summary>
    /// <returns>The held lock, or null.</returns>
    internal IDisposable? HoldIfFree() => Hold(Path, TimeSpan.Zero, out _);

    /// <summary>Takes the lock of a file the agent rules depend on, waiting a while for another keypaste to end its own change.</summary>
    /// <param name="path">The file.</param>
    /// <param name="problem">Why it could not be taken, otherwise empty.</param>
    /// <returns>The held lock, or null.</returns>
    internal static IDisposable? Hold(string path, out string problem) => Hold(path, _lockWait, out problem);

    private static FileStream? Hold(string path, TimeSpan wait, out string problem)
    {
        if (FileLocking.IsDisabled)
        {
            problem = FileLocking.Refusal;
            return null;
        }

        var deadline = Environment.TickCount64 + (long)wait.TotalMilliseconds;

        while (true)
        {
            try
            {
                HomeFiles.CreateFolder(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
                problem = string.Empty;
                return HomeFiles.Hold(path + ".lock");
            }
            catch (IOException) when (Environment.TickCount64 < deadline)
            {
                Thread.Sleep(50);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = $"another keypaste is changing these agent rules, or {path} cannot be locked: {ex.Message}; try again";
                return null;
            }
        }
    }

    /// <summary>A vault's rules in a home.</summary>
    /// <param name="home"><c>KEYPASTE_HOME</c>, or null for the default home.</param>
    /// <param name="vault">The vault.</param>
    /// <returns>The file.</returns>
    public static AgentRulesFile For(string? home, VaultIdentity vault) =>
        new(KeypasteHome.AgentsPath(home, vault), KeypasteHome.HomeIdPath(home));

    /// <summary>The one <c>agents.toml</c> every vault in a home shared before each vault kept its own, read only for what it blocks.</summary>
    /// <param name="home"><c>KEYPASTE_HOME</c>, or null for the default home.</param>
    /// <returns>The file.</returns>
    public static AgentRulesFile Shared(string? home) =>
        new(KeypasteHome.SharedAgentsPath(home), KeypasteHome.HomeIdPath(home));

    /// <summary>The rules the file says, unverified: what <c>keypaste agents</c> lists.</summary>
    /// <param name="rules">The rules, when the file could be read.</param>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>False when the file holds what keypaste cannot read.</returns>
    public bool TryRead([NotNullWhen(true)] out AgentRules? rules, out string problem)
    {
        rules = TryReadFile(out var read, out problem) ? read.Rules : null;
        return rules is not null;
    }

    /// <summary>The rules the file says and the seal it carries.</summary>
    /// <param name="read">What it says, when the file could be read.</param>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>False when the file holds what keypaste cannot read.</returns>
    public bool TryReadFile([NotNullWhen(true)] out RulesFileRead? read, out string problem) => TryReadFile(Path, out read, out problem);

    /// <summary>What the next rules beside the file say and the seal they carry.</summary>
    /// <param name="read">What they say, when they could be read.</param>
    /// <returns>False when they cannot be read.</returns>
    internal bool TryReadNext([NotNullWhen(true)] out RulesFileRead? read) => TryReadFile(NextPath, out read, out _);

    /// <summary>The rules files of the home's other vaults, and any next one beside them, each with what changes when it is written; none when they can't be listed.</summary>
    internal IReadOnlyList<(string Path, string Written)> Others()
    {
        var own = VaultOf(System.IO.Path.GetFileName(Path));

        try
        {
            var directory = new DirectoryInfo(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
            return own is null || !directory.Exists
                ? []
                : [.. directory.EnumerateFiles("*.toml*").Where(file => VaultOf(file.Name) is { } vault && vault != own).Take(_mostOthers).Select(Written)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>This file with what changes when it is written, as <see cref="Others"/> gives each, or none where there is none.</summary>
    internal IReadOnlyList<(string Path, string Written)> Itself()
    {
        try
        {
            FileInfo file = new(Path);
            return file.Exists ? [Written(file)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static (string Path, string Written) Written(FileInfo file) =>
        (file.FullName, string.Create(CultureInfo.InvariantCulture, $"{file.Name} {file.Length} {file.LastWriteTimeUtc.Ticks}"));

    /// <summary>The vault's key a rules file is named by, or null for another file.</summary>
    private static string? VaultOf(string name) =>
        name.Length > VaultIdentity.KeyLength && name[VaultIdentity.KeyLength..] is ".toml" or ".toml.next" && name.Take(VaultIdentity.KeyLength).All(char.IsAsciiHexDigitLower)
            ? name[..VaultIdentity.KeyLength]
            : null;

    /// <summary>What a rules file says and the seal it carries.</summary>
    /// <param name="path">The file.</param>
    /// <param name="read">What it says, when it could be read.</param>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>False when it holds what keypaste cannot read.</returns>
    internal static bool TryReadFile(string path, [NotNullWhen(true)] out RulesFileRead? read, out string problem)
    {
        byte[] bytes;

        try
        {
            if (ReadBounded(path) is not { } held)
            {
                read = new RulesFileRead(AgentRules.Defaults, null, Present: false);
                problem = string.Empty;
                return true;
            }

            bytes = held;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            read = null;
            problem = $"{path} could not be read: {ex.Message}";
            return false;
        }

        if (!Toml.TryDecode(bytes, _limits, out var text, out var error)
            || !Toml.TryParse(text, _limits, out var document, out error)
            || !TryParse(document, out var rules, out var seal, out var covered, out var reset, out var earlier, out error))
        {
            read = null;
            problem = $"{path}: {error}";
            return false;
        }

        read = new RulesFileRead(rules, seal, Present: true) { Covered = covered, Reset = reset, Earlier = earlier };
        problem = string.Empty;
        return true;
    }

    /// <summary>Whether a file can be opened and read now, whatever it says.</summary>
    /// <param name="path">The file.</param>
    internal static bool CanOpen(string path)
    {
        try
        {
            _ = ReadBounded(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A file's bytes, no further than one past the most a rules file may hold, or null when there is none; another program can put anything there, however large, or a pipe.</summary>
    /// <exception cref="IOException">It is not a file, or can't be read.</exception>
    private static byte[]? ReadBounded(string path)
    {
        try
        {
            using var stream = Open(path);

            if (stream is null)
            {
                return null;
            }

            var bytes = new byte[(int)Math.Min(stream.Length, _limits.Bytes + 1)];
            return bytes[..stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false)];
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static FileStream? Open(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }

        return UnixFileFacts.TryOpenRegular(File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path, out var stream, out var missing, out var problem) ? stream
            : missing ? null
            : throw new IOException(problem);
    }

    /// <summary>This home's identity, or null when there is none yet or it is not one keypaste wrote.</summary>
    /// <returns>The identity.</returns>
    public string? HomeId()
    {
        try
        {
            return ReadHomeId();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string? ReadHomeId()
    {
        var id = File.ReadAllText(HomeIdPath).Trim();
        return id.Length == 32 && id.All(char.IsAsciiHexDigitLower) ? id : null;
    }

    /// <summary>This home's identity, made at random and written beside the file when there is none.</summary>
    /// <param name="id">The identity, when there is one.</param>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>Whether there is one.</returns>
    public bool TryEnsureHomeId([NotNullWhen(true)] out string? id, out string problem)
    {
        id = HomeId();
        problem = string.Empty;

        if (id is not null)
        {
            return true;
        }

        // Owners of several vaults can start at once in a new home, and every rule is sealed over the one identity they share.
        using var held = Hold(HomeIdPath, _lockWait, out problem);

        if (held is null)
        {
            return false;
        }

        try
        {
            // One that is there and cannot be read now is not made again, which would end every rule sealed over it.
            id = File.Exists(HomeIdPath) ? ReadHomeId() : null;

            if (id is not null)
            {
                return true;
            }

            var made = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            HomeFiles.Replace(HomeIdPath, Encoding.UTF8.GetBytes(made + "\n"));
            id = made;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{HomeIdPath} could not be read or written: {ex.Message}";
            return false;
        }
    }

    /// <summary>The rules as the seal covers them: the file's sections, without its comments or its seal.</summary>
    /// <param name="rules">The rules.</param>
    /// <returns>The text.</returns>
    /// <exception cref="ArgumentException">An agent's name cannot be written.</exception>
    public static string Canonical(AgentRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        return Render(new TomlWriter(_limits), rules, numberedRuns: false, Retired.None).ToString();
    }

    /// <summary>Writes the rules in place of what the file holds, in one rename.</summary>
    /// <param name="rules">The rules.</param>
    /// <param name="seal">The seal the owner computed for them, or null to write them unsealed, which no owner then follows.</param>
    /// <param name="problem">Why it was not written, otherwise empty.</param>
    /// <returns>Whether the file holds them.</returns>
    /// <remarks>A file that cannot be read now is left as it is, so a hand edit part-way through is not lost.</remarks>
    public bool TryWrite(AgentRules rules, string? seal, out string problem) => TryWrite(Path, rules, seal, out problem);

    /// <summary>Writes the next rules beside the file, leaving the file as it is.</summary>
    /// <param name="rules">The rules.</param>
    /// <param name="seal">Their seal.</param>
    /// <param name="problem">Why they were not written, otherwise empty.</param>
    /// <returns>Whether they are there, whole.</returns>
    internal bool TryWriteNext(AgentRules rules, string seal, out string problem) => TryWrite(NextPath, rules, seal, out problem);

    /// <summary>Puts the next rules in the file's place, in one rename.</summary>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>Whether they are there; otherwise they stay beside the file, still sealed and read from there, and the next read or change tries again.</returns>
    internal bool TryTakeNext(out string problem)
    {
        try
        {
            HomeFiles.MoveReplacing(NextPath, Path);
            problem = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{Path} could not be written: {ex.Message}";
            return false;
        }
    }

    /// <summary>Drops next rules the vault never counted.</summary>
    internal void DropNext()
    {
        try
        {
            HomeFiles.Delete(NextPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The vault never counted them, so nothing follows them; the next change replaces them.
        }
    }

    /// <summary>Moves the file aside, whatever it holds, for rules that start over. The caller holds the lock.</summary>
    /// <param name="aside">Where it is kept, or null when there was no file.</param>
    /// <param name="problem">Why it could not be, otherwise empty.</param>
    /// <returns>Whether nothing is left at the file's own path.</returns>
    internal bool TrySetAside(out string? aside, out string problem)
    {
        aside = null;
        problem = string.Empty;

        if (!System.IO.Path.Exists(Path))
        {
            return true;
        }

        if (Directory.Exists(Path))
        {
            problem = $"{Path} is a folder, where this vault's agent rules file goes; move it somewhere else, then try again";
            return false;
        }

        try
        {
            var kept = System.IO.Path.Combine(AsideDirectory, string.Create(CultureInfo.InvariantCulture, $"{AsideName}-{TimeProvider.System.GetUtcNow():yyyyMMdd'T'HHmmssfff}.toml"));
            HomeFiles.MoveWithoutReplacing(Path, kept);
            aside = kept;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{Path} could not be kept in {AsideDirectory}: {ex.Message}";
            return false;
        }
    }

    /// <summary>Puts a file set aside back, when the rules did not start over after all.</summary>
    /// <param name="aside">Where it is kept.</param>
    internal void PutBack(string aside)
    {
        try
        {
            HomeFiles.MoveWithoutReplacing(aside, Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It stays where it is kept, and the vault goes on saying its rules are missing.
        }
    }

    /// <summary>Drops all but the last few files this vault's rules were set aside in.</summary>
    internal void DropOldest()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(AsideDirectory, $"{AsideName}-*.toml").OrderDescending(StringComparer.Ordinal).Skip(_keptAside).ToList())
            {
                HomeFiles.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // One kept longer than it had to be is dropped the next time.
        }
    }

    private string AsideDirectory => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!, AsideDirectoryName);

    /// <summary>The vault's key the file is named by.</summary>
    internal string VaultKey => KeyOf(Path) ?? AsideName;

    /// <summary>The key of the vault a rules file of the home is named by, or null for a file named by none.</summary>
    internal static string? KeyOf(string path) => VaultOf(System.IO.Path.GetFileName(path));

    /// <summary>Copies the file as it is, one an earlier keypaste wrote, to the folder of kept files under a name <see cref="DropOldest"/> leaves alone. The caller holds the lock.</summary>
    /// <param name="problem">Why it could not be, otherwise empty.</param>
    /// <returns>Whether the copy is there.</returns>
    internal bool TryKeepEarlier(out string problem)
    {
        try
        {
            HomeFiles.Replace(EarlierPath, ReadBounded(Path) ?? throw new FileNotFoundException(null, Path));
            problem = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{Path} could not be kept in {AsideDirectory}: {ex.Message}";
            return false;
        }
    }

    /// <summary>Where the file keypaste 1.0.2 or earlier wrote is kept.</summary>
    internal string EarlierPath => System.IO.Path.Combine(AsideDirectory, $"{AsideName}.before-1.1.0.toml");

    private string AsideName => System.IO.Path.GetFileNameWithoutExtension(Path);

    private bool TryWrite(string path, AgentRules rules, string? seal, out string problem)
    {
        ArgumentNullException.ThrowIfNull(rules);

        if (File.Exists(Path) && !TryReadFile(out _, out problem))
        {
            problem = $"{problem}; keypaste left it as it is";
            return false;
        }

        if (rules.Agents.FirstOrDefault(agent => !CanWrite(agent.Name)) is { } unwritable)
        {
            problem = $"an agent's name cannot be written: {unwritable.Name}";
            return false;
        }

        if (rules.Answers.Any(answer => !CanWrite(answer.Field.Name)) || rules.Picks.Any(pick => !CanWrite(pick.Name) || !CanWrite(pick.Field.Name))
            || rules.Rules.Any(rule => rule.Project is { } project && !CanWrite(project)))
        {
            problem = "a remembered answer names a field or an item that cannot be written";
            return false;
        }

        if (rules.Sentences.Access.Count + rules.Sentences.Seen.Count + rules.Sentences.Suggestions.Count > AccessSentenceSections.Maximum)
        {
            problem = $"keypaste keeps at most {AccessSentenceSections.Maximum} settings about agents in one vault; remove one first";
            return false;
        }

        var writer = new TomlWriter(_limits)
            .Comment(" What every AI agent gets on this computer. keypaste writes this file and seals it with a key the vault holds;")
            .Comment(" a change made anywhere else is ignored, and every value is asked about, until you start the rules over in keypaste.");
        Render(writer, rules, numberedRuns: false, Retired.None);

        if (seal is not null)
        {
            writer.BlankLine().Table(_sealTable).Text(_macKey, seal);
        }

        try
        {
            HomeFiles.Replace(path, Encoding.UTF8.GetBytes(writer.ToString()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{path} could not be written: {ex.Message}";
            return false;
        }

        problem = string.Empty;
        return true;
    }

    /// <summary>The rules' sections.</summary>
    /// <param name="writer">Where they go.</param>
    /// <param name="rules">The rules.</param>
    /// <param name="numberedRuns">Whether to render them as keypaste 1.0.0 did, every agent's run a number, to check a seal it wrote.</param>
    /// <param name="retired">The keys an earlier build wrote that are no longer read, rendered where it wrote them, to check a seal it wrote.</param>
    private static TomlWriter Render(TomlWriter writer, AgentRules rules, bool numberedRuns, Retired retired)
    {
        writer.Table(_rulesTable);

        if (retired.Format is { } format)
        {
            writer.Number(AgentRulesUpgrade.FormatKey, format);
        }

        foreach (var (key, text) in retired.Rules.Where(pair => pair.Key == AgentRulesUpgrade.UsernameKey))
        {
            writer.Text(key, text);
        }

        // Written only while shown, so a file sealed before the switch existed still renders, and seals, as it did.
        if (rules.ShowsLinkedHosts)
        {
            writer.Text(_linkedHostsKey, "shown");
        }

        // Written only while on, for the same reason.
        if (rules.EveryAgentRuns)
        {
            writer.Text(_runKey, _on);
        }

        foreach (var (key, text) in retired.Rules.Where(pair => pair.Key != AgentRulesUpgrade.UsernameKey))
        {
            writer.Text(key, text);
        }

        foreach (var rule in rules.Rules)
        {
            writer.BlankLine().Table(_ruleTable);

            if (rule.Type is { } type)
            {
                writer.Text(_typeKey, type.Token);
            }

            if (rule.Agent is { } agent)
            {
                writer.Text(_agentKey, agent);
            }

            if (rule.ThisVault)
            {
                writer.Text(_vaultKey, _thisVault);
            }

            if (rule.Project is { } project)
            {
                writer.Text(_projectKey, project);
            }

            writer.Text(_ruleKey, Word(rule.Rule));
        }

        foreach (var agent in rules.Agents)
        {
            writer.BlankLine().Table(_agentTable).Text(_nameKey, agent.Name);

            if (numberedRuns)
            {
                writer.Number(_runKey, AgentRulesUpgrade.NumberedRun(agent.Run), AgentRulesUpgrade.NumberedRunComment);
            }
            else if (agent.Run is { } run)
            {
                writer.Text(_runKey, run ? _on : _off);
            }

            if (agent.Connection is { } connection)
            {
                writer.Text(_connectionKey, connection);
            }

            foreach (var (_, key, text) in retired.Agents.Where(pair => pair.Agent == agent.Name))
            {
                writer.Text(key, text);
            }
        }

        foreach (var answer in retired.Answers ?? rules.Answers)
        {
            writer.BlankLine().Table(_alwaysTable).Text(_agentKey, answer.Agent).Text(_itemKey, answer.Item).Text(FieldKeyOf(answer.Field), FieldTextOf(answer.Field)).Text(_ruleKey, Word(answer.Rule));
        }

        foreach (var pick in retired.Picks ?? rules.Picks)
        {
            writer.BlankLine().Table(_pickTable).Text(_agentKey, pick.Agent).Text(_nameKey, pick.Name).Text(FieldKeyOf(pick.Field), FieldTextOf(pick.Field)).Text(_itemKey, pick.Item);
        }

        var records = rules.Records.OrderBy(record => record.Key, StringComparer.Ordinal).Select(record => $"{record.Key}={FieldTypes.Token(record.Value)}").ToList();

        for (var at = 0; at < records.Count || (at == 0 && rules.RecordsFull); at += _recordsPerSection)
        {
            writer.BlankLine().Table(_typesTable);

            if (at == 0 && rules.RecordsFull)
            {
                writer.Text(_fullKey, "yes");
            }

            if (at < records.Count)
            {
                writer.Strings(_recordsKey, records.GetRange(at, Math.Min(_recordsPerSection, records.Count - at)));
            }
        }

        AccessSentenceSections.Write(writer, rules.Sentences);
        return writer;
    }

    /// <summary>
    /// What the file says apart from the rules this build reads, rendered where the file has it so a seal over it is checked: its format
    /// version, null where it has none; the keys an earlier build wrote that this one does not read, those of <c>[[rules]]</c> and each
    /// <c>[[agent]]</c>'s by its name, in file order; and the remembered answers and picks as an earlier build wrote them, null where they
    /// are the rules' own.
    /// </summary>
    private sealed record Retired(List<(string Key, string Text)> Rules, List<(string Agent, string Key, string Text)> Agents)
    {
        public static Retired None { get; } = new([], []) { Format = AgentRulesUpgrade.CurrentFormat };

        public int? Format { get; set; }

        public IReadOnlyList<RememberedAnswer>? Answers { get; set; }

        public IReadOnlyList<RememberedPick>? Picks { get; set; }
    }

    /// <summary>What the seal covers in a file an earlier keypaste wrote: the rules, then its <c>[[fill]]</c> sections as it rendered them.</summary>
    private static string Covered(AgentRules rules, bool numberedRuns, Retired retired, IReadOnlyList<(string SiteKey, string[] Texts)> fills)
    {
        var writer = Render(new TomlWriter(_limits), rules, numberedRuns, retired);

        foreach (var (siteKey, texts) in fills)
        {
            writer.BlankLine().Table(_fillTable).Text(_pairingKey, texts[0]).Text(_pairedKey, texts[1]).Text(siteKey, texts[2]).Text(_itemKey, texts[3]);
        }

        return writer.ToString();
    }

    private static bool CanWrite(string value) => new TomlWriter(_limits).CanWrite(_nameKey, value);

    private static bool TryParse(TomlDocument document, [NotNullWhen(true)] out AgentRules? rules, out string? seal, out string covered, out int reset, out EarlierRules? earlier, out string error)
    {
        rules = null;
        seal = null;
        covered = string.Empty;
        reset = 0;
        earlier = null;
        var parsed = AgentRules.Defaults;
        List<KnownAgent> agents = [];
        List<TypeRule> typeRules = [];
        Dictionary<string, FieldType> records = new(StringComparer.Ordinal);
        var recordsFull = false;
        Retired retired = new([], []);
        List<RememberedAnswer> answers = [];
        List<RememberedPick> picks = [];
        List<(string SiteKey, string[] Texts)> fills = [];
        AccessSentenceSections sections = new();
        var hasSections = false;
        var sawRules = false;
        var numberedRuns = false;

        foreach (var table in document.Tables)
        {
            switch (table.Name)
            {
                case _sealTable when seal is not null:
                    error = $"{At(table.Line)}: only one [[{_sealTable}]] section is read";
                    return false;
                case _sealTable:
                    if (table.Pairs is not [{ Key: _macKey, Value: { Kind: TomlValueKind.Text, Text: var mac } }])
                    {
                        error = $"{At(table.Line)}: [[{_sealTable}]] holds one mac";
                        return false;
                    }

                    seal = mac;
                    break;
                case _rulesTable when sawRules:
                    error = $"{At(table.Line)}: only one [[{_rulesTable}]] section is read";
                    return false;
                case _rulesTable:
                    sawRules = true;

                    if (!TryRules(table, parsed, retired, out parsed, out error))
                    {
                        return false;
                    }

                    break;
                case _agentTable:
                    if (!TryAgent(table, out var agent, out var numbered, retired, out error))
                    {
                        return false;
                    }

                    numberedRuns |= numbered;

                    agents.Add(agent);
                    break;
                case _alwaysTable:
                    if (!TryAnswer(table, out var answer, out error))
                    {
                        return false;
                    }

                    answers.Add(answer);
                    break;
                case _pickTable:
                    if (!TryPick(table, out var pick, out error))
                    {
                        return false;
                    }

                    picks.Add(pick);
                    break;
                case _ruleTable:
                    if (!TryRule(table, out var rule, out error))
                    {
                        return false;
                    }

                    typeRules.Add(rule);
                    break;
                case _typesTable:
                    if (!TryTypes(table, records, ref recordsFull, out error))
                    {
                        return false;
                    }

                    break;
                case _fillTable:
                    if (!TryRetiredFill(table, out var fill, out error))
                    {
                        return false;
                    }

                    fills.Add(fill);
                    break;
                case var name when AccessSentenceSections.Has(name):
                    if (!sections.TryAdd(table))
                    {
                        error = $"{At(table.Line)}: this [[{table.Name}]] section holds something keypaste can't read";
                        return false;
                    }

                    hasSections = true;
                    break;
                default:
                    error = $"{At(table.Line)}: [[{table.Name}]] is not a section keypaste reads here";
                    return false;
            }
        }

        // keypaste 1.0.0 had no run for every agent, so a file with numbered runs and one is no file it wrote.
        if (numberedRuns && parsed.EveryAgentRuns)
        {
            error = "an [[agent]] run that is a number goes with no run in [[rules]]";
            return false;
        }

        if (agents.Select(agent => agent.Name).Distinct(StringComparer.Ordinal).Count() != agents.Count)
        {
            error = "two [[agent]] sections name the same agent";
            return false;
        }

        if (answers.Count + picks.Count > AgentRules.MaximumRemembered)
        {
            error = $"keypaste reads at most {AgentRules.MaximumRemembered} [[{_alwaysTable}]] and [[{_pickTable}]] sections";
            return false;
        }

        if (answers.GroupBy(answer => (answer.Agent, answer.Item, answer.Field)).Any(same => same.Count() > 1)
            || picks.GroupBy(pick => (pick.Agent, pick.Name, pick.Field)).Any(same => same.Count() > 1))
        {
            error = "two sections remember an answer for the same agent and field";
            return false;
        }

        if (typeRules.Count > AgentRules.MaximumRules || typeRules.Where((rule, at) => typeRules.Skip(at + 1).Any(rule.SameScope)).Any())
        {
            error = $"keypaste reads at most {AgentRules.MaximumRules} [[{_ruleTable}]] sections, each for a scope no other names";
            return false;
        }

        if (typeRules.FirstOrDefault(rule => rule.Agent is { } named && !agents.Any(agent => agent.Name == named)) is { } stray)
        {
            error = $"a [[{_ruleTable}]] names {stray.Agent}, which no [[agent]] section names";
            return false;
        }

        if (records.Count > AgentRules.MaximumRecords)
        {
            error = $"keypaste reads at most {AgentRules.MaximumRecords} field type records";
            return false;
        }

        var isEarlier = retired.Format is null;

        if (sections.Read() is not { } sentences || (isEarlier && hasSections))
        {
            error = "its sections on what agents may do don't go together";
            return false;
        }

        List<RememberedAnswer> kept = isEarlier ? answers.FindAll(AgentRulesUpgrade.Survives) : answers;
        rules = (parsed with { Agents = agents, Sentences = sentences }).Read(typeRules, records, recordsFull, kept, isEarlier ? [] : picks);

        if (isEarlier)
        {
            retired.Answers = answers;
            retired.Picks = picks;
            earlier = new EarlierRules(
                [
                    .. retired.Rules.Where(rule => AgentRulesUpgrade.IsRetiredAgentKey(rule.Key)).Select(rule => new EarlierRule(null, AgentRulesUpgrade.CategoryOf(rule.Key), Ruled(rule.Text))),
                    .. retired.Agents.Select(rule => new EarlierRule(rule.Agent, AgentRulesUpgrade.CategoryOf(rule.Key), Ruled(rule.Text))),
                ],
                agents,
                answers);
        }

        covered = Covered(rules, numberedRuns, retired, fills);
        reset = isEarlier ? retired.Rules.Count + retired.Agents.Count + (answers.Count - kept.Count) + picks.Count : 0;
        error = string.Empty;
        return true;

        static AccessRule Ruled(string word) => TryWord(word, out var rule) ? rule : throw new ArgumentException($"{word} is no rule", nameof(word));
    }

    private static bool TryRules(TomlTable table, AgentRules start, Retired retired, out AgentRules rules, out string error)
    {
        rules = start;

        foreach (var pair in table.Pairs)
        {
            if (string.Equals(pair.Key, AgentRulesUpgrade.FormatKey, StringComparison.Ordinal))
            {
                if (pair.Value is not { Kind: TomlValueKind.Number, Number: > 0 and var format })
                {
                    error = $"{At(pair.Line)}: {AgentRulesUpgrade.FormatKey} is a whole number";
                    return false;
                }

                if (format < AgentRulesUpgrade.CurrentFormat)
                {
                    error = $"{At(pair.Line)}: a test version of keypaste wrote these rules, and no released version reads them";
                    return false;
                }

                if (format > AgentRulesUpgrade.CurrentFormat)
                {
                    error = $"{At(pair.Line)}: a newer keypaste wrote this file; update keypaste to read it";
                    return false;
                }

                retired.Format = format;
                continue;
            }

            if (pair.Value.Kind != TomlValueKind.Text)
            {
                error = $"{At(pair.Line)}: {pair.Key} is a quoted word";
                return false;
            }

            if (AgentRulesUpgrade.IsRetiredRulesKey(pair.Key))
            {
                if (!(pair.Key == AgentRulesUpgrade.UsernameKey ? pair.Value.Text is "shown" or "hidden" : TryWord(pair.Value.Text, out _)))
                {
                    error = $"{At(pair.Line)}: {pair.Key} = \"{pair.Value.Text}\" is not a rule keypaste reads";
                    return false;
                }

                retired.Rules.Add((pair.Key, pair.Value.Text));
                continue;
            }

            if (string.Equals(pair.Key, _runKey, StringComparison.Ordinal))
            {
                if (!TryOnOff(pair.Value.Text, out var everyRuns))
                {
                    error = $"{At(pair.Line)}: {_runKey} is \"{_on}\" or \"{_off}\"";
                    return false;
                }

                rules = rules with { EveryAgentRuns = everyRuns };
                continue;
            }

            if (string.Equals(pair.Key, _linkedHostsKey, StringComparison.Ordinal))
            {
                switch (pair.Value.Text)
                {
                    case "shown":
                        rules = rules with { ShowsLinkedHosts = true };
                        continue;
                    case "hidden":
                        rules = rules with { ShowsLinkedHosts = false };
                        continue;
                    default:
                        error = $"{At(pair.Line)}: {_linkedHostsKey} is \"shown\" or \"hidden\"";
                        return false;
                }
            }

            error = $"{At(pair.Line)}: {pair.Key} is not a key keypaste reads in [[{_rulesTable}]]; a rule for a type is a [[{_ruleTable}]] section";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>A <c>[[rule]]</c> section: an optional type, agent, vault and project, and its rule.</summary>
    private static bool TryRule(TomlTable table, [NotNullWhen(true)] out TypeRule? rule, out string error)
    {
        rule = null;
        RuledType? type = null;
        string? agent = null;
        string? project = null;
        var thisVault = false;
        AccessRule? decided = null;

        foreach (var pair in table.Pairs)
        {
            if (!TryRulePair(pair, ref type, ref agent, ref thisVault, ref project, ref decided))
            {
                error = $"{At(pair.Line)}: a [[{_ruleTable}]] holds an optional type ({string.Join(", ", RuledType.All.Select(ruled => ruled.Token))}), agent, vault = \"{_thisVault}\" and project, and a rule: ask, allow or block";
                return false;
            }
        }

        if (decided is not { } set)
        {
            error = $"{At(table.Line)}: a [[{_ruleTable}]] needs a rule: ask, allow or block";
            return false;
        }

        rule = new TypeRule(type, agent, thisVault, project, set);
        error = string.Empty;
        return true;
    }

    /// <summary>Reads one key of a <c>[[rule]]</c> section into what it sets; false for a key or a value keypaste does not read there.</summary>
    private static bool TryRulePair(TomlPair pair, ref RuledType? type, ref string? agent, ref bool thisVault, ref string? project, ref AccessRule? rule)
    {
        if (pair.Value.Kind != TomlValueKind.Text)
        {
            return false;
        }

        var text = pair.Value.Text;

        switch (pair.Key)
        {
            case _typeKey when RuledType.TryParse(text, out var parsed):
                type = parsed;
                return true;
            case _agentKey when AgentNames.IsNamed(text):
                agent = text;
                return true;
            case _vaultKey when text == _thisVault:
                thisVault = true;
                return true;
            case _projectKey when text.Length > 0:
                project = text;
                return true;
            case _ruleKey when TryWord(text, out var word):
                rule = word;
                return true;
            default:
                return false;
        }
    }

    /// <summary>A <c>[[types]]</c> section: field type records, each <c>key=type</c>, and whether some could not be kept.</summary>
    private static bool TryTypes(TomlTable table, Dictionary<string, FieldType> records, ref bool full, out string error)
    {
        foreach (var pair in table.Pairs)
        {
            switch (pair.Key, pair.Value.Kind)
            {
                case (_fullKey, TomlValueKind.Text) when pair.Value.Text == "yes":
                    full = true;
                    continue;
                case (_recordsKey, TomlValueKind.Array):
                    foreach (var item in pair.Value.Items)
                    {
                        var equals = item.IndexOf('=', StringComparison.Ordinal);

                        if (equals != 16 || !item[..equals].All(char.IsAsciiHexDigitLower) || !FieldTypes.TryParse(item[(equals + 1)..], out var type) || !records.TryAdd(item[..equals], type))
                        {
                            error = $"{At(pair.Line)}: a field type record is a key of 16 hex characters, =, and a type, each key once";
                            return false;
                        }
                    }

                    continue;
                default:
                    error = $"{At(pair.Line)}: a [[{_typesTable}]] holds records and full = \"yes\"";
                    return false;
            }
        }

        error = string.Empty;
        return true;
    }

    /// <summary>An <c>[[agent]]</c> section: its name and its run.</summary>
    /// <param name="table">The section.</param>
    /// <param name="agent">The agent, when the section reads.</param>
    /// <param name="numbered">Whether its run is a number, as keypaste 1.0.0 wrote it: 1 its own On, 0 following Every agent, which was off.</param>
    /// <param name="retired">Where the keys an earlier build wrote for its rules by category are kept, unread.</param>
    /// <param name="error">Why it does not read, otherwise empty.</param>
    private static bool TryAgent(TomlTable table, [NotNullWhen(true)] out KnownAgent? agent, out bool numbered, Retired retired, out string error)
    {
        agent = null;
        numbered = false;

        if (!table.TryGet(_nameKey, out var name) || name.Value.Kind != TomlValueKind.Text || !AgentNames.IsNamed(name.Value.Text))
        {
            error = $"{At(table.Line)}: an [[agent]] section needs a name, its bridge's --client-label";
            return false;
        }

        bool? run = null;

        if (table.TryGet(_runKey, out var runs))
        {
            switch (runs.Value)
            {
                case { Kind: TomlValueKind.Number, Number: 0 or 1 }:
                    numbered = true;
                    run = AgentRulesUpgrade.RunOfNumber(runs.Value.Number);
                    break;
                case { Kind: TomlValueKind.Text } when TryOnOff(runs.Value.Text, out var own):
                    run = own;
                    break;
                default:
                    error = $"{At(runs.Line)}: run is \"{_on}\" or \"{_off}\"";
                    return false;
            }
        }

        string? connection = null;

        if (table.TryGet(_connectionKey, out var connected))
        {
            if (connected.Value.Kind != TomlValueKind.Text)
            {
                error = $"{At(connected.Line)}: {_connectionKey} is text";
                return false;
            }

            connection = connected.Value.Text;
        }

        foreach (var pair in table.Pairs.Where(pair => pair.Key is not (_nameKey or _runKey or _connectionKey)))
        {
            if (!AgentRulesUpgrade.IsRetiredAgentKey(pair.Key) || pair.Value.Kind != TomlValueKind.Text || !TryWord(pair.Value.Text, out _))
            {
                error = $"{At(pair.Line)}: {pair.Key} is not a key keypaste reads in [[agent]]; a rule for a type is a [[{_ruleTable}]] section";
                return false;
            }

            retired.Agents.Add((name.Value.Text, pair.Key, pair.Value.Text));
        }

        agent = new KnownAgent(name.Value.Text, run) { Connection = connection };
        error = string.Empty;
        return true;
    }

    // A field spelled as an attachment is written under a key of its own, since "field" has always named that attachment.
    private static string FieldKeyOf(RequestSubject subject) => subject.LooksLikeAttachment ? _customFieldKey : _fieldKey;

    private static string FieldTextOf(RequestSubject subject) => subject.LooksLikeAttachment ? subject.Name : subject.Key;

    private static RequestSubject Subject(string key, string text) => key == _customFieldKey ? RequestSubject.OfField(text) : RequestSubject.Parse(text);

    private static bool TryAnswer(TomlTable table, [NotNullWhen(true)] out RememberedAnswer? answer, out string error)
    {
        answer = null;

        var fieldKey = table.TryGet(_customFieldKey, out _) ? _customFieldKey : _fieldKey;

        if (!TryTexts(table, [_agentKey, _itemKey, fieldKey, _ruleKey], out var texts, out error))
        {
            return false;
        }

        if (!AgentNames.IsNamed(texts[0]) || !AgentRules.IsItem(texts[1]) || texts[2].Length == 0 || !TryWord(texts[3], out var rule) || rule == AccessRule.Ask)
        {
            error = $"{At(table.Line)}: an [[{_alwaysTable}]] section names an agent, an item's UUID and a field, and its rule is allow or block";
            return false;
        }

        answer = new RememberedAnswer(texts[0], texts[1].ToLowerInvariant(), Subject(fieldKey, texts[2]), rule);
        return true;
    }

    private static bool TryPick(TomlTable table, [NotNullWhen(true)] out RememberedPick? pick, out string error)
    {
        pick = null;

        var fieldKey = table.TryGet(_customFieldKey, out _) ? _customFieldKey : _fieldKey;

        if (!TryTexts(table, [_agentKey, _nameKey, fieldKey, _itemKey], out var texts, out error))
        {
            return false;
        }

        if (!AgentNames.IsNamed(texts[0]) || texts[1].Length == 0 || texts[2].Length == 0 || !AgentRules.IsItem(texts[3]))
        {
            error = $"{At(table.Line)}: a [[{_pickTable}]] section names an agent, the name it asked for, a field and an item's UUID";
            return false;
        }

        pick = new RememberedPick(texts[0], texts[1], Subject(fieldKey, texts[2]), texts[3].ToLowerInvariant());
        return true;
    }

    /// <summary>
    /// A <c>[[fill]]</c> section an earlier keypaste wrote to remember a login filled on a site, its site encrypted or in the clear:
    /// nothing reads it any more, and it is kept only for the seal over it, until the owner's next write leaves it out.
    /// </summary>
    private static bool TryRetiredFill(TomlTable table, out (string SiteKey, string[] Texts) fill, out string error)
    {
        fill = default;
        var siteKey = table.TryGet(_siteKey, out _) ? _siteKey : _originKey;

        if (!TryTexts(table, [_pairingKey, _pairedKey, siteKey, _itemKey], out var texts, out error))
        {
            return false;
        }

        // As the earlier keypaste read it, so the text the seal covers is the one it sealed.
        texts[3] = texts[3].ToLowerInvariant();
        fill = (siteKey, texts);
        return true;
    }

    /// <summary>A section's quoted words, exactly these keys and no other.</summary>
    private static bool TryTexts(TomlTable table, string[] keys, [NotNullWhen(true)] out string[]? texts, out string error)
    {
        texts = null;

        if (table.Pairs.Count != keys.Length || keys.Any(key => !table.TryGet(key, out var pair) || pair.Value.Kind != TomlValueKind.Text))
        {
            error = $"{At(table.Line)}: [[{table.Name}]] holds {string.Join(", ", keys)}, each a quoted word";
            return false;
        }

        texts = [.. keys.Select(key => table.TryGet(key, out var pair) ? pair.Value.Text : string.Empty)];
        error = string.Empty;
        return true;
    }

    private static string At(int line) => string.Create(CultureInfo.InvariantCulture, $"line {line}");

    private static bool TryOnOff(string word, out bool on)
    {
        on = word == _on;
        return on || word == _off;
    }

    private static string Word(AccessRule rule) => rule switch
    {
        AccessRule.Allow => "allow",
        AccessRule.Block => "block",
        _ => "ask",
    };

    private static bool TryWord(string word, out AccessRule rule)
    {
        (var known, rule) = word switch
        {
            "ask" => (true, AccessRule.Ask),
            "allow" => (true, AccessRule.Allow),
            "block" => (true, AccessRule.Block),
            _ => (false, AccessRule.Ask),
        };

        return known;
    }
}
