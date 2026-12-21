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
public sealed class FolderAllowances(string path, AgentRulesFile home, Func<Vault?> vault, Func<Func<Vault, bool>, AgentSave> save)
{
    /// <summary>What a person is told while the file's allows are ignored.</summary>
    public const string IgnoredText = "keypaste can’t verify this computer’s folder permissions. Allow each folder again and check automatic loading.";

    /// <summary>The largest file read; a larger one counts as no Yes.</summary>
    internal const int MaximumBytes = 16 * 1024 * 1024;

    /// <summary>The field of each home's own record in the vault's keys that counts this home's changes.</summary>
    internal const string CountField = "count";

    /// <summary>The field of the same record that says this vault's 1.0.0 folder links finished moving out of <c>projects.json</c> in this home.</summary>
    internal const string MovedField = "projects-json";

    // Older readers must reject the file when a link carries a choice they cannot enforce.
    private const int _automatic = 1;
    private const int _perFolder = 2;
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
    /// <returns>The allows.</returns>
    public static FolderAllowances For(string? keypasteHome, VaultIdentity identity, Func<Vault?> vault, Func<Func<Vault, bool>, AgentSave> save) =>
        new(KeypasteHome.FoldersPath(keypasteHome, identity), AgentRulesFile.For(keypasteHome, identity), vault, save);

    /// <summary>The file this vault's allows live in.</summary>
    public string Path => _path;

    /// <summary>Why the file's allows are ignored, or null while they hold or there are none.</summary>
    public string? Ignored { get; private set; }

    /// <summary>Every allowed folder, while the file's seal holds; none otherwise.</summary>
    /// <returns>The folders.</returns>
    public IReadOnlyList<FolderAllowance> All() => TryReadSealed(out var read, out _) ? read.Folders : [];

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
        foreach (var allow in read.Folders)
        {
            if (string.Equals(allow.Folder, canonical, PathIdentity.Comparison) && SameProject(allow.ProjectId, projectId))
            {
                if (!allow.AutomaticLoading)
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

    /// <summary>Whether this vault's 1.0.0 folder links finished moving out of <c>projects.json</c> in this home, after which none is moved again.</summary>
    /// <remarks>
    /// Kept in the vault under this home's identity, so deleting the home's identity file makes a new home where a <c>projects.json</c>
    /// written later is moved again, at the cost of every Yes this computer kept, which that identity seals.
    /// </remarks>
    public bool ProjectsJsonMoved => _home.HomeId() is { } home && RecordField(_vault(), home, MovedField) is { Length: > 0 };

    /// <summary>Records in the vault that this vault's 1.0.0 folder links finished moving in this home.</summary>
    /// <param name="problem">Why it was not recorded, otherwise empty.</param>
    /// <returns>Whether the vault's file holds it.</returns>
    public bool TryMarkProjectsJsonMoved(out string problem)
    {
        if (_vault() is null)
        {
            problem = "the vault is locked";
            return false;
        }

        if (!_home.TryEnsureHomeId(out var home, out problem))
        {
            return false;
        }

        var saved = _save(vault => vault.WriteRecord(new EntryName(ReservedGroups.Keys, CountTitle(home)), AcafIds.Agent, MovedField, "moved"));
        problem = saved.Holds ? string.Empty : saved.Reason;
        return saved.Holds;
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
            (folders, intact) =>
            {
                var previous = folders.FirstOrDefault(allow => string.Equals(allow.Folder, canonical, PathIdentity.Comparison));
                if (automaticLoading.HasValue && (previous is not null || !intact))
                {
                    return null;
                }

                var automatic = previous is not null && SameProject(previous.ProjectId, projectId)
                    ? previous.AutomaticLoading : automaticLoading ?? intact;
                var next = new FolderAllowance(canonical, projectId, verifiedCopy, verifiedAt) { AutomaticLoading = automatic };
                return [.. folders.Where(allow => allow != previous), next];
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
            (folders, _) =>
            {
                var held = folders.FirstOrDefault(allow => string.Equals(allow.Folder, canonical, PathIdentity.Comparison));

                if (held is null || !SameProject(held.ProjectId, projectId))
                {
                    return null;
                }

                return held.AutomaticLoading == enabled ? folders
                    : [.. folders.Select(allow => allow == held ? allow with { AutomaticLoading = enabled } : allow)];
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
            (folders, _) =>
            {
                var held = folders.FirstOrDefault(allow => string.Equals(allow.Folder, canonical, PathIdentity.Comparison));

                if (held is null)
                {
                    return null;
                }

                return string.Equals(held.VerifiedCopy, verifiedCopy, StringComparison.Ordinal) ? folders
                    : [.. folders.Select(allow => allow == held ? allow with { VerifiedCopy = verifiedCopy, VerifiedAt = verifiedAt } : allow)];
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
            (folders, intact) => intact ? [.. folders.Where(allow => !string.Equals(allow.Folder, canonical, PathIdentity.Comparison))] : null,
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
            (folders, intact) => intact && folders.Any(Matches) ? [.. folders.Where(link => !Matches(link))] : null,
            counts: true,
            out problem);
    }

    private bool SameProject(string allowed, string named) =>
        string.Equals(allowed, named, StringComparison.Ordinal)
        || (_vault() is { } open && ProjectRecords.FindById(open, allowed) is { } left && ProjectRecords.FindById(open, named) is { } right
            && string.Equals(left.Id, right.Id, StringComparison.Ordinal));

    private bool TryChange(Func<IReadOnlyList<FolderAllowance>, bool, IReadOnlyList<FolderAllowance>?> change, bool counts, out string problem)
    {
        if (_vault() is not { } open)
        {
            problem = "the vault is locked";
            return false;
        }

        lock (_writes.GetOrCreateValue(open))
        {
            var current = TryReadSealed(out var read, out var intact) ? read.Folders : [];
            var folders = change(current, intact);

            if (folders is null)
            {
                problem = "the folder permission changed. Check the folder and try again";
                return false;
            }

            if (ReferenceEquals(current, folders))
            {
                problem = string.Empty;
                return true;
            }

            return TrySave(folders, counts ? null : read?.Count, out problem);
        }
    }

    private bool TrySave(IReadOnlyList<FolderAllowance> folders, ulong? keptCount, out string problem)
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

        var version = folders.All(allow => allow.AutomaticLoading) ? _automatic : _perFolder;
        var advanced = false;

        try
        {
            var buffer = new ArrayBufferWriter<byte>();
            using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true });
            WriteFolders(writer, folders, next, version);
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
            writer.WriteString("seal", Seal(key, home, next, version, folders));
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

    private sealed record SealedRead(IReadOnlyList<FolderAllowance> Folders, ulong Count);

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

        if (!TryDecode(bytes, out var folders, out var count, out var version, out var seal)
            || SealedAgentRules.KeyOf(open) is not { } key
            || _home.HomeId() is not { } home
            || Count(open, home) is not { } counted
            || counted != count
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Seal(key, home, count, version, folders)), Encoding.ASCII.GetBytes(seal)))
        {
            Ignored = IgnoredText;
            return false;
        }

        Ignored = null;
        intact = true;
        read = new SealedRead(folders, count);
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
    private static string Seal(byte[] key, string home, ulong count, int version, IReadOnlyList<FolderAllowance> folders)
    {
        var text = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"keypaste folders {version}\n{home}\n{count}\n"));

