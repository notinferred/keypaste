using System.Text.Json;
using Keypaste.Core.Launch;

namespace Keypaste.Core.Shell;

/// <summary>
/// What a shell's hook last did in one folder: the names it loaded, and whether the person declined there. It holds names
/// only, never a value, and the shell exports it, so a <c>keypaste run</c> anywhere under that shell knows what the hook loaded.
/// </summary>
/// <remarks>
/// What a name held before the hook loaded it stays in the environment beside it, under <see cref="EarlierPrefix"/>, never here,
/// since this state is passed on <c>keypaste</c>'s command line, where the process table shows it.
/// </remarks>
public sealed record HookState
{
    /// <summary>The longest encoded state read, in characters; a longer one reads as empty.</summary>
    public const int MaximumLength = 16 * 1024;

    /// <summary>The variable the shell keeps the state in and exports.</summary>
    public const string EnvironmentVariable = "KEYPASTE_HOOK_STATE";

    /// <summary>What goes before a loaded name to make the variable holding its value from before; exported only when that value was.</summary>
    public const string EarlierPrefix = "KEYPASTE_EARLIER_";

    /// <summary>What a shell passes before the hook has done anything.</summary>
    public const string None = "none";

    private const string _version = "v1.";

    /// <summary>A state with nothing loaded or decided.</summary>
    public static HookState Empty { get; } = new();

    /// <summary>The shell that wrote this state, its kind and process id, such as <c>zsh:4711</c>; a shell started under it reads another's and loads for itself.</summary>
    public string? Shell { get; init; }

    /// <summary>The project folder this state belongs to, the one holding its sealed <c>.env.keypaste</c>, as a full path, or null.</summary>
    public string? Folder { get; init; }

    /// <summary>The vault of the project loaded or asked about.</summary>
    public string? Vault { get; init; }

    /// <summary>The project loaded or asked about, by the ID its sealed file names.</summary>
    public string? Project { get; init; }

    /// <summary>The stage loaded or asked about.</summary>
    public string? Stage { get; init; }

    /// <summary>The stage <c>keypaste stage</c> chose in this shell, kept as it moves between folders, or null for dev.</summary>
    public string? Chosen { get; init; }

    /// <summary>A digest of the folder's sealed <c>.env.keypaste</c> as it was when the names were loaded, so a changed file is asked about again; null before anything was asked.</summary>
    public string? File { get; init; }

    /// <summary>The names loaded, in the order they were.</summary>
    public IReadOnlyList<string> Loaded { get; init; } = [];

    /// <summary>Whether the person declined or skipped <see cref="Stage"/> here, which is not asked again until the shell leaves the folder.</summary>
    public bool Declined { get; init; }

    /// <summary>Whether the shell was told once that nothing could load here, so it is not told at every prompt.</summary>
    public bool Noted { get; init; }

    /// <summary>Why the last load here was put off, as the shell was told it, so it is told again only once the reason changes; null when none was.</summary>
    public string? Held { get; init; }

    /// <summary>The state as one word of letters, digits, <c>.</c>, <c>-</c> and <c>_</c>, which needs no quoting in any shell.</summary>
    /// <returns>The encoded state.</returns>
    public string Encode()
    {
        using var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            Write(writer, "shell", Shell);
            Write(writer, "folder", Folder);
            Write(writer, "vault", Vault);
            Write(writer, "project", Project);
            Write(writer, "stage", Stage);
            Write(writer, "chosen", Chosen);
            Write(writer, "file", File);
            Write(writer, "held", Held);
            writer.WriteStartArray("loaded");

            foreach (var name in Loaded)
            {
                writer.WriteStringValue(name);
            }

            writer.WriteEndArray();
            writer.WriteBoolean("declined", Declined);
            writer.WriteBoolean("noted", Noted);
            writer.WriteEndObject();
        }

        return _version + Convert.ToBase64String(buffer.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Reads a state a shell passed back.</summary>
    /// <param name="text">The encoded state, <see cref="None"/>, or anything else.</param>
    /// <returns>The state, or <see cref="Empty"/> for anything that is not one this version wrote.</returns>
    public static HookState Parse(string? text)
    {
        if (text is null || text.Length > MaximumLength || !text.StartsWith(_version, StringComparison.Ordinal))
        {
            return Empty;
        }

        var body = text[_version.Length..].Replace('-', '+').Replace('_', '/');
        body = body.PadRight(body.Length + ((4 - (body.Length % 4)) % 4), '=');

        try
        {
            using var document = JsonDocument.Parse(Convert.FromBase64String(body));
            var root = document.RootElement;

            return new HookState
            {
                Shell = Read(root, "shell"),
                Folder = Read(root, "folder"),
                Vault = Read(root, "vault"),
                Project = Read(root, "project"),
                Stage = Read(root, "stage"),
                Chosen = Read(root, "chosen"),
                File = Read(root, "file"),
                Held = Read(root, "held"),
                Loaded = root.TryGetProperty("loaded", out var loaded) && loaded.ValueKind == JsonValueKind.Array
                    ? [.. loaded.EnumerateArray().Where(name => name.ValueKind == JsonValueKind.String).Select(name => name.GetString()!)
                        .Where(name => !ShellExport.IsRefused(name, out _))]
                    : [],
                Declined = root.TryGetProperty("declined", out var declined) && declined.ValueKind == JsonValueKind.True,
                Noted = root.TryGetProperty("noted", out var noted) && noted.ValueKind == JsonValueKind.True,
            };
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
        {
            return Empty;
        }
    }

    /// <summary>
    /// An environment as it was before the shell hook loaded anything into it: each name the hook loaded gone or back to its earlier
    /// value, and the hook's own variables gone, so a command gets its own stage's values and no other stage's.
    /// </summary>
    /// <param name="environment">The environment a shell with the hook started.</param>
    /// <returns>The environment without the hook, unchanged when it holds no state.</returns>
    /// <remarks>A name the person set again by hand after the hook loaded it looks the same here, so it goes too.</remarks>
    public static Dictionary<string, string> Undone(IEnumerable<KeyValuePair<string, string>> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        var before = new Dictionary<string, string>(EnvironmentMerge.Comparer);

        foreach (var (name, value) in environment)
        {
            before[name] = value;
        }

        before.Remove(EnvironmentVariable, out var state);

        foreach (var name in Parse(state).Loaded)
        {
            before.Remove(name);

            if (before.Remove(EarlierPrefix + name, out var earlier))
            {
                before[name] = earlier;
            }
        }

        return before;
    }

    private static void Write(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
    }

    private static string? Read(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
