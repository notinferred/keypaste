using System.Text.Json;

namespace Keypaste.Core.Projects;

/// <summary>A project's folder on this machine, for one vault: which stage it uses there, and the command it runs, when one is known.</summary>
/// <param name="Vault">The vault file holding the set, as a full path.</param>
/// <param name="Project">The project, as its entries' tags name it.</param>
/// <param name="Directory">The folder, as a full path.</param>
/// <param name="Command">The line a person would type to run it, or null when none is known.</param>
public sealed record ProjectMapping(string Vault, string Project, string Directory, string? Command = null)
{
    /// <summary>The stage the folder uses when none is named: what <c>keypaste run</c> and the shell hook load there.</summary>
    public string Stage { get; init; } = EnvProfileNames.Default;

    /// <summary>Whether the shell hook loads the stage into a terminal entering the folder, after the person allows it there.</summary>
    public bool Autoload { get; init; } = true;
}

/// <summary>
/// The desktop app's project mappings, in <c>projects.json</c> under keypaste's home.
/// </summary>
/// <remarks>
/// <para>
/// A mapping names a directory and a command, both belonging to this machine, so it stays here
/// rather than travelling in the vault. It has no field a value could be written to.
/// </para>
/// <para>
/// JSON rather than TOML because keypaste's TOML reader carries no escapes, and a Windows command
/// needs quotes around any path with a space in it.
/// </para>
/// </remarks>
public static class ProjectMappings
{
    /// <summary>The largest file read, in bytes.</summary>
    public const int MaximumBytes = 256 * 1024;

    /// <summary>The longest command accepted, in characters.</summary>
    public const int MaximumCommandLength = 4096;

    private static readonly string[] _fields = ["vault", "project", "directory", "command", "stage", "autoload"];

    /// <summary>Reads the mappings.</summary>
    /// <param name="path">The file, from <see cref="Audit.KeypasteHome.ProjectsPath"/>.</param>
    /// <param name="mappings">Every well-formed mapping, or none when this returns false.</param>
    /// <returns>False when the file exists and could not be read, which <see cref="Save"/> must then not replace.</returns>
    public static bool TryLoad(string path, out IReadOnlyList<ProjectMapping> mappings)
    {
        ArgumentNullException.ThrowIfNull(path);

        mappings = [];

        using var document = Parse(path, out var absent);

        if (document is null)
        {
            return absent;
        }

        mappings = [.. Projects(document).Select(Read).OfType<ProjectMapping>()];
        return true;
    }