        foreach (var allow in folders.OrderBy(allow => allow.Folder, StringComparer.Ordinal))
        {
            foreach (var part in new[] { allow.Folder, allow.ProjectId, allow.VerifiedCopy, Stamp(allow.VerifiedAt) })
            {
                text.Append(part.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(part).Append('\n');
            }

            if (version == _perFolder)
            {
                text.Append(allow.AutomaticLoading ? "1:1\n" : "1:0\n");
            }
        }

        return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static string Stamp(DateTimeOffset at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static void WriteFolders(Utf8JsonWriter writer, IReadOnlyList<FolderAllowance> folders, ulong count, int version)
    {
        writer.WriteStartObject();
        writer.WriteNumber("v", version);
        writer.WriteNumber("count", count);
        writer.WriteStartArray("folders");

        foreach (var allow in folders)
        {
            writer.WriteStartObject();
            writer.WriteString("folder", allow.Folder);
            writer.WriteString("project", allow.ProjectId);
            writer.WriteString("copy", allow.VerifiedCopy);
            writer.WriteString("verified", Stamp(allow.VerifiedAt));

            if (version == _perFolder)
            {
                writer.WriteBoolean("automatic", allow.AutomaticLoading);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static bool TryDecode(byte[] bytes, out IReadOnlyList<FolderAllowance> folders, out ulong count, out int version, out string seal)
    {
        folders = [];
        count = 0;
        version = 0;
        seal = string.Empty;

        try
        {
            using var document = JsonDocument.Parse(bytes, _strict);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object || root.GetPropertyCount() != 4
                || !root.TryGetProperty("v", out var format) || !format.TryGetInt32(out version) || version is not (_automatic or _perFolder)
                || !root.TryGetProperty("count", out var counted) || counted.ValueKind != JsonValueKind.Number || !counted.TryGetUInt64(out count)
                || !root.TryGetProperty("seal", out var sealText) || sealText.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("folders", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            List<FolderAllowance> read = [];

            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || item.GetPropertyCount() != (version == _perFolder ? 5 : 4)
                    || !item.TryGetProperty("folder", out var folder) || folder.ValueKind != JsonValueKind.String
                    || !item.TryGetProperty("project", out var project) || project.ValueKind != JsonValueKind.String
                    || !item.TryGetProperty("copy", out var copy) || copy.ValueKind != JsonValueKind.String
                    || !item.TryGetProperty("verified", out var verified) || verified.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParseExact(verified.GetString(), "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                {
                    return false;
                }

                var hasMode = item.TryGetProperty("automatic", out var mode);

                if (hasMode != (version == _perFolder) || (hasMode && mode.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
                {
                    return false;
                }

                read.Add(new FolderAllowance(folder.GetString()!, project.GetString()!, copy.GetString()!, at)
                {
                    AutomaticLoading = !hasMode || mode.GetBoolean(),
                });
            }

            folders = read;
            seal = sealText.GetString()!;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }
}
