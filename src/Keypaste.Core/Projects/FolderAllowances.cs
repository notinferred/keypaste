using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Keypaste.Core.Agents;
using Keypaste.Core.Home;

namespace Keypaste.Core.Projects;

/// <summary>One folder this computer allowed to use a project.</summary>
/// <param name="Folder">The folder, in canonical form.</param>
/// <param name="ProjectId">The project ID its <c>.env.keypaste</c> named when the person allowed it.</param>
/// <param name="VerifiedCopy">The folder's file as last verified on this computer, its seal line left out, or empty.</param>
/// <param name="VerifiedAt">When that copy was verified.</param>
public sealed record FolderAllowance(string Folder, string ProjectId, string VerifiedCopy, DateTimeOffset VerifiedAt);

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
    public const string IgnoredText = "the folders this computer allowed were changed outside keypaste, so each folder asks again";

    /// <summary>The largest file read; a larger one counts as no Yes.</summary>
    internal const int MaximumBytes = 16 * 1024 * 1024;

    /// <summary>The field of each home's own record in the vault's keys that counts this home's changes.</summary>
    internal const string CountField = "count";

    /// <summary>The field of the same record that says this vault's 1.0.0 folder links finished moving out of <c>projects.json</c> in this home.</summary>
    internal const string MovedField = "projects-json";

    private const string _domain = "keypaste folders 1";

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
    public IReadOnlyList<FolderAllowance> All() => TryReadSealed(out var read) ? read.Folders : [];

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
    public bool Allows(string folder, string projectId)
    {
        ArgumentNullException.ThrowIfNull(projectId);

        return Of(folder) is { } allow && SameProject(allow.ProjectId, projectId);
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
    /// <returns>Whether it was recorded.</returns>
    public bool TryAllow(string folder, string projectId, string verifiedCopy, DateTimeOffset verifiedAt, out string problem)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(projectId);
        ArgumentNullException.ThrowIfNull(verifiedCopy);

        var canonical = PathIdentity.Canonical(folder);
        return TryChange(
            folders => [.. folders.Where(allow => !string.Equals(allow.Folder, canonical, PathIdentity.Comparison)), new FolderAllowance(canonical, projectId, verifiedCopy, verifiedAt)],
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

        if (Of(canonical) is not { } allow)
        {
            problem = "the folder is not allowed";
            return false;
        }

        if (string.Equals(allow.VerifiedCopy, verifiedCopy, StringComparison.Ordinal))
        {
            problem = string.Empty;
            return true;
        }

        return TryChange(
            folders => [.. folders.Select(held => string.Equals(held.Folder, canonical, PathIdentity.Comparison) ? held with { VerifiedCopy = verifiedCopy, VerifiedAt = verifiedAt } : held)],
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
        return TryChange(folders => [.. folders.Where(allow => !string.Equals(allow.Folder, canonical, PathIdentity.Comparison))], counts: true, out problem);
    }

    private bool SameProject(string allowed, string named) =>
        string.Equals(allowed, named, StringComparison.Ordinal)
        || (_vault() is { } open && ProjectRecords.FindById(open, allowed) is { } left && ProjectRecords.FindById(open, named) is { } right
            && string.Equals(left.Id, right.Id, StringComparison.Ordinal));

    private bool TryChange(Func<IReadOnlyList<FolderAllowance>, IReadOnlyList<FolderAllowance>> change, bool counts, out string problem)
    {
        if (_vault() is null)
        {
            problem = "the vault is locked";
            return false;
        }

        var current = TryReadSealed(out var read) ? read.Folders : [];

        if (!TryKey(out var key, out problem) || !_home.TryEnsureHomeId(out var home, out problem))
        {
            return false;
        }

        if (Count(_vault(), home) is not { } count || count == ulong.MaxValue)
        {
            problem = "the vault's count of folder allows cannot be read";
            return false;
        }

        // A change that only keeps a copy reseals under the count the file holds, if its seal held; any other change counts first.
        var next = counts || read is null ? count + 1 : read.Count;

        if (next != count)
        {
            var counted = next.ToString(CultureInfo.InvariantCulture);
            var saved = _save(vault => vault.WriteRecord(new EntryName(ReservedGroups.Keys, CountTitle(home)), AcafIds.Agent, CountField, counted));

            if (!saved.Holds)
            {
                problem = $"the change could not be saved in the vault: {saved.Reason}";
                return false;
            }
        }

        var folders = change(current);

        try
        {
            HomeFiles.Replace(_path, Encode(folders, next, Seal(key, home, next, folders)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{_path} could not be written: {ex.Message}";
            return false;
        }

        Ignored = null;
        problem = string.Empty;
        return true;
    }

    private sealed record SealedRead(IReadOnlyList<FolderAllowance> Folders, ulong Count);

    /// <summary>The file's folders when its seal holds under this vault's key, this home and the vault's count of its changes.</summary>
    private bool TryReadSealed([NotNullWhen(true)] out SealedRead? read)
    {
        read = null;

        byte[] bytes;

        try
        {
            if (!File.Exists(_path))
            {
                Ignored = null;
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

        if (!TryDecode(bytes, out var folders, out var count, out var seal)
            || SealedAgentRules.KeyOf(open) is not { } key
            || _home.HomeId() is not { } home
            || Count(open, home) is not { } counted
            || counted != count
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Seal(key, home, count, folders)), Encoding.ASCII.GetBytes(seal)))
        {
            Ignored = IgnoredText;
            return false;
        }

        Ignored = null;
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
    private static string Seal(byte[] key, string home, ulong count, IReadOnlyList<FolderAllowance> folders)
    {
        var text = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"{_domain}\n{home}\n{count}\n"));

        foreach (var allow in folders.OrderBy(allow => allow.Folder, StringComparer.Ordinal))
        {
            foreach (var part in new[] { allow.Folder, allow.ProjectId, allow.VerifiedCopy, Stamp(allow.VerifiedAt) })
            {
                text.Append(part.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(part).Append('\n');
            }
        }

        return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static string Stamp(DateTimeOffset at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static byte[] Encode(IReadOnlyList<FolderAllowance> folders, ulong count, string seal)
    {
        using var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", 1);
            writer.WriteNumber("count", count);
            writer.WriteStartArray("folders");

            foreach (var allow in folders)
            {
                writer.WriteStartObject();
                writer.WriteString("folder", allow.Folder);
                writer.WriteString("project", allow.ProjectId);
                writer.WriteString("copy", allow.VerifiedCopy);
                writer.WriteString("verified", Stamp(allow.VerifiedAt));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteString("seal", seal);
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    private static bool TryDecode(byte[] bytes, out IReadOnlyList<FolderAllowance> folders, out ulong count, out string seal)
    {
        folders = [];
        count = 0;
        seal = string.Empty;

        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != 1
                || !root.TryGetProperty("count", out var counted) || counted.ValueKind != JsonValueKind.Number || !counted.TryGetUInt64(out count)
                || !root.TryGetProperty("seal", out var sealText) || sealText.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("folders", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            List<FolderAllowance> read = [];

            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("folder", out var folder) || folder.ValueKind != JsonValueKind.String
                    || !item.TryGetProperty("project", out var project) || project.ValueKind != JsonValueKind.String
                    || !item.TryGetProperty("copy", out var copy) || copy.ValueKind != JsonValueKind.String
                    || !item.TryGetProperty("verified", out var verified) || verified.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParseExact(verified.GetString(), "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                {
                    return false;
                }

                read.Add(new FolderAllowance(folder.GetString()!, project.GetString()!, copy.GetString()!, at));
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
