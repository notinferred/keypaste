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
    /// <param name="said">Why the rules were ignored or could not be read when the person was asked, or null for a read failure with no reason given.</param>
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
    /// Writes again, sealed and in this keypaste's form, a file whose seal holds and that an earlier keypaste wrote in its own.
    /// The agents that used the vault then are listed as connected in it, seeing no more than they were set up to.
    /// </summary>
    /// <param name="mayWrite">Asked only once there is something to write, and nothing is written unless it says yes.</param>
    /// <param name="agents">Finds those agents; asked only where the vault has no file that says which are connected.</param>
    /// <param name="from">The form it was in, as <see cref="AgentRulesUpgrade"/> numbers them.</param>
    /// <param name="problem">Why it was not written when it needed to be, otherwise empty.</param>
    /// <returns>Whether a conversion was written or recovered and should be recorded in the activity log.</returns>
    bool TryRewriteEarlierForm(Func<bool> mayWrite, Func<IReadOnlyList<EarlierAgent>> agents, out int from, out string problem)
    {
        from = AgentRulesUpgrade.FirstFormat;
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

/// <summary>What the vault checks against its own count of this home's changes.</summary>
/// <param name="Mac">The seal over the count and the rules.</param>
/// <param name="Count">The count written beside the seal, absent from earlier formats.</param>
public sealed record RulesSeal(string Mac, ulong? Count);

/// <summary>What <c>agents.toml</c> says, before its seal is checked.</summary>
/// <param name="Rules">The rules the file says, <see cref="AgentRules.Defaults"/> when there is no file.</param>
/// <param name="Seal">The seal the file carries, or null.</param>
/// <param name="Present">Whether there is a file at all.</param>
/// <param name="Covered">The text the seal covers, as the keypaste that wrote the file rendered it.</param>
public sealed record RulesFileRead(AgentRules Rules, RulesSeal? Seal, bool Present, string Covered)
{
    /// <summary>The form the file is in, this keypaste's or an earlier one's (<see cref="AgentRulesUpgrade"/>).</summary>
    internal int Format { get; init; } = AgentRulesFile.CurrentFormat;

    /// <summary>What a file without a format version says, which <see cref="Rules"/> leaves out; null for any other.</summary>
    internal EarlierRules? Earlier { get; init; }

    /// <summary>The bytes read before conversion, so a move can keep exactly what was read even if the other path changes.</summary>
    internal AgentRulesFile.EarlierFile? Original { get; init; }
}

/// <summary>
/// One vault's agent rules under the keypaste home, <c>agents/&lt;vault&gt;.toml</c>: what agents may do as sentences in the sections
/// <see cref="AccessSentenceSections"/> lists, each agent connected in the vault in its <c>[[agent]]</c>, the field types this computer recorded in
/// <c>[[types]]</c>, and the seal its owner wrote, which <see cref="SealedAgentRules"/> checks; and <c>agents.id</c>, this home's random
/// identity, which the seal covers so a file copied from another home is not valid here.
/// </summary>
/// <remarks>
/// <para>
/// A file that cannot be read or parsed refuses every agent request. Only a confirmed fresh start can replace a damaged file, after keeping a copy.
/// </para>
/// <para>
/// The file carries its own format version, <c>format</c> in <c>[[rules]]</c>. One without it is an earlier keypaste's
/// (<see cref="EarlierRulesFile"/>), and one an earlier release versioned is read as what it says in this form (<see cref="AgentRulesUpgrade"/>).
/// One with any other version is not read, which refuses every agent request: a newer keypaste's, or one of a build that was never released.
/// </para>
/// </remarks>
/// <param name="path">The rules, from <see cref="KeypasteHome.AgentsPath"/>.</param>
/// <param name="homeIdPath">This home's identity, from <see cref="KeypasteHome.HomeIdPath"/>.</param>
public sealed class AgentRulesFile(string path, string homeIdPath)
{
    // How long a change waits for another keypaste's change to the same rules to end.
    private static readonly TimeSpan _lockWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The format version this build writes. It goes up whenever what a sentence covers changes, so a later build reading this number knows
    /// what each yes in the file was given for.
    /// </summary>
    internal const int CurrentFormat = 3;

    /// <summary>The section holding the seal, in every form of the file.</summary>
    internal const string SealTable = "seal";

    private const string _macKey = "mac";
    private const string _countKey = "count";
    private const string _rulesTable = "rules";
    private const string _formatKey = "format";
    private const string _agentTable = "agent";
    private const string _nameKey = "name";
    private const string _connectionKey = "connection";
    private const string _makerKey = "maker";
    private const string _confirmedKey = "confirmed";
    private const string _anyProgramKey = "any_program";
    private const string _yes = "yes";
    private const string _no = "no";
    private const string _typesTable = "types";
    private const string _recordsKey = "records";
    private const string _fullKey = "full";

    // How many field type records one [[types]] section holds, so its line stays within a line's length.
    private const int _recordsPerSection = 28;

    private const int _earlierBytes = 1024 * 1024;

    // One earlier file per agent plus the original, with room for each copy to name its agent in UTF-8.
    internal const int MaximumBytes = (AgentRules.MaximumAgents + 1) * (_earlierBytes + (AccessSentenceSections.EarlierMaximum * AgentNames.MaximumLength * 3));
    internal const int MaximumLines = 2048 + (AccessSentenceSections.Maximum * 2 * AccessSentenceSections.Keys) + (EarlierRulesFile.MaximumFills * 6) + (AgentRules.MaximumRecords / _recordsPerSection * 3);

    private static readonly TomlLimits _limits = TomlLimits.Policy with
    {
        Tables = AgentRules.MaximumAgents + EarlierRulesFile.MaximumRemembered + (AgentRules.MaximumRecords / _recordsPerSection) + EarlierRulesFile.MaximumFills + 3
            + (AccessSentenceSections.Maximum * 8),
        Pairs = AccessSentenceSections.Keys,
        Lines = MaximumLines,
        Bytes = MaximumBytes,
        Items = _recordsPerSection,
        LineLength = 8192,
        StringLength = 8000,
    };

    /// <summary>The file the rules are read from and written to.</summary>
    public string Path { get; } = path ?? throw new ArgumentNullException(nameof(path));

    /// <summary>This home's identity, which every vault's rules in the home share.</summary>
    public string HomeIdPath { get; } = homeIdPath ?? throw new ArgumentNullException(nameof(homeIdPath));

    /// <summary>The next rules, sealed and whole, beside the file until the vault has counted them and they take its place.</summary>
    internal string NextPath => Path + ".next";

    /// <summary>Kept copies are never followed as rules.</summary>
    internal const string AsideDirectoryName = "old";

    // How many earlier rules files are kept for each vault path.
    private const int _keptAside = 3;

    /// <summary>Whether a change left its next rules beside the file, so the change is under way or stopped part-way through.</summary>
    internal bool HasNext => System.IO.Path.Exists(NextPath);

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
    public bool TryReadFile([NotNullWhen(true)] out RulesFileRead? read, out string problem) => TryReadFile(Path, out read, out _, out problem);

    /// <summary>What the next rules beside the file say and the seal they carry.</summary>
    /// <param name="read">What they say, when they could be read.</param>
    /// <returns>False when they cannot be read.</returns>
    internal bool TryReadNext([NotNullWhen(true)] out RulesFileRead? read) => TryReadFile(NextPath, out read, out _, out _);

    /// <summary>The rules files of the home's other vaults, and any next one beside them, each with what changes when it is written; none when they can't be listed.</summary>
    internal IReadOnlyList<FileStamp> Others()
    {
        var own = VaultOf(System.IO.Path.GetFileName(Path));

        try
        {
            var directory = new DirectoryInfo(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
            // Stopping at a fixed number of names can leave two paths using the same ID.
            return own is null || !directory.Exists ? [] :
            [
                .. directory.EnumerateFiles("*.toml*")
                    .Where(file => VaultOf(file.Name) is { } vault && vault != own)
                    .Select(file => Written(file) ?? new FileStamp(file.FullName)),
            ];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>What changes when this file is written, as <see cref="Others"/> gives each, or null when missing.</summary>
    internal FileStamp? Stamp(bool next = false) => Written(new FileInfo(next ? NextPath : Path));

    internal sealed record FileStamp(string Path, long? Length = null, DateTime Modified = default, DateTime Created = default, UnixFileMode Mode = default, string? Target = null)
    {
        internal bool IsCurrent => Written(new FileInfo(Path)) == this;
    }

    private static FileStamp? Written(FileInfo file)
    {
        try
        {
            if (!file.Exists)
            {
                return null;
            }

            // The link names the vault, but the file it opens can change independently.
            var target = (file.Attributes & FileAttributes.ReparsePoint) != 0 ? file.ResolveLinkTarget(returnFinalTarget: true) as FileInfo : null;
            var opened = target ?? file;
            var mode = OperatingSystem.IsWindows() ? 0 : opened.UnixFileMode;
            return new(file.FullName, opened.Length, opened.LastWriteTimeUtc, opened.CreationTimeUtc, mode, target?.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The vault's key a rules file is named by, or null for another file.</summary>
    private static string? VaultOf(string name) =>
        name.Length > VaultIdentity.KeyLength && name[VaultIdentity.KeyLength..] is ".toml" or ".toml.next" && name.Take(VaultIdentity.KeyLength).All(char.IsAsciiHexDigitLower)
            ? name[..VaultIdentity.KeyLength]
            : null;

    /// <summary>What a rules file says and the seal it carries.</summary>
    /// <param name="path">The file.</param>
    /// <param name="read">What it says, when it could be read.</param>
    /// <param name="unopened">Whether a later read could find rules even if the file itself stays unchanged.</param>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>False when it holds what keypaste cannot read.</returns>
    internal static bool TryReadFile(string path, [NotNullWhen(true)] out RulesFileRead? read, out bool unopened, out string problem)
    {
        byte[] bytes;
        unopened = false;

        try
        {
            if (ReadBounded(path) is not { } held)
            {
                read = new RulesFileRead(AgentRules.Defaults, null, Present: false, Canonical(AgentRules.Defaults));
                problem = string.Empty;
                return true;
            }

            bytes = held;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            read = null;
            unopened = true;
            problem = $"{path} could not be read: {ex.Message}";
            return false;
        }

        return TryReadBytes(path, bytes, out read, out problem);
    }

    private static bool TryReadBytes(string path, byte[] bytes, [NotNullWhen(true)] out RulesFileRead? read, out string problem)
    {
        if (!Toml.TryDecode(bytes, _limits, out var text, out var error)
            || !Toml.TryParse(text, _limits, out var document, out error)
            || !TryParse(document, bytes.Length, out var rules, out var seal, out var covered, out var format, out var earlier, out error))
        {
            read = null;
            problem = $"{path}: {error}";
            return false;
        }

        read = new RulesFileRead(rules, seal, Present: true, covered)
        {
            Format = format,
            Earlier = earlier,
            // An empty file also parses as the first form. Only a seal identifies it as one an earlier keypaste left.
            Original = format < CurrentFormat && (seal is not null || format == AgentRulesUpgrade.SecondFormat) ? new EarlierFile(path, format, bytes) : null,
        };
        problem = string.Empty;
        return true;
    }

    /// <summary>A file's bytes, no further than one past the most a rules file may hold, or null when there is none; another program can put anything there, however large, or a pipe.</summary>
    /// <exception cref="IOException">It is not a file, or can't be read.</exception>
    private static byte[]? ReadBounded(string path, int limit = MaximumBytes)
    {
        try
        {
            using var stream = Open(path);

            if (stream is not null)
            {
                var bytes = new byte[(int)Math.Min(stream.Length, limit + 1)];
                var count = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
                return count == bytes.Length ? bytes : bytes[..count];
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // The link itself may still be in place while its target is unavailable.
        }

        return System.IO.Path.Exists(path) && new FileInfo(path).LinkTarget is not null
            ? throw new IOException("the file this link points to cannot be opened")
            : null;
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
    public string? HomeId() => TryReadHomeId(out var id, out _, out _) ? id : null;

    /// <summary>Only an identity whose bytes could be read can be known to be damaged.</summary>
    internal bool TryReadHomeId(out string? id, out bool damaged, out string problem)
    {
        id = null;
        damaged = false;
        problem = string.Empty;
        try
        {
            if (ReadBounded(HomeIdPath, _earlierBytes) is not { } bytes)
            {
                return true;
            }

            using var input = new MemoryStream(bytes);
            using var reader = new StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var text = reader.ReadToEnd().Trim();
            if (bytes.Length > _earlierBytes || !IsHomeId(text))
            {
                damaged = true;
                problem = $"{HomeIdPath} does not hold a keypaste home identity";
                return false;
            }

            id = text;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{HomeIdPath} could not be read: {ex.Message}. Please try again or fix that file first";
            return false;
        }
    }

    /// <summary>A damaged identity can be restored while a repair is underway, even by a program that knows nothing of the lock.</summary>
    internal bool CanReplaceHomeId(out string problem)
    {
        if (!TryReadHomeId(out var id, out var damaged, out problem) && !damaged)
        {
            return false;
        }

        problem = id is null ? string.Empty : "the home identity changed during the repair. Please try again";
        return id is null;
    }

    internal static bool IsHomeId(string id) => id.Length == 32 && id.All(char.IsAsciiHexDigitLower);

    internal static string NewHomeId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>This home's identity, made at random and written beside the file when there is none.</summary>
    /// <param name="id">The identity, when there is one.</param>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>Whether there is one.</returns>
    public bool TryEnsureHomeId([NotNullWhen(true)] out string? id, out string problem)
    {
        if (!TryReadHomeId(out id, out _, out problem) || id is not null)
        {
            return id is not null;
        }

        // Owners of several vaults can start at once in a new home, and every rule is sealed over the one identity they share.
        using var held = Hold(HomeIdPath, _lockWait, out problem);

        if (held is null || !TryReadHomeId(out id, out _, out problem) || id is not null)
        {
            return id is not null;
        }

        var made = NewHomeId();
        if (!TryWriteHomeId(made, out problem))
        {
            return false;
        }

        id = made;
        return true;
    }

    /// <summary>The caller holds the home's lock until its new identity is in place.</summary>
    internal bool TryWriteHomeId(string made, out string problem)
    {
        try
        {
            HomeFiles.Replace(HomeIdPath, Encoding.UTF8.GetBytes(made + "\n"));
            problem = string.Empty;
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

        return Canonical(rules, CurrentFormat, []);
    }

    private static string Canonical(AgentRules rules, int format, IReadOnlyList<AccessSentenceSections.EarlierSuggestion> suggestions) => Render(new TomlWriter(_limits), rules, format, suggestions).ToString();

    /// <summary>Writes the rules in place of what the file holds, in one rename.</summary>
    /// <param name="rules">The rules.</param>
    /// <param name="seal">The seal the owner computed for them, or null to write them unsealed, which no owner then follows.</param>
    /// <param name="problem">Why it was not written, otherwise empty.</param>
    /// <returns>Whether the file holds them.</returns>
    /// <remarks>A file that cannot be read now is left as it is, so a hand edit part-way through is not lost.</remarks>
    public bool TryWrite(AgentRules rules, RulesSeal? seal, out string problem)
    {
        using var staged = Stage(Path, rules, _ => seal, startsOver: false, out _, out problem);
        return staged is not null && TryCommit(staged, Path, out problem);
    }

    /// <summary>A repair of the home's identity leaves the old .next in place until the vault has counted the new one.</summary>
    internal AtomicFile? StageNext(AgentRules rules, Func<string, RulesSeal> seal, bool startsOver, out RulesFileRead? written, out string problem) =>
        Stage(NextPath, rules, seal, startsOver, out written, out problem);

    internal bool TryCommitNext(AtomicFile staged, out string problem) => TryCommit(staged, NextPath, out problem);

    private static bool TryCommit(AtomicFile staged, string path, out string problem)
    {
        try
        {
            staged.Commit();
            problem = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{path} could not be written: {ex.Message}";
            return false;
        }
    }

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

    /// <summary>Keeps a copy before a fresh start. Until the last rename, other paths still depend on the original.</summary>
    internal bool TryKeep(string source, out string problem)
    {
        problem = string.Empty;
        if (Directory.Exists(source))
        {
            problem = $"{source} is a folder, where a file goes. Move it somewhere else, then try again";
            return false;
        }

        try
        {
            byte[]? bytes;
            try
            {
                bytes = ReadBounded(source);
                if (bytes is null)
                {
                    return true;
                }
            }
            catch (IOException ex) when (!OperatingSystem.IsWindows() && source == Path && ex.Message == UnixFileFacts.NotRegular)
            {
                bytes = null;
            }

            var name = source == HomeIdPath ? "agents.id" : source == NextPath ? $"{AsideName}.next.toml" : $"{AsideName}.toml";
            Keep(source, System.IO.Path.Combine(AsideDirectory, name), bytes, original: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{source} could not be kept in {AsideDirectory}: {ex.Message}. Please try again or fix that file first";
            return false;
        }
    }

    /// <summary>Each earlier format keeps its first original permanently, and the last few distinct ones beside it.</summary>
    private void Keep(string source, string path, byte[]? bytes, bool original)
    {
        HomeFiles.CreateFolder(AsideDirectory);
        if (original)
        {
            if (ReadBounded(path) is not { } first)
            {
                using var staged = HomeFiles.Stage(path, bytes);
                staged.CommitWithoutReplacing();
                return;
            }

            if (first.AsSpan().SequenceEqual(bytes))
            {
                return;
            }
        }

        var stem = System.IO.Path.GetFileNameWithoutExtension(path);
        var extension = System.IO.Path.GetExtension(path);
        var previous = Directory.EnumerateFiles(AsideDirectory, $"{stem}-*{extension}")
            .Where(file => DateTime.TryParseExact(System.IO.Path.GetFileNameWithoutExtension(file).AsSpan(stem.Length + 1), "yyyyMMdd'T'HHmmssfff", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            .OrderDescending(StringComparer.Ordinal).ToList();
        if (original && previous.Any(kept => ReadBounded(kept).AsSpan().SequenceEqual(bytes)))
        {
            return;
        }

        var now = TimeProvider.System.GetUtcNow();
        string destination;
        do
        {
            destination = System.IO.Path.Combine(AsideDirectory, string.Create(CultureInfo.InvariantCulture, $"{stem}-{now:yyyyMMdd'T'HHmmssfff}{extension}"));
            now = now.AddMilliseconds(1);
        }
        while (System.IO.Path.Exists(destination));

        if (bytes is null || bytes.Length > _limits.Bytes)
        {
            HomeFiles.KeepLink(source, destination);
        }
        else
        {
            using var staged = HomeFiles.Stage(destination, bytes);
            staged.CommitWithoutReplacing();
        }

        try
        {
            foreach (var file in previous.Skip(_keptAside - 1))
            {
                HomeFiles.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A copy kept longer than needed can go next time.
        }
    }

    private string AsideDirectory => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!, AsideDirectoryName);

    /// <summary>The vault's key the file is named by.</summary>
    internal string VaultKey => KeyOf(Path) ?? AsideName;

    /// <summary>The key of the vault a rules file of the home is named by, or null for a file named by none.</summary>
    internal static string? KeyOf(string path) => VaultOf(System.IO.Path.GetFileName(path));

    /// <summary>A file as an earlier keypaste left it, before its settings are taken into this form.</summary>
    internal sealed record EarlierFile(string Path, int Format, byte[] Bytes);

    /// <summary>Keeps the originals, even when a move or a fresh start comes first.</summary>
    /// <param name="files">The earlier files the new one takes the place of.</param>
    /// <param name="problem">Why one could not be kept, otherwise empty.</param>
    /// <returns>Whether all the copies are there.</returns>
    internal bool TryKeepEarlier(IReadOnlyList<EarlierFile> files, out string problem)
    {
        foreach (var file in files)
        {
            var kept = EarlierPath(file.Format, KeyOf(file.Path));
            try
            {
                Keep(file.Path, kept, file.Bytes, original: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = $"{file.Path} could not be kept in {AsideDirectory}: {ex.Message}";
                return false;
            }
        }

        problem = string.Empty;
        return true;
    }

    /// <summary>Where the file an earlier keypaste wrote is kept, named by the release that wrote the next form.</summary>
    /// <param name="format">The form the file is in.</param>
    /// <param name="key">The key of its path, or null for this vault's file.</param>
    internal string EarlierPath(int format, string? key = null) =>
        System.IO.Path.Combine(AsideDirectory, $"{key ?? AsideName}.before-{(format == AgentRulesUpgrade.FirstFormat ? "1.1.0" : "1.2.0")}.toml");

    private string AsideName => System.IO.Path.GetFileNameWithoutExtension(Path);

    private AtomicFile? Stage(string path, AgentRules rules, Func<string, RulesSeal?> seal, bool startsOver, out RulesFileRead? written, out string problem)
    {
        ArgumentNullException.ThrowIfNull(rules);
        written = null;

        if (!startsOver && File.Exists(Path) && !TryReadFile(out _, out problem))
        {
            problem = $"{problem}; keypaste left it as it is";
            return null;
        }

        if (rules.Agents.FirstOrDefault(agent => !CanWrite(agent.Name)) is { } unwritable)
        {
            problem = $"an agent's name cannot be written: {unwritable.Name}";
            return null;
        }

        if (rules.Sentences.Count > AccessSentenceSections.Maximum)
        {
            problem = $"keypaste keeps at most {AccessSentenceSections.Maximum} settings about agents in one vault; remove one first";
            return null;
        }

        var prepared = Prepare(path, rules, seal, out problem);
        while (prepared is null && path == NextPath && rules.WithFewerObservations() is { } full)
        {
            rules = full;
            prepared = Prepare(path, rules, seal, out problem);
        }

        if (prepared is null)
        {
            return null;
        }

        try
        {
            HomeFiles.CreateFolder(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
            written = prepared.Read;
            return HomeFiles.Stage(path, prepared.Bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{path} could not be written: {ex.Message}";
            return null;
        }
    }

    private sealed record Prepared(byte[] Bytes, RulesFileRead Read);

    /// <summary>Checks the complete file under the reader's limits before the vault can count it.</summary>
    private static Prepared? Prepare(string path, AgentRules rules, Func<string, RulesSeal?> seal, out string problem)
    {
        try
        {
            var header = new TomlWriter(_limits)
                .Comment(" What every AI agent gets on this computer. keypaste writes this file and seals it with a key the vault holds;")
                .Comment(" a change made anywhere else is ignored, and every value is asked about, until you start the rules over in keypaste.");
            var covered = Canonical(rules);
            var end = new TomlWriter(_limits);
            if (seal(covered) is { } signed)
            {
                if (signed.Count is not { } count || count is 0 or ulong.MaxValue)
                {
                    problem = "a seal must include the vault's count of agent rule changes";
                    return null;
                }

                // The vault counts beyond the range of a number in this file's TOML.
                end.BlankLine().Table(SealTable).Text(_macKey, signed.Mac).Text(_countKey, count.ToString(CultureInfo.InvariantCulture));
            }

            var start = header.ToString();
            var finish = end.ToString();
            var length = Encoding.UTF8.GetByteCount(start) + Encoding.UTF8.GetByteCount(covered) + Encoding.UTF8.GetByteCount(finish);
            if (length > _limits.Bytes)
            {
                problem = string.Create(CultureInfo.InvariantCulture, $"these agent rules exceed the file's limit of {_limits.Bytes / 1024} KiB");
                return null;
            }

            var bytes = new byte[length];
            var offset = Encoding.UTF8.GetBytes(start, bytes);
            offset += Encoding.UTF8.GetBytes(covered, bytes.AsSpan(offset));
            Encoding.UTF8.GetBytes(finish, bytes.AsSpan(offset));
            if (!TryReadBytes(path, bytes, out var read, out problem))
            {
                return null;
            }

            if (!string.Equals(covered, read.Covered, StringComparison.Ordinal))
            {
                problem = "these agent rules cannot be read back as written";
                return null;
            }

            return new Prepared(bytes, read);
        }
        catch (ArgumentException failure)
        {
            problem = $"these agent rules could not be written: {failure.Message}";
            return null;
        }
    }

    /// <summary>The rules' sections.</summary>
    /// <param name="writer">Where they go.</param>
    /// <param name="rules">The rules.</param>
    /// <param name="format">The form, an earlier one only for the text its seal covers.</param>
    /// <param name="suggestions">What only an earlier form says.</param>
    private static TomlWriter Render(TomlWriter writer, AgentRules rules, int format, IReadOnlyList<AccessSentenceSections.EarlierSuggestion> suggestions)
    {
        writer.Table(_rulesTable).Number(_formatKey, format);

        foreach (var agent in rules.Agents)
        {
            writer.BlankLine().Table(_agentTable).Text(_nameKey, agent.Name);

            if (agent.Connection is { } connection)
            {
                writer.Text(_connectionKey, connection);
            }

            if (agent.Maker is { } maker)
            {
                writer.Text(_makerKey, maker);
            }

            if (agent.Confirmed != AgentConfirmation.NotAsked)
            {
                writer.Text(_confirmedKey, agent.IsConfirmed ? _yes : _no);
            }

            if (agent.IsAnyProgram)
            {
                writer.Text(_anyProgramKey, _yes);
            }
        }

        var records = rules.Records.OrderBy(record => record.Key, StringComparer.Ordinal).Select(record => $"{record.Key}={FieldTypes.Token(record.Value)}").ToList();

        for (var at = 0; at < records.Count || (at == 0 && rules.RecordsFull); at += _recordsPerSection)
        {
            writer.BlankLine().Table(_typesTable);

            if (at == 0 && rules.RecordsFull)
            {
                writer.Text(_fullKey, _yes);
            }

            if (at < records.Count)
            {
                writer.Strings(_recordsKey, records.GetRange(at, Math.Min(_recordsPerSection, records.Count - at)));
            }
        }

        AccessSentenceSections.Write(writer, rules.Sentences, suggestions);
        return writer;
    }

    private static bool CanWrite(string value) => new TomlWriter(_limits).CanWrite(_nameKey, value);

    private static bool TryParse(TomlDocument document, int bytes, [NotNullWhen(true)] out AgentRules? rules, out RulesSeal? seal, out string covered, out int format, out EarlierRules? earlier, out string error)
    {
        rules = null;
        covered = string.Empty;
        format = CurrentFormat;
        earlier = null;

        seal = null;
        if (!TryFormat(document, out format, out error) || !TrySeal(document, format, out seal, out error))
        {
            return false;
        }

        if (format < CurrentFormat && bytes > _earlierBytes)
        {
            error = $"these agent rules exceed the earlier file's limit of {_earlierBytes / 1024} KiB";
            return false;
        }

        if (format != AgentRulesUpgrade.FirstFormat)
        {
            if (!TryVersioned(document, format, out rules, out var suggestions, out error))
            {
                return false;
            }

            covered = Canonical(rules, format, suggestions);
            rules = format == AgentRulesUpgrade.SecondFormat ? AgentRulesUpgrade.FromSecond(rules) : rules;
            return true;
        }

        if (!EarlierRulesFile.TryParse(document, _limits, out earlier, out covered, out error))
        {
            return false;
        }

        if (earlier.Agents.Count > AgentRules.MaximumAgents)
        {
            error = $"keypaste reads at most {AgentRules.MaximumAgents} [[{_agentTable}]] sections";
            return false;
        }

        rules = AgentRules.Defaults with { Agents = [.. earlier.Agents.Select(agent => new KnownAgent(agent.Agent))] };
        return true;
    }

    private static bool TrySeal(TomlDocument document, int format, out RulesSeal? seal, out string error)
    {
        seal = null;
        error = string.Empty;

        foreach (var table in document.Tables.Where(table => table.Name == SealTable))
        {
            if (seal is not null)
            {
                error = $"{At(table.Line)}: only one [[{SealTable}]] section is read";
                return false;
            }

            if (format != CurrentFormat && table.Pairs is [{ Key: _macKey, Value: { Kind: TomlValueKind.Text, Text: var earlier } }])
            {
                seal = new RulesSeal(earlier, null);
            }
            else if (format == CurrentFormat && table.Pairs.Count == 2
                && table.TryGet(_macKey, out var mac) && mac.Value.Kind == TomlValueKind.Text
                && table.TryGet(_countKey, out var number) && number.Value.Kind == TomlValueKind.Text
                && ulong.TryParse(number.Value.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                && count is > 0 and < ulong.MaxValue && number.Value.Text == count.ToString(CultureInfo.InvariantCulture))
            {
                seal = new RulesSeal(mac.Value.Text, count);
            }
            else
            {
                var fields = format == CurrentFormat ? "a mac and a count" : "one mac";
                error = $"{At(table.Line)}: [[{SealTable}]] holds {fields}";
                return false;
            }
        }

        return true;
    }

    /// <summary>The form the file is in; false with a reason for one this keypaste doesn't read.</summary>
    private static bool TryFormat(TomlDocument document, out int format, out string error)
    {
        format = AgentRulesUpgrade.FirstFormat;
        error = string.Empty;

        foreach (var pair in document.Tables.Where(table => table.Name == _rulesTable).SelectMany(table => table.Pairs).Where(pair => pair.Key == _formatKey))
        {
            format = pair.Value.Number;
            error = pair.Value switch
            {
                { Kind: TomlValueKind.Number, Number: CurrentFormat or AgentRulesUpgrade.SecondFormat } => string.Empty,
                { Kind: TomlValueKind.Number, Number: > CurrentFormat } => $"{At(pair.Line)}: a newer keypaste wrote this file; update keypaste to read it",
                { Kind: TomlValueKind.Number, Number: > 0 } => $"{At(pair.Line)}: a test version of keypaste wrote these rules, and no released version reads them",
                _ => $"{At(pair.Line)}: {_formatKey} is a whole number",
            };

            if (error.Length > 0)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryVersioned(TomlDocument document, int format, [NotNullWhen(true)] out AgentRules? rules, out IReadOnlyList<AccessSentenceSections.EarlierSuggestion> suggestions, out string error)
    {
        rules = null;
        suggestions = [];
        List<KnownAgent> agents = [];
        Dictionary<string, FieldType> records = new(StringComparer.Ordinal);
        var recordsFull = false;
        AccessSentenceSections sections = new(format);
        var sawRules = false;

        foreach (var table in document.Tables)
        {
            switch (table.Name)
            {
                case SealTable:
                    break;
                case _rulesTable when sawRules:
                    error = $"{At(table.Line)}: only one [[{_rulesTable}]] section is read";
                    return false;
                case _rulesTable:
                    sawRules = true;

                    if (table.Pairs.FirstOrDefault(pair => pair.Key != _formatKey) is { } other)
                    {
                        error = $"{At(other.Line)}: {other.Key} is not a key keypaste reads in [[{_rulesTable}]]";
                        return false;
                    }

                    break;
                case _agentTable:
                    if (!TryAgent(table, format, out var agent, out error))
                    {
                        return false;
                    }

                    agents.Add(agent);
                    break;
                case _typesTable:
                    if (!TryTypes(table, records, ref recordsFull, out error))
                    {
                        return false;
                    }

                    break;
                case var name when AccessSentenceSections.Has(name, format):
                    if (!sections.TryAdd(table))
                    {
                        error = $"{At(table.Line)}: this [[{table.Name}]] section holds something keypaste can't read";
                        return false;
                    }

                    break;
                default:
                    error = $"{At(table.Line)}: [[{table.Name}]] is not a section keypaste reads here";
                    return false;
            }
        }

        if (agents.Count > AgentRules.MaximumAgents || agents.Select(agent => agent.Name).Distinct(StringComparer.Ordinal).Count() != agents.Count)
        {
            error = $"keypaste reads at most {AgentRules.MaximumAgents} [[{_agentTable}]] sections, each naming another agent";
            return false;
        }

        if (records.Count > AgentRules.MaximumRecords)
        {
            error = $"keypaste reads at most {AgentRules.MaximumRecords} field type records";
            return false;
        }

        if (sections.Read() is not { } sentences)
        {
            error = "its sections on what agents may do don't go together";
            return false;
        }

        suggestions = sections.Suggestions;
        rules = (AgentRules.Defaults with { Agents = agents, Sentences = sentences }).Read(records, recordsFull);
        error = string.Empty;
        return true;
    }

    /// <summary>A <c>[[types]]</c> section: field type records, each <c>key=type</c>, and whether some could not be kept.</summary>
    private static bool TryTypes(TomlTable table, Dictionary<string, FieldType> records, ref bool full, out string error)
    {
        foreach (var pair in table.Pairs)
        {
            switch (pair.Key, pair.Value.Kind)
            {
                case (_fullKey, TomlValueKind.Text) when pair.Value.Text == _yes:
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

    private static bool TryAgent(TomlTable table, int format, [NotNullWhen(true)] out KnownAgent? agent, out string error)
    {
        agent = null;

        if (!TryName(table, out var name, out error))
        {
            return false;
        }

        if (table.Pairs.FirstOrDefault(pair => pair.Key != _nameKey && !IsRead(pair)) is { } other)
        {
            error = $"{At(other.Line)}: {other.Key} is not a key keypaste reads in [[{_agentTable}]]";
            return false;
        }

        agent = new KnownAgent(name)
        {
            Connection = TextOf(_connectionKey),
            Maker = TextOf(_makerKey),
            Confirmed = TextOf(_confirmedKey) switch { _yes => AgentConfirmation.Yes, _no => AgentConfirmation.No, _ => AgentConfirmation.NotAsked },
            IsAnyProgram = TextOf(_anyProgramKey) is not null,
        };
        return true;

        string? TextOf(string key) => table.TryGet(key, out var pair) ? pair.Value.Text : null;

        bool IsRead(TomlPair pair) => pair.Value.Kind == TomlValueKind.Text && pair.Key switch
        {
            _connectionKey => true,
            _makerKey => format == CurrentFormat && pair.Value.Text.Length > 0,
            _confirmedKey => format == CurrentFormat && pair.Value.Text is _yes or _no,
            _anyProgramKey => format == CurrentFormat && pair.Value.Text == _yes,
            _ => false,
        };
    }

    /// <summary>The agent an <c>[[agent]]</c> section names, in every form of the file.</summary>
    internal static bool TryName(TomlTable table, [NotNullWhen(true)] out string? name, out string error)
    {
        name = table.TryGet(_nameKey, out var pair) && pair.Value.Kind == TomlValueKind.Text && AgentNames.IsNamed(pair.Value.Text) ? pair.Value.Text : null;
        error = name is null ? $"{At(table.Line)}: an [[{_agentTable}]] section needs a name, its bridge's --client-label" : string.Empty;
        return name is not null;
    }

    internal static string At(int line) => string.Create(CultureInfo.InvariantCulture, $"line {line}");
}
