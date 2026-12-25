using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Keypaste.Core.Agents;
using Keypaste.Core.Home;

namespace Keypaste.Core.Projects;

/// <summary>One folder this computer allowed to use a project.</summary>
/// <param name="Folder">The folder, in canonical form.</param>
/// <param name="ProjectId">The project ID its <c>.env.keypaste</c> named when the person allowed it.</param>
/// <param name="VerifiedCopy">The folder's file as last verified on this computer, its seal line left out, or empty.</param>
/// <param name="VerifiedAt">When that copy was verified.</param>
public sealed record FolderAllowance(string Folder, string ProjectId, string VerifiedCopy, DateTimeOffset VerifiedAt)
{
    /// <summary>Whether the shell hook may ask for this link. Each terminal still needs approval.</summary>
    public bool AutomaticLoading { get; init; } = true;

    /// <summary>Whether keypaste keeps a <c>.env</c> up to date in this folder. No folder has one yet.</summary>
    public bool KeepsFile { get; init; }

    /// <summary>
    /// Whether the shell hook loads this folder's stage. Never where a <c>.env</c> is kept: the app reads that file, and the values a
    /// terminal loaded earlier would win over it.
    /// </summary>
    public bool LoadsInTerminal => AutomaticLoading && !KeepsFile;
}

/// <summary>
/// One Yes to the person's own runs, kept until they remove it: runs of one stage of one project, in one folder, from one app. It
/// names no value and no variable.
/// </summary>
/// <param name="Folder">The folder, in canonical form: the one holding the run's <c>.env.keypaste</c>, or the one a run naming its project started in.</param>
/// <param name="ProjectId">The project, by the ID its record had when the person answered, or empty for one with none yet, which no Yes covers; the one place the Yes names a project.</param>
/// <param name="Stage">The stage, so a Yes to dev is none to prod.</param>
/// <param name="App">The app the run came from, as <c>OwnRun</c> reads it.</param>
public sealed record RunAllowance(string Folder, string ProjectId, string Stage, string App)
{
    /// <summary>The stage's ID, or empty for one with none yet, so a stage made later under the name is another.</summary>
    public string StageId { get; init; } = string.Empty;
}

/// <summary>
/// The one Yes per folder: which folders this computer allowed to use which project, each with the copy of its file last verified
/// here, in a file under the keypaste home sealed with the vault's key and bound to this home as agent rules are (THREATS.md T-15).
/// </summary>
/// <remarks>
/// <para>
/// A sealed <c>.env.keypaste</c> proves who wrote it, not where it is: copied into another folder it still verifies. So a folder
/// uses its project only once the person said Yes to that folder on this computer, and a folder moved, renamed or copied asks again.
/// The Yes releases nothing by itself; every run and the hook still ask as their rules say.
/// </para>
/// <para>
/// A Yes to the person's own runs (<see cref="RunAllowance"/>) is kept beside them, under the same seal and the same count, so it too
/// stops working when the file is edited, copied to another computer or put back, and goes when its folder's link does.
/// </para>
/// <para>
/// Any program the person runs can write the file, so it counts only while its seal holds: an HMAC-SHA256 under the vault's key over
/// this home's identity, the vault's count of this home's changes to it, and every folder. A file edited outside keypaste, copied
/// from another computer, or put back from before the latest change reads as no Yes at all. Keeping a newer verified copy reseals
/// without counting, since a copy only decides what a change is shown against.
/// </para>
/// </remarks>
/// <param name="path">This vault's file in this home, from <see cref="KeypasteHome.FoldersPath"/>.</param>
/// <param name="home">This home's identity, kept beside the agent rules.</param>
/// <param name="vault">The unlocked vault, or null while it is locked.</param>
/// <param name="save">Saves an edit to that vault: under the app's claim, or by the command holding it open.</param>
/// <param name="notKept">Told when a change somebody asked for was not kept, never of a newer verified copy keypaste keeps by itself, or null.</param>
public sealed class FolderAllowances(string path, AgentRulesFile home, Func<Vault?> vault, Func<Func<Vault, bool>, AgentSave> save, Action? notKept = null)
{
    /// <summary>What a person is told while the file's allows are ignored.</summary>
    public const string IgnoredText = "keypaste can’t verify this computer’s folder permissions. Allow each folder again and check automatic loading.";

    /// <summary>The largest file read; a larger one counts as no Yes.</summary>
    internal const int MaximumBytes = 16 * 1024 * 1024;

