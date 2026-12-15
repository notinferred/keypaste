using System.Globalization;
using System.Text.Json;

namespace Keypaste.Core.Projects;

/// <summary>One variable a conversion added to its stage: the name and the item it went on.</summary>
/// <param name="Key">The variable's name.</param>
/// <param name="Entry">The item it was written on.</param>
public sealed record ImportedVariable(string Key, EntryName Entry);

/// <summary>The folder's <c>.gitignore</c> just before a conversion, so undoing it can tell its own line from anything added since.</summary>
/// <param name="Existed">Whether there was a <c>.gitignore</c>.</param>
/// <param name="Length">Its length in bytes, 0 when there was none.</param>
/// <param name="Digest">The SHA-256 of its bytes, as lower-case hex.</param>
public sealed record GitIgnoreBefore(bool Existed, long Length, string Digest);

/// <summary>What one "Import and convert to references" did to a folder and a stage, by name and never a value.</summary>
/// <param name="Id">The record's id in the vault.</param>
/// <param name="At">When the conversion ran.</param>
/// <param name="DotEnvPath">The <c>.env</c> it converted, as a full path.</param>
/// <param name="Project">The project.</param>
/// <param name="Stage">The stage the values went to.</param>
/// <param name="Home">The identity of the keypaste home that converted, so only that computer offers and runs the undo.</param>
/// <remarks>
/// The original file's bytes are not here: the vault keeps them protected beside this, and only <see cref="ImportUndo"/> reads them.
/// </remarks>
public sealed record ImportRecord(string Id, DateTimeOffset At, string DotEnvPath, string Project, string Stage, string Home)
{
    /// <summary>The folder the <c>.env</c> was in.</summary>
    public string Folder => Path.GetDirectoryName(DotEnvPath) ?? DotEnvPath;

    /// <summary>The <c>.env.keypaste</c> text the conversion wrote, or null when one with the same text was already there and none was written.</summary>
    public string? References { get; init; }

    /// <summary>The folder's <c>.gitignore</c> before the conversion, or null when the folder is in no git work tree, so nothing was added.</summary>
    public GitIgnoreBefore? GitIgnore { get; init; }

    /// <summary>The <c>.env</c>'s permissions, or null where the system has none to keep.</summary>
    public UnixFileMode? Mode { get; init; }

    /// <summary>The variables the conversion added, in the file's order; a variable it replaced or left as it was is not here.</summary>
    public IReadOnlyList<ImportedVariable> Added { get; init; } = [];
}

/// <summary>The import records a vault keeps in <see cref="ReservedGroups.Imports"/>, so a conversion can be undone.</summary>
/// <remarks>
/// <para>
/// A record holds the original <c>.env</c>'s bytes, which hold values, so it lives in the vault, inside its encryption and
/// following the vault to its backups and synced copies, and never in keypaste's home or the project's folder.
/// </para>
/// <para>
/// Undo is offered for a folder's latest conversion only, for <see cref="Lifetime"/>, and only on the computer that converted:
/// a later conversion of the same folder replaces its record, and an expired one is deleted from memory at unlock and from
/// the file at the next save, so a copy of values a person may since have rotated is not kept for long.
/// </para>
/// <para>
/// A record dated after now is expired too, so a clock set back, or a copy made on a computer whose clock runs ahead, can
/// neither keep a record past its time nor bring one back.
/// </para>
/// </remarks>
public static class ImportRecords
{
    /// <summary>How long a conversion can be undone.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    /// <summary>
    /// Keeps a conversion's record, deleting the folder's earlier record and every record past <see cref="Lifetime"/>.
    /// Call <see cref="Vault.Save"/> to persist it.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="record">What the conversion did; its id is ignored.</param>
    /// <param name="original">The original file's bytes, which the caller zeroes.</param>
    /// <returns>The record's id.</returns>
    internal static string Keep(Vault vault, ImportRecord record, byte[] original)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(original);

        foreach (var (id, json) in vault.ReadImports())
        {
            var kept = Read(id, json);

            if (kept is null || IsExpired(kept, record.At) || PathIdentity.SameFile(kept.DotEnvPath, record.DotEnvPath))
            {
                vault.ForgetImport(id);
            }
        }

