using Keypaste.Core.Requests;

namespace Keypaste.Core.Approval;

/// <summary>
/// What a person is shown before a project's stage is loaded into an interactive shell: the project, the stage, the variable
/// names, the folder, the shell and the app it runs in, never a value. Its one allow is Allow in this terminal.
/// </summary>
/// <remarks>
/// <para>
/// The folder is the hook's claim; the shell and its app are what keypaste read from the system as the connection was
/// accepted. Allowing lets the same shell load the same names again, without asking, until the vault locks; a set whose names,
/// items or protection changed is asked about again.
/// </para>
/// <para>
/// In an editor's terminal, where an agent may type, Deny is the default: Return does not allow.
/// </para>
/// </remarks>
public sealed record ShellLoadPrompt
{
    /// <summary>The longest folder shown, and so the longest accepted.</summary>
    public const int MaximumDirectoryLength = EnvRequestRules.MaximumDirectoryLength;

    /// <summary>What the requester line calls the hook.</summary>
    public const string HookName = "keypaste hook";

    /// <summary>The apps whose terminals an agent can type into, where Deny is the default.</summary>
    private static readonly HashSet<string> _editors = new(StringComparer.OrdinalIgnoreCase)
    {
        "VS Code", "Visual Studio Code", "Visual Studio Code - Insiders", "Cursor",
    };

    /// <summary>The project, sanitized.</summary>
    public required string Project { get; init; }

    /// <summary>The stage, sanitized.</summary>
    public required string Stage { get; init; }

    /// <summary>The variable names, which are already exportable names.</summary>
    public required IReadOnlyList<string> Keys { get; init; }

    /// <summary>The item each key's value lives in, in <see cref="Keys"/> order, as <see cref="EntryName.Shown"/> writes it, or empty for a literal or a preview made without a vault, which name no item.</summary>
    internal IReadOnlyList<string> Entries { get; init; } = [];

    /// <summary>Each key as <see cref="Keys"/> shows it, with the item its value lives in, or empty when it names none.</summary>
    public IEnumerable<(string Key, string Entry)> KeyEntries => Keys.Select((key, i) => (key, i < Entries.Count ? Entries[i] : string.Empty));

    /// <summary>The items the values come from, each once, as <see cref="EntryName.Shown"/> writes them.</summary>
    public IEnumerable<string> NamedEntries => Entries.Where(entry => entry.Length > 0).Distinct(StringComparer.Ordinal);

    /// <summary>The folder the shell is in.</summary>
    public required string Directory { get; init; }

    /// <summary>Whether <see cref="Directory"/> had anything scrubbed out of it.</summary>
    public required bool DirectoryWasAltered { get; init; }

    /// <summary>The shell's program and process id, such as <c>zsh (pid 4242)</c>.</summary>
    public required string Shell { get; init; }

    /// <summary>The app the shell runs in, such as Terminal or VS Code, or null when keypaste found none.</summary>
    public string? App { get; init; }

    /// <summary>Whether Deny is the default, because the shell runs in an editor an agent can type into.</summary>
    public bool DenyByDefault => App is { } app && _editors.Contains(app);

    /// <summary>The reference file's variable names and literals, each sanitized; empty outside reference-file mode.</summary>
    public IReadOnlyList<string> FileLines { get; init; } = [];

    /// <summary>The vault a folder's file releases the set from when it is not the vault the request named, sanitized; otherwise null.</summary>
    public string? ReleasedFrom { get; init; }

    /// <summary>Who is asking: the hook, and the app its shell runs in.</summary>
    public RequesterIdentity Identity { get; init; } = new(HookName, null);

    /// <summary>Builds the prompt for one shell's request.</summary>
    /// <param name="preview">The set's names.</param>
    /// <param name="directory">The folder the hook says the shell is in.</param>
    /// <param name="shell">The shell's program and id, as keypaste read them.</param>
    /// <param name="app">The app the shell runs in, or null.</param>
    /// <returns>A prompt safe for any channel to render.</returns>
    public static ShellLoadPrompt For(EnvPreview preview, string directory, string shell, string? app)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(shell);

        var shownDirectory = DisplayTextSanitizer.Sanitize(
            directory.Replace('\n', '\0').Replace('\r', '\0').Replace('\t', '\0'), MaximumDirectoryLength).Text;

        return new ShellLoadPrompt
        {
            Project = EntryNameSanitizer.Sanitize(preview.Project).Text,
            Stage = EntryNameSanitizer.Sanitize(preview.Profile).Text,
            Keys = preview.Keys,
            Entries = [.. preview.Keys.Select((key, i) => i < preview.Sources.Count ? EntryName.Shown(preview.Sources[i].Entry) : string.Empty)],
            Directory = shownDirectory,
            DirectoryWasAltered = !string.Equals(shownDirectory, directory, StringComparison.Ordinal),
            Shell = DisplayTextSanitizer.Sanitize(shell, DisplayTextSanitizer.MaximumLength).Text,
            App = app,
            Identity = RequesterIdentity.Current(HookName) with { App = app },
        };
    }
}