    /// <summary>The field of each home's own record in the vault's keys that counts this home's changes.</summary>
    internal const string CountField = "count";

    // Older readers must reject the file when a link carries a choice they cannot enforce.
    private const int _automatic = 1;
    private const int _perFolder = 2;
    private const int _ownRuns = 3;
    private static readonly JsonDocumentOptions _strict = new() { AllowDuplicateProperties = false };

    // A switch change and the owner's update of a verified copy can use different instances for the same open vault.
    private static readonly ConditionalWeakTable<Vault, Lock> _writes = new();

    private readonly string _path = path ?? throw new ArgumentNullException(nameof(path));
    private readonly AgentRulesFile _home = home ?? throw new ArgumentNullException(nameof(home));
    private readonly Func<Vault?> _vault = vault ?? throw new ArgumentNullException(nameof(vault));
    private readonly Func<Func<Vault, bool>, AgentSave> _save = save ?? throw new ArgumentNullException(nameof(save));

    /// <summary>The allows of one vault in one home.</summary>
    /// <param name="keypasteHome">The <c>KEYPASTE_HOME</c> override, or null.</param>
    /// <param name="identity">The vault's identity.</param>
    /// <param name="vault">The unlocked vault, or null while it is locked.</param>
    /// <param name="save">Saves an edit to that vault.</param>
    /// <param name="notKept">Told when a change somebody asked for was not kept, or null.</param>
    /// <returns>The allows.</returns>
    public static FolderAllowances For(string? keypasteHome, VaultIdentity identity, Func<Vault?> vault, Func<Func<Vault, bool>, AgentSave> save, Action? notKept = null) =>
        new(KeypasteHome.FoldersPath(keypasteHome, identity), AgentRulesFile.For(keypasteHome, identity), vault, save, notKept);

    /// <summary>The file this vault's allows live in.</summary>
    public string Path => _path;

    /// <summary>Why the file's allows are ignored, or null while they hold or there are none.</summary>
    public string? Ignored { get; private set; }

    /// <summary>Every allowed folder, while the file's seal holds; none otherwise.</summary>
    /// <returns>The folders.</returns>
    public IReadOnlyList<FolderAllowance> All() => TryReadSealed(out var read, out _) ? read.Holds.Folders : [];

    /// <summary>Every Yes to the person's own runs, while the file's seal holds; none otherwise.</summary>
    /// <returns>The Yeses.</returns>
    public IReadOnlyList<RunAllowance> Runs() => TryReadSealed(out var read, out _) ? read.Holds.Runs : [];

    /// <summary>Whether the person chose to be asked at every run, so no Yes is kept or used; false until they choose it.</summary>
    /// <returns>The choice, and false while the file cannot be verified, when it holds no Yes either.</returns>
    public bool AsksEveryRun() => TryReadSealed(out var read, out _) && read.Holds.AsksEveryRun;

    /// <summary>Whether a Yes the person gave covers a run.</summary>
    /// <param name="run">The run's folder, project, stage and app, the folder in any spelling.</param>
    /// <returns>True only for a sealed Yes naming all four, while the person has not chosen to be asked at every run.</returns>
    public bool AllowsRun(RunAllowance run)
    {
        ArgumentNullException.ThrowIfNull(run);

        return TryReadSealed(out var read, out _) && !read.Holds.AsksEveryRun && read.Holds.Runs.Any(held => Covers(held, run));
    }

    /// <summary>Keeps the person's Yes to runs like this one.</summary>
    /// <param name="run">The run's folder, project, stage and app.</param>
    /// <param name="problem">Why it was not kept, otherwise empty.</param>
    /// <returns>Whether it is kept.</returns>
    public bool TryAllowRun(RunAllowance run, out string problem)
    {
        ArgumentNullException.ThrowIfNull(run);

        var kept = run with { Folder = PathIdentity.Canonical(run.Folder) };
        return TryChange(
            (holds, _) => holds.AsksEveryRun ? null
                : holds.Runs.Any(held => Covers(held, kept)) ? holds
                : holds with { Runs = [.. holds.Runs, kept] },
            counts: true,
            out problem);
    }