        var title = $"{record.Project} · {record.Stage} · {record.At.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture)}";
        return vault.KeepImport(original, title, Write(record));
    }

    /// <summary>A project's latest conversion that can still be undone, or null.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="now">What <see cref="Lifetime"/> is judged against.</param>
    /// <param name="home">This keypaste home's identity; a record another home made is never offered here.</param>
    /// <returns>The record, without the original file.</returns>
    public static ImportRecord? Latest(Vault vault, string project, DateTimeOffset now, string? home)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);

        if (home is null)
        {
            return null;
        }

        return vault.ReadImports()
            .Select(found => Read(found.Id, found.Json))
            .OfType<ImportRecord>()
            .Where(record => string.Equals(record.Project, project, StringComparison.Ordinal) && string.Equals(record.Home, home, StringComparison.Ordinal) && !IsExpired(record, now))
            .OrderByDescending(record => record.At)
            .FirstOrDefault();
    }

    /// <summary>Whether a record is past <see cref="Lifetime"/> at <paramref name="now"/>, or dated after it.</summary>
    internal static bool IsExpired(ImportRecord record, DateTimeOffset now) => record.At > now || record.At + Lifetime <= now;

    /// <summary>Deletes every record that is expired at <paramref name="now"/> or this keypaste cannot read; the caller saves or is saving.</summary>
    /// <returns>Whether any was deleted.</returns>
    internal static bool ForgetExpired(IReadOnlyList<(string Id, string? Json)> records, DateTimeOffset now, Func<string, bool> forget)
    {
        var any = false;

        foreach (var (id, json) in records)
        {
            if (Read(id, json) is not { } record || IsExpired(record, now))
            {
                any |= forget(id);
            }
        }

        return any;
    }

    /// <summary>Points each variable an import record names on a home item the vault upgrade split at the variable's own item, so undoing the import still finds it.</summary>
    /// <param name="records">Every record's id and what it says.</param>
    /// <param name="moved">The variables moved.</param>
    /// <param name="rewrite">Replaces what one record says.</param>
    internal static void FollowSplit(IReadOnlyList<(string Id, string? Json)> records, IReadOnlyList<Upgrades.SplitVariable> moved, Func<string, string, bool> rewrite)
    {
        foreach (var (id, json) in records)
        {
            if (Read(id, json) is not { } record)
            {
                continue;
            }

            List<ImportedVariable> added =
            [
                .. record.Added.Select(variable => moved.FirstOrDefault(split => split.Field == variable.Key && new EntryName(split.Home.GroupPath, split.Home.Title) == variable.Entry) is { } split
                    ? variable with { Entry = new EntryName(split.Own.GroupPath, split.Own.Title) }
                    : variable),
            ];

            if (!added.SequenceEqual(record.Added))
            {
                _ = rewrite(id, Write(record with { Added = added }));
            }
        }
    }

    internal static string Write(ImportRecord record)
    {
        using var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("at", record.At.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("dotenv", record.DotEnvPath);
            writer.WriteString("project", record.Project);
            writer.WriteString("stage", record.Stage);
            writer.WriteString("home", record.Home);

            if (record.References is { } references)
            {
                writer.WriteString("references", references);
            }

            if (record.GitIgnore is { } before)
            {
                writer.WriteStartObject("gitignore");
                writer.WriteBoolean("existed", before.Existed);
                writer.WriteNumber("length", before.Length);
                writer.WriteString("sha256", before.Digest);
                writer.WriteEndObject();
            }

            if (record.Mode is { } mode)
            {
                writer.WriteNumber("mode", (int)mode);
            }

            writer.WriteStartArray("added");

            foreach (var variable in record.Added)
            {
                writer.WriteStartObject();
                writer.WriteString("key", variable.Key);
                writer.WriteString("group", variable.Entry.GroupPath);
                writer.WriteString("title", variable.Entry.Title);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>A record as the vault keeps it, or null for one this keypaste cannot read, which is never offered.</summary>
    internal static ImportRecord? Read(string id, string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != 1
                || Text(root, "dotenv") is not { } dotenv || !Path.IsPathFullyQualified(dotenv)
                || Text(root, "project") is not { } project
                || Text(root, "stage") is not { } stage
                || Text(root, "home") is not { Length: > 0 } home
                || Text(root, "at") is not { } at
                || !DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when)
                || !root.TryGetProperty("added", out var added) || added.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            GitIgnoreBefore? gitignore = null;

            if (root.TryGetProperty("gitignore", out var before))
            {
                if (before.ValueKind != JsonValueKind.Object
                    || !before.TryGetProperty("existed", out var existed) || existed.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                    || !before.TryGetProperty("length", out var length) || !length.TryGetInt64(out var bytes) || bytes < 0
                    || Text(before, "sha256") is not { Length: 64 } digest)
                {
                    return null;
                }

                gitignore = new GitIgnoreBefore(existed.GetBoolean(), bytes, digest);
            }

            List<ImportedVariable> variables = [];

            foreach (var variable in added.EnumerateArray())
            {
                if (variable.ValueKind != JsonValueKind.Object || Text(variable, "key") is not { } key || Text(variable, "group") is not { } group || Text(variable, "title") is not { } title)
                {
                    return null;
                }

                variables.Add(new ImportedVariable(key, new EntryName(group, title)));
            }

            return new ImportRecord(id, when, dotenv, project, stage, home)
            {
                References = Text(root, "references"),
                GitIgnore = gitignore,
                Mode = root.TryGetProperty("mode", out var mode) && mode.TryGetInt32(out var bits) ? (UnixFileMode)bits : null,
                Added = variables,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