    /// <summary>The mapping for one project of one vault, or null.</summary>
    /// <param name="mappings">The mappings.</param>
    /// <param name="vault">The vault file.</param>
    /// <param name="project">The project.</param>
    /// <returns>The mapping, or null.</returns>
    public static ProjectMapping? Find(IReadOnlyList<ProjectMapping> mappings, string vault, string project)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);

        return mappings.FirstOrDefault(mapping => Same(mapping, vault, project));
    }

    /// <summary>The mappings with <paramref name="mapping"/> in place of any for the same vault and project.</summary>
    /// <param name="mappings">The mappings.</param>
    /// <param name="mapping">The new mapping.</param>
    /// <returns>The new list.</returns>
    public static IReadOnlyList<ProjectMapping> Put(IReadOnlyList<ProjectMapping> mappings, ProjectMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(mapping);

        var placed = mapping with { Vault = Path.GetFullPath(mapping.Vault) };
        return [.. mappings.Where(other => !Same(other, placed.Vault, placed.Project)), placed];
    }

    /// <summary>The mappings with one environment of one vault taken out, as deleting it does.</summary>
    /// <param name="mappings">The mappings.</param>
    /// <param name="vault">The vault file.</param>
    /// <param name="project">The environment.</param>
    /// <returns>The new list.</returns>
    public static IReadOnlyList<ProjectMapping> Remove(IReadOnlyList<ProjectMapping> mappings, string vault, string project)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);

        return [.. mappings.Where(mapping => !Same(mapping, Path.GetFullPath(vault), project))];
    }

    /// <summary>The mappings with one environment of one vault under its new name, its folder and stage kept, as renaming it does.</summary>
    /// <param name="mappings">The mappings.</param>
    /// <param name="vault">The vault file.</param>
    /// <param name="project">The environment's name now.</param>
    /// <param name="renamed">Its new name.</param>
    /// <returns>The new list.</returns>
    public static IReadOnlyList<ProjectMapping> Rename(IReadOnlyList<ProjectMapping> mappings, string vault, string project, string renamed)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(renamed);

        return Find(mappings, vault, project) is { } mapping ? Put(Remove(mappings, vault, project), mapping with { Project = renamed }) : mappings;
    }

    /// <summary>Whether a directory and command can be saved and run.</summary>
    /// <param name="directory">The working directory.</param>
    /// <param name="command">The command, or null for a folder with none.</param>
    /// <param name="error">Why not, when this returns false.</param>
    /// <returns>Whether they are usable.</returns>
    public static bool IsUsable(string directory, string? command, out string error)
    {
        ArgumentNullException.ThrowIfNull(directory);

        if (!Path.IsPathFullyQualified(directory))
        {
            error = "Choose the environment's directory as a full path.";
            return false;
        }

        if (command is null)
        {
            error = string.Empty;
            return true;
        }

        if (string.IsNullOrWhiteSpace(command))
        {
            error = "Enter the command to run.";
            return false;
        }

        if (command.Length > MaximumCommandLength || command.Any(char.IsControl))
        {
            error = $"The command must be one line of at most {MaximumCommandLength} characters.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>Writes the mappings, keeping what the file holds that <see cref="TryLoad"/> does not read.</summary>
    /// <param name="path">The file.</param>
    /// <param name="mappings">What to write.</param>
    /// <returns>Whether the file was written.</returns>
    /// <remarks>
    /// <para>
    /// A mapping keeps the other properties the file gave the mapping for its vault and project, a mapping
    /// <see cref="TryLoad"/> skipped stays as it was unless one written names its vault and project, and the
    /// file's other top-level properties stay, so a version older than the one that wrote them drops none.
    /// A mapping <see cref="TryLoad"/> read and the caller left out is gone.
    /// </para>
    /// <para>
    /// A mapping with no command is written without one, so a caller keeping a known command passes the loaded mapping
    /// changed with <c>with</c>. Release 1.0.0 reads only a mapping with a command, and skips but keeps one without.
    /// <c>stage</c> is written only when it is not <c>dev</c> and <c>autoload</c> only when false, so a mapping that
    /// changes neither is written exactly as 1.0.0 wrote it.
    /// </para>
    /// <para>Owner-only on Unix; on Windows the file inherits the profile's ACL, as <c>app.toml</c> does.</para>
    /// </remarks>
    public static bool Save(string path, IReadOnlyList<ProjectMapping> mappings)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(mappings);

        using var existing = Parse(path, out _);
        JsonElement[] items = existing is null ? [] : [.. Projects(existing)];

        using var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("projects");

            foreach (var mapping in mappings)
            {
                writer.WriteStartObject();
                writer.WriteString("vault", mapping.Vault);
                writer.WriteString("project", mapping.Project);
                writer.WriteString("directory", mapping.Directory);

                if (mapping.Command is { } command)
                {
                    writer.WriteString("command", command);
                }

                if (!string.Equals(mapping.Stage, EnvProfileNames.Default, StringComparison.Ordinal))
                {
                    writer.WriteString("stage", mapping.Stage);
                }

                if (!mapping.Autoload)
                {
                    writer.WriteBoolean("autoload", false);
                }

                if (Array.Find(items, item => Names(item, mapping)) is { ValueKind: JsonValueKind.Object } before)
                {
                    foreach (var property in before.EnumerateObject().Where(member => !_fields.Contains(member.Name, StringComparer.Ordinal)))
                    {
                        property.WriteTo(writer);
                    }
                }

                writer.WriteEndObject();
            }

            foreach (var item in items.Where(element => Read(element) is null && !mappings.Any(mapping => Names(element, mapping))))
            {
                item.WriteTo(writer);
            }

            writer.WriteEndArray();

            if (existing is not null)
            {
                foreach (var property in existing.RootElement.EnumerateObject().Where(member => !member.NameEquals("projects")))
                {
                    property.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        try
        {
            HomeFiles.Replace(path, buffer.ToArray());
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Reads the file as a document whose root holds a <c>projects</c> array.</summary>
    /// <param name="path">The file.</param>
    /// <param name="absent">Whether there is no file at all, rather than one that cannot be read.</param>
    /// <returns>The document, or null.</returns>
    private static JsonDocument? Parse(string path, out bool absent)
    {
        absent = !File.Exists(path);

        if (absent)
        {
            return null;
        }

        try
        {
            var bytes = File.ReadAllBytes(path);

            if (bytes.Length > MaximumBytes)
            {
                return null;
            }

            JsonDocument? document = JsonDocument.Parse(bytes);

            try
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("projects", out var projects)
                    || projects.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                var read = document;
                document = null;
                return read;
            }
            finally
            {
                document?.Dispose();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static JsonElement.ArrayEnumerator Projects(JsonDocument document) =>
        document.RootElement.GetProperty("projects").EnumerateArray();

    /// <summary>
    /// The mapping an element of the file describes, or null when a field is missing or unusable: <c>vault</c>,
    /// <c>project</c> and <c>directory</c> are required, and <c>command</c>, <c>stage</c> and <c>autoload</c> optional.
    /// </summary>
    private static ProjectMapping? Read(JsonElement item)
    {
        if (Text(item, "vault") is not { } vault
            || Text(item, "project") is not { } project
            || Text(item, "directory") is not { } directory
            || !Path.IsPathFullyQualified(vault)
            || !Optional(item, "command", JsonValueKind.String, out var command)
            || !Optional(item, "stage", JsonValueKind.String, out var stage)
            || !Optional(item, "autoload", JsonValueKind.True, out var autoload))
        {
            return null;
        }

        var run = command?.GetString() is { Length: > 0 } line ? line : null;
        var named = stage?.GetString() ?? EnvProfileNames.Default;

        return IsUsable(directory, run, out _) && EnvProfileNames.IsValid(named, out _)
            ? new ProjectMapping(vault, project, directory, run) { Stage = named, Autoload = autoload?.GetBoolean() ?? true }
            : null;
    }

    /// <summary>An optional property: absent, or of the kind wanted (<see cref="JsonValueKind.True"/> standing for either boolean).</summary>
    private static bool Optional(JsonElement item, string name, JsonValueKind kind, out JsonElement? value)
    {
        value = null;

        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var found))
        {
            return true;
        }

        value = found;
        return kind == JsonValueKind.True ? found.ValueKind is JsonValueKind.True or JsonValueKind.False : found.ValueKind == kind;
    }

    /// <summary>Whether an element of the file names the same vault and project as <paramref name="mapping"/>.</summary>
    private static bool Names(JsonElement item, ProjectMapping mapping) =>
        Text(item, "vault") is { } vault
        && Text(item, "project") is { } project
        && string.Equals(vault, mapping.Vault, PathIdentity.Comparison)
        && string.Equals(project, mapping.Project, StringComparison.Ordinal);

    private static string? Text(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && value.GetString() is { Length: > 0 } text
            ? text
            : null;

    private static bool Same(ProjectMapping mapping, string vault, string project) =>
        PathIdentity.SameFile(mapping.Vault, vault)
        && string.Equals(mapping.Project, project, StringComparison.Ordinal);
}