    /// <summary>Removes Yeses to the person's own runs, so those runs ask again.</summary>
    /// <param name="chosen">Which.</param>
    /// <param name="problem">Why they were not removed, otherwise empty.</param>
    /// <returns>Whether none of them is left.</returns>
    public bool TryForgetRuns(Func<RunAllowance, bool> chosen, out string problem)
    {
        ArgumentNullException.ThrowIfNull(chosen);

        return TryChange(
            (holds, _) => holds.Runs.Any(chosen) ? holds with { Runs = [.. holds.Runs.Where(held => !chosen(held))] } : holds,
            counts: true,
            out problem);
    }

    /// <summary>Chooses whether every run asks. Choosing it forgets each Yes, so turning it off again brings none back.</summary>
    /// <param name="always">Whether to ask at every run.</param>
    /// <param name="problem">Why the choice was not kept, otherwise empty.</param>
    /// <returns>Whether the choice holds.</returns>
    public bool TrySetAsksEveryRun(bool always, out string problem) =>
        TryChange(
            (holds, _) => holds.AsksEveryRun == always ? holds : holds with { AsksEveryRun = always, Runs = always ? [] : holds.Runs },
            counts: true,
            out problem);

    private bool Covers(RunAllowance held, RunAllowance run) =>
        string.Equals(held.Folder, PathIdentity.Canonical(run.Folder), PathIdentity.Comparison)
        && IsOne(held.ProjectId, run.ProjectId)
        && string.Equals(held.Stage, run.Stage, StringComparison.Ordinal)
        && IsOne(held.StageId, run.StageId)
        && string.Equals(held.App, run.App, StringComparison.Ordinal);

    /// <summary>The folder's allow, while the file's seal holds.</summary>
    /// <param name="folder">The folder holding the <c>.env.keypaste</c>.</param>
    /// <returns>The allow, or null.</returns>
    public FolderAllowance? Of(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        var canonical = PathIdentity.Canonical(folder);
        return All().FirstOrDefault(allow => string.Equals(allow.Folder, canonical, PathIdentity.Comparison));
    }

    /// <summary>Whether the person allowed this folder to use the project an ID names, another record's ID of the same project included.</summary>
    /// <param name="folder">The folder holding the <c>.env.keypaste</c>.</param>
    /// <param name="projectId">The project ID the verified file names.</param>
    /// <returns>True only for a sealed allow naming that project.</returns>
    public bool Allows(string folder, string projectId) => ForProject(folder, projectId) is not null;

    /// <summary>The authenticated choice for this folder and project, including the project's other IDs.</summary>
    /// <param name="folder">The folder holding the file.</param>
    /// <param name="projectId">The project ID the file names.</param>
    /// <returns>The matching allow or null.</returns>
    public FolderAllowance? ForProject(string folder, string projectId)
    {
        ArgumentNullException.ThrowIfNull(projectId);

        return Of(folder) is { } allow && SameProject(allow.ProjectId, projectId) ? allow : null;
    }

    // A new folder can ask for its first Yes. A lost or invalid file cannot tell us which links had automatic loading off.
    internal bool MayAskHook(string folder, string projectId, out FolderAllowance? link)
    {
        link = null;

        if (!TryReadSealed(out var read, out var intact))
        {
            return intact;
        }

        var canonical = PathIdentity.Canonical(folder);
        foreach (var allow in read.Holds.Folders)
        {
            if (string.Equals(allow.Folder, canonical, PathIdentity.Comparison) && SameProject(allow.ProjectId, projectId))
            {
                if (!allow.LoadsInTerminal)
                {
                    return false;
                }

                link = allow;
            }
        }

        return true;
    }

    /// <summary>Another folder this computer allowed for the project, which a copied file's prompt names; null when none.</summary>
    /// <param name="folder">The folder asking.</param>
    /// <param name="projectId">The project ID its file names.</param>
    /// <returns>The other folder.</returns>
    public string? AllowedElsewhere(string folder, string projectId)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(projectId);

        var canonical = PathIdentity.Canonical(folder);
        return All().FirstOrDefault(allow => !string.Equals(allow.Folder, canonical, PathIdentity.Comparison) && SameProject(allow.ProjectId, projectId))?.Folder;
    }

    /// <summary>Records the person's Yes for a folder, with the file they allowed as its verified copy.</summary>
    /// <param name="folder">The folder holding the <c>.env.keypaste</c>.</param>
    /// <param name="projectId">The project ID its verified file names.</param>
    /// <param name="verifiedCopy">The verified file's text, from <see cref="VerifiedEnvFile.ShownText"/>.</param>
    /// <param name="verifiedAt">When it was verified.</param>
    /// <param name="problem">Why it was not recorded, otherwise empty.</param>
    /// <param name="automaticLoading">The initial choice when creating a new link only. Omit when renewing a link to keep its choice.</param>
    /// <returns>Whether it was recorded.</returns>
    public bool TryAllow(string folder, string projectId, string verifiedCopy, DateTimeOffset verifiedAt, out string problem, bool? automaticLoading = null)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(projectId);
        ArgumentNullException.ThrowIfNull(verifiedCopy);

        var canonical = PathIdentity.Canonical(folder);
        return TryChange(
            (holds, intact) =>
            {
                var folders = holds.Folders;
                var previous = folders.FirstOrDefault(allow => string.Equals(allow.Folder, canonical, PathIdentity.Comparison));
                if (automaticLoading.HasValue && (previous is not null || !intact))
                {
                    return null;
                }

                var automatic = previous is not null && SameProject(previous.ProjectId, projectId)
                    ? previous.AutomaticLoading : automaticLoading ?? intact;
                var next = new FolderAllowance(canonical, projectId, verifiedCopy, verifiedAt) { AutomaticLoading = automatic };

                // A folder turned to another project drops its Yeses, so linking it back asks its runs again.
                return holds with
                {
                    Folders = [.. folders.Where(allow => allow != previous), next],
                    Runs = previous is null || SameProject(previous.ProjectId, projectId) ? holds.Runs : [.. holds.Runs.Where(run => !IsUnder(run, previous))],
                };
            },
            counts: true,
            out problem);
    }

    /// <summary>Changes what the hook may ask for without granting a folder or terminal permission.</summary>
    /// <param name="folder">The folder the person chose.</param>
    /// <param name="projectId">The project that folder was shown for.</param>
    /// <param name="enabled">Whether to let the hook ask to load the folder.</param>
    /// <param name="problem">Why the choice was not saved, otherwise empty.</param>
    /// <returns>Whether the chosen setting holds on this computer.</returns>
    public bool TrySetAutomaticLoading(string folder, string projectId, bool enabled, out string problem)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(projectId);

        var canonical = PathIdentity.Canonical(folder);
        return TryChange(
            (holds, _) =>
            {
                var folders = holds.Folders;
                var held = folders.FirstOrDefault(allow => string.Equals(allow.Folder, canonical, PathIdentity.Comparison));

                if (held is null || !SameProject(held.ProjectId, projectId))
                {
                    return null;
                }

                return held.AutomaticLoading == enabled ? holds
                    : holds with { Folders = [.. folders.Select(allow => allow == held ? allow with { AutomaticLoading = enabled } : allow)] };
            },
            counts: true,
            out problem);
    }

    /// <summary>Keeps a newer verified copy of an allowed folder's file, so a later change is shown against it.</summary>
    /// <param name="folder">The allowed folder.</param>
    /// <param name="verifiedCopy">The verified file's text.</param>
    /// <param name="verifiedAt">When it was verified.</param>
    /// <param name="problem">Why it was not kept, otherwise empty.</param>
    /// <returns>Whether the folder is allowed and its copy is kept.</returns>
    public bool TryKeepCopy(string folder, string verifiedCopy, DateTimeOffset verifiedAt, out string problem)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(verifiedCopy);

        var canonical = PathIdentity.Canonical(folder);

        return TryChange(
            (holds, _) =>
            {
                var folders = holds.Folders;
                var held = folders.FirstOrDefault(allow => string.Equals(allow.Folder, canonical, PathIdentity.Comparison));

                if (held is null)
                {
                    return null;
                }

                return string.Equals(held.VerifiedCopy, verifiedCopy, StringComparison.Ordinal) ? holds
                    : holds with { Folders = [.. folders.Select(allow => allow == held ? allow with { VerifiedCopy = verifiedCopy, VerifiedAt = verifiedAt } : allow)] };
            },
            counts: false,
            out problem);
    }

    /// <summary>Removes a folder's allow, so it asks again.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="problem">Why it was not removed, otherwise empty.</param>
    /// <returns>Whether the file no longer allows it.</returns>
    public bool TryRemove(string folder, out string problem)
    {
        ArgumentNullException.ThrowIfNull(folder);

        var canonical = PathIdentity.Canonical(folder);
        return TryChange(
            (holds, intact) => intact ? Without(holds, allow => string.Equals(allow.Folder, canonical, PathIdentity.Comparison)) : null,
            counts: true,
            out problem);
    }

    /// <summary>Removes the stored link shown to the person, even if its old path now leads somewhere else.</summary>
    /// <param name="selected">The link from the authenticated list.</param>
    /// <param name="problem">Why it was not removed, otherwise empty.</param>
    /// <returns>Whether the selected link was removed.</returns>
    public bool TryRemove(FolderAllowance selected, out string problem)
    {
        ArgumentNullException.ThrowIfNull(selected);

        bool Matches(FolderAllowance link) => string.Equals(link.Folder, selected.Folder, PathIdentity.Comparison)
            && string.Equals(link.ProjectId, selected.ProjectId, StringComparison.Ordinal);

        return TryChange(
            (holds, intact) => intact && holds.Folders.Any(Matches) ? Without(holds, Matches) : null,
            counts: true,
            out problem);
    }

    /// <summary>What the file holds without some links and the Yeses to runs under them.</summary>
    private Held Without(Held holds, Func<FolderAllowance, bool> gone) =>
        holds with
        {
            Folders = [.. holds.Folders.Where(link => !gone(link))],
            Runs = [.. holds.Runs.Where(run => !holds.Folders.Any(link => gone(link) && IsUnder(run, link)))],
        };

    private bool IsUnder(RunAllowance run, FolderAllowance link) =>
        string.Equals(run.Folder, link.Folder, PathIdentity.Comparison) && SameProject(link.ProjectId, run.ProjectId);

    // Unlike a link, which follows a file's older ID, a Yes ends with the ID it was given under.
    private bool IsOne(string held, string now) =>
        string.Equals(held, now, StringComparison.Ordinal) || (_vault() is { } open && ProjectRecords.AreOne(open, held, now));

    private bool SameProject(string allowed, string named) =>
        string.Equals(allowed, named, StringComparison.Ordinal)
        || (_vault() is { } open && ProjectRecords.FindById(open, allowed) is { } left && ProjectRecords.FindById(open, named) is { } right
            && string.Equals(left.Id, right.Id, StringComparison.Ordinal));

    private bool TryChange(Func<Held, bool, Held?> change, bool counts, out string problem)
    {
        if (TryWrite(change, counts, out problem))
        {
            return true;
        }

        if (counts)
        {
            notKept?.Invoke();
        }

        return false;
    }

    private bool TryWrite(Func<Held, bool, Held?> change, bool counts, out string problem)
    {
        if (_vault() is not { } open)
        {
            problem = "the vault is locked";
            return false;
        }

        lock (_writes.GetOrCreateValue(open))
        {
            var current = TryReadSealed(out var read, out var intact) ? read.Holds : Held.Nothing;
            var holds = change(current, intact);

            if (holds is null)
            {
                problem = "the folder permission changed. Check the folder and try again";
                return false;
            }

            if (ReferenceEquals(current, holds))
            {
                problem = string.Empty;
                return true;
            }

            return TrySave(holds, counts ? null : read?.Count, out problem);
        }
    }

    private bool TrySave(Held holds, ulong? keptCount, out string problem)
    {
        if (!TryKey(out var key, out problem) || !_home.TryEnsureHomeId(out var home, out problem))
        {
            return false;
        }

        if (Count(_vault(), home) is not { } count || count == ulong.MaxValue || (keptCount.HasValue && keptCount != count))
        {
            problem = "the vault's count of folder allows cannot be read";
            return false;
        }

        // Only keeping a newer verified copy can reuse a count.
        var next = keptCount ?? count + 1;

        var version = holds.AsksEveryRun || holds.Runs.Count > 0 ? _ownRuns
            : holds.Folders.All(allow => allow.AutomaticLoading) ? _automatic : _perFolder;
        var advanced = false;

        try
        {
            var buffer = new ArrayBufferWriter<byte>();
            using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true });
            WriteHeld(writer, holds, next, version);
            writer.Flush();

            // A local write failure must leave the previous permissions usable while the vault still holds their count.
            HomeFiles.CreateFolder(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(_path))!);
            var prefix = buffer.WrittenCount;
            using var staged = HomeFiles.Stage(_path, buffer.WrittenSpan);

            if (next != count)
            {
                var counted = next.ToString(CultureInfo.InvariantCulture);
                var saved = _save(vault => vault.WriteRecord(new EntryName(ReservedGroups.Keys, CountTitle(home)), AcafIds.Agent, CountField, counted));

                if (!saved.Holds)
                {
                    problem = $"the change could not be saved in the vault: {saved.Reason}";
                    return false;
                }

                advanced = true;
            }

            // A signed file for a count the vault failed to save could be replayed when the next change uses that count.
            writer.WriteString("seal", Seal(key, home, next, version, holds));
            writer.WriteEndObject();
            writer.Flush();
            staged.Append(buffer.WrittenSpan[prefix..]);
            staged.Commit();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{_path} could not be written: {ex.Message}";
            if (advanced)
            {
                Ignored = IgnoredText;
                problem = $"The previous folder permissions no longer apply. Allow each folder again on this computer and check automatic loading. {problem}";
            }

            return false;
        }

        Ignored = null;
        problem = string.Empty;
        return true;
    }

    /// <summary>What the file holds, its count and seal apart.</summary>
    private sealed record Held(IReadOnlyList<FolderAllowance> Folders, IReadOnlyList<RunAllowance> Runs, bool AsksEveryRun)
    {
        internal static Held Nothing { get; } = new([], [], false);
    }

    private sealed record SealedRead(Held Holds, ulong Count);

    /// <summary>The file's folders when its seal holds under this vault's key, this home and the vault's count of its changes.</summary>
    private bool TryReadSealed([NotNullWhen(true)] out SealedRead? read, out bool intact)
    {
        intact = false;
        read = null;

        byte[] bytes;

        try
        {
            if (!File.Exists(_path))
            {
                // Re-allowing a folder after this home lost its choices must not quietly turn its hook on.
                intact = _home.HomeId() is not { } homeId || Count(_vault(), homeId) == 0;
                Ignored = intact ? null : IgnoredText;
                return false;
            }

            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);

            if (stream.Length > MaximumBytes)
            {
                Ignored = IgnoredText;
                return false;
            }

            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Ignored = IgnoredText;
            return false;
        }

        var open = _vault();

        if (!TryDecode(bytes, out var holds, out var count, out var version, out var seal)
            || SealedAgentRules.KeyOf(open) is not { } key
            || _home.HomeId() is not { } home
            || Count(open, home) is not { } counted
            || counted != count
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Seal(key, home, count, version, holds)), Encoding.ASCII.GetBytes(seal)))
        {
            Ignored = IgnoredText;
            return false;
        }

        Ignored = null;
        intact = true;
        read = new SealedRead(holds, count);
        return true;
    }

    private bool TryKey([NotNullWhen(true)] out byte[]? key, out string problem)
    {
        key = SealedAgentRules.KeyOf(_vault());

        if (key is not null)
        {
            problem = string.Empty;
            return true;
        }

        var saved = _save(SealedAgentRules.WriteNewKey);
        key = saved.Holds ? SealedAgentRules.KeyOf(_vault()) : null;
        problem = key is not null ? string.Empty : $"the vault's key could not be saved: {saved.Reason}";
        return key is not null;
    }

    /// <summary>The title of a home's own record of its count of changes.</summary>
    internal static string CountTitle(string home) => $"folders-{home}";

    private static ulong? Count(Vault? vault, string home) =>
        RecordField(vault, home, CountField) is not { } text ? null
            : text.Length == 0 ? 0
            : ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : null;

    /// <summary>One field of a home's own record in the vault's keys, empty when it has none, or null when the vault can't be read.</summary>
    private static string? RecordField(Vault? vault, string home, string field)
    {
        try
        {
            if (vault?.ReadRecords(ReservedGroups.Keys, field) is not { } records)
            {
                return null;
            }

            var title = CountTitle(home);
            return records.FirstOrDefault(record => string.Equals(record.Title, title, StringComparison.Ordinal))?.Value ?? string.Empty;
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>The seal over a home, a count and every folder, in order of folder, each part length-prefixed so no two lists cover alike.</summary>
    private static string Seal(byte[] key, string home, ulong count, int version, Held holds)
    {
        var text = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"keypaste folders {version}\n{home}\n{count}\n"));

        foreach (var allow in holds.Folders.OrderBy(allow => allow.Folder, StringComparer.Ordinal))
        {
            Append(allow.Folder, allow.ProjectId, allow.VerifiedCopy, Stamp(allow.VerifiedAt));

            if (version != _automatic)
            {
                Append(allow.AutomaticLoading ? "1" : "0");
            }
        }

        if (version == _ownRuns)
        {
            Append("runs", holds.AsksEveryRun ? "1" : "0");

            foreach (var run in holds.Runs)
            {
                Append(run.Folder, run.ProjectId, run.Stage, run.StageId, run.App);
            }
        }

        void Append(params ReadOnlySpan<string> parts)
        {
            foreach (var part in parts)
            {
                text.Append(part.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(part).Append('\n');
            }
        }

        return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static string Stamp(DateTimeOffset at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static void WriteHeld(Utf8JsonWriter writer, Held holds, ulong count, int version)
    {
        writer.WriteStartObject();
        writer.WriteNumber("v", version);
        writer.WriteNumber("count", count);
        writer.WriteStartArray("folders");

        foreach (var allow in holds.Folders)
        {
            writer.WriteStartObject();
            writer.WriteString("folder", allow.Folder);
            writer.WriteString("project", allow.ProjectId);
            writer.WriteString("copy", allow.VerifiedCopy);
            writer.WriteString("verified", Stamp(allow.VerifiedAt));

            if (version != _automatic)
            {
                writer.WriteBoolean("automatic", allow.AutomaticLoading);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        if (version != _ownRuns)
        {
            return;
        }

        writer.WriteBoolean("ask_every_run", holds.AsksEveryRun);
        writer.WriteStartArray("runs");

        foreach (var run in holds.Runs)
        {
            writer.WriteStartObject();
            writer.WriteString("folder", run.Folder);
            writer.WriteString("project", run.ProjectId);
            writer.WriteString("stage", run.Stage);
            writer.WriteString("stage_id", run.StageId);
            writer.WriteString("app", run.App);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static bool TryDecode(byte[] bytes, out Held holds, out ulong count, out int version, out string seal)
    {
        holds = Held.Nothing;
        count = 0;
        version = 0;
        seal = string.Empty;

        try
        {
            using var document = JsonDocument.Parse(bytes, _strict);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("v", out var format) || !format.TryGetInt32(out version) || version is not (_automatic or _perFolder or _ownRuns)
                || root.GetPropertyCount() != (version == _ownRuns ? 6 : 4)
                || !root.TryGetProperty("count", out var counted) || counted.ValueKind != JsonValueKind.Number || !counted.TryGetUInt64(out count)
                || !root.TryGetProperty("seal", out var sealText) || sealText.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("folders", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            List<FolderAllowance> read = [];

            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || item.GetPropertyCount() != (version == _automatic ? 4 : 5)
                    || !item.TryGetProperty("folder", out var folder) || folder.ValueKind != JsonValueKind.String
                    || !item.TryGetProperty("project", out var project) || project.ValueKind != JsonValueKind.String
                    || !item.TryGetProperty("copy", out var copy) || copy.ValueKind != JsonValueKind.String
                    || !item.TryGetProperty("verified", out var verified) || verified.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParseExact(verified.GetString(), "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                {
                    return false;
                }

                var hasMode = item.TryGetProperty("automatic", out var mode);

                if (hasMode != (version != _automatic) || (hasMode && mode.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
                {
                    return false;
                }

                read.Add(new FolderAllowance(folder.GetString()!, project.GetString()!, copy.GetString()!, at)
                {
                    AutomaticLoading = !hasMode || mode.GetBoolean(),
                });
            }

            List<RunAllowance> runs = [];
            var asksEveryRun = false;

            if (version == _ownRuns && !TryDecodeRuns(root, runs, out asksEveryRun))
            {
                return false;
            }

            holds = new Held(read, runs, asksEveryRun);
            seal = sealText.GetString()!;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryDecodeRuns(JsonElement root, List<RunAllowance> runs, out bool asksEveryRun)
    {
        asksEveryRun = false;

        if (!root.TryGetProperty("ask_every_run", out var asks) || asks.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !root.TryGetProperty("runs", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || item.GetPropertyCount() != 5
                || Text(item, "folder") is not { } folder || Text(item, "project") is not { } project
                || Text(item, "stage") is not { } stage || Text(item, "stage_id") is not { } stageId || Text(item, "app") is not { } app)
            {
                return false;
            }

            runs.Add(new RunAllowance(folder, project, stage, app) { StageId = stageId });
        }

        asksEveryRun = asks.GetBoolean();
        return true;

        static string? Text(JsonElement item, string name) =>
            item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
