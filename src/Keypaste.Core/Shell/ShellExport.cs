using System.Globalization;
using System.Text.Json;
using Keypaste.Core.Ipc;

namespace Keypaste.Core.Shell;

/// <summary>A variable the shell hook would not load, and why, never with its value.</summary>
/// <param name="Name">The variable's name.</param>
/// <param name="Why">keypaste's own words for why.</param>
public sealed record ShellRefusal(string Name, string Why);

/// <summary>
/// What the shell hook prints for a shell to apply: the variables it loads, the ones it unloads and the hook's state, as
/// code a POSIX shell or fish evaluates, or as JSON PowerShell reads as data.
/// </summary>
/// <remarks>
/// <para>
/// Every value is quoted so the shell reads it back byte for byte and runs nothing in it: single quotes with <c>'\''</c>
/// for zsh and bash, fish's single quotes with <c>\\</c> and <c>\'</c>, and JSON for PowerShell, which sets each value
/// with <c>[Environment]::SetEnvironmentVariable</c> and never evaluates text. A value holding NUL cannot be an environment
/// variable's, so it is refused rather than cut short.
/// </para>
/// <para>
/// A name that changes how the shell runs or finds programs is refused: loading <c>PATH</c>, a prompt, <c>IFS</c> or a
/// loader variable would let whoever writes the vault's variables run code in every later command (SECURITY.md law 13
/// puts the person's account outside protection, but not the vault's other writers). <c>keypaste run</c> can still pass
/// such a name to one command.
/// </para>
/// </remarks>
public static class ShellExport
{
    /// <summary>The names refused outright, compared ignoring case, since zsh ties <c>path</c> to <c>PATH</c> and Windows ignores case.</summary>
    public static IReadOnlyList<string> RefusedNames { get; } =
    [
        "PATH", "PROMPT_COMMAND", "PS0", "PS1", "PS2", "PS3", "PS4", "PROMPT", "RPROMPT", "IFS", "BASH_ENV", "ENV", "ZDOTDIR",
        "HOME", "SHELL", "NODE_OPTIONS", "PSModulePath",
    ];

    /// <summary>The prefixes refused, compared ignoring case: the dynamic loaders', fish's own variables and keypaste's.</summary>
    public static IReadOnlyList<string> RefusedPrefixes { get; } = ["LD_", "DYLD_", "fish_", "KEYPASTE_"];

    /// <summary>Whether the hook refuses to load a variable by its name.</summary>
    /// <param name="name">The name.</param>
    /// <param name="why">Why, when this returns true.</param>
    /// <returns>True when the name is refused or is not one a shell can hold.</returns>
    public static bool IsRefused(string name, out string why)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (!IsShellName(name))
        {
            why = "is not a name a shell variable can have";
            return true;
        }

        if (RefusedNames.Any(refused => string.Equals(refused, name, StringComparison.OrdinalIgnoreCase))
            || RefusedPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            why = "changes how the shell runs, so the hook never loads it";
            return true;
        }

        why = string.Empty;
        return false;
    }

    /// <summary>Splits a released set into what the hook loads and what it refuses.</summary>
    /// <param name="released">The variables the approver released.</param>
    /// <param name="refused">Each variable refused and why.</param>
    /// <returns>The variables to load, in the order given.</returns>
    public static IReadOnlyList<EnvVariable> Admit(IReadOnlyList<EnvVariable> released, out IReadOnlyList<ShellRefusal> refused)
    {
        ArgumentNullException.ThrowIfNull(released);

        var loaded = new List<EnvVariable>();
        var refusals = new List<ShellRefusal>();

        foreach (var variable in released)
        {
            if (IsRefused(variable.Key, out var why))
            {
                refusals.Add(new ShellRefusal(variable.Key, why));
            }
            else if (variable.IsFile)
            {
                // A file is served from memory only while a run lasts, and a shell has no end keypaste waits on (law 4).
                refusals.Add(new ShellRefusal(variable.Key, "is a file, which keypaste serves only while one command runs"));
            }
            else if (variable.Value.Contains('\0', StringComparison.Ordinal))
            {
                refusals.Add(new ShellRefusal(variable.Key, "holds a NUL character, which no environment variable can"));
            }
            else
            {
                loaded.Add(variable);
            }
        }

        refused = refusals;
        return loaded;
    }

    /// <summary>What a shell applies: the unloads first, restoring each earlier value, then the loads, then the hook's state.</summary>
    /// <param name="shell">The shell that applies it.</param>
    /// <param name="unload">The names loaded before, to unload.</param>
    /// <param name="load">The variables to load, each admitted by <see cref="Admit"/>.</param>
    /// <param name="state">The hook's state afterwards.</param>
    /// <param name="exported">The names whose value from before the hook was exported, so what is put back is too.</param>
    /// <returns>zsh, bash or fish code, or PowerShell's JSON.</returns>
    /// <exception cref="ArgumentException">A name or value <see cref="Admit"/> would refuse.</exception>
    public static string Script(ShellKind shell, IReadOnlyList<string> unload, IReadOnlyList<EnvVariable> load, HookState state, IReadOnlySet<string> exported)
    {
        ArgumentNullException.ThrowIfNull(exported);
        ArgumentNullException.ThrowIfNull(unload);
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(state);

        foreach (var name in unload.Concat(load.Select(variable => variable.Key)))
        {
            if (IsRefused(name, out var why))
            {
                throw new ArgumentException($"{name} {why}", nameof(load));
            }
        }

        if (load.Any(variable => variable.Value.Contains('\0', StringComparison.Ordinal)))
        {
            throw new ArgumentException("a value holds NUL", nameof(load));
        }

        return shell switch
        {
            ShellKind.Zsh or ShellKind.Bash => Posix(unload, load, state, exported),
            ShellKind.Fish => Fish(unload, load, state, exported),
            ShellKind.PowerShell => Json(unload, load, state),
            _ => throw new ArgumentOutOfRangeException(nameof(shell), shell, "not a shell the hook supports"),
        };
    }

    /// <summary>Text as one zsh or bash word that expands to nothing: single quotes, each <c>'</c> as <c>'\''</c>.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The quoted word.</returns>
    public static string PosixQuoted(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return "'" + text.Replace("'", @"'\''", StringComparison.Ordinal) + "'";
    }

    /// <summary>Text as one fish word that expands to nothing: single quotes, with <c>\</c> and <c>'</c> escaped.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The quoted word.</returns>
    public static string FishQuoted(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return "'" + text.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("'", @"\'", StringComparison.Ordinal) + "'";
    }

    /// <summary>Text as one PowerShell single-quoted string, doubling every quote PowerShell ends one with, typographic ones included.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The quoted string.</returns>
    public static string PowerShellQuoted(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var quoted = new StringBuilder("'");

        foreach (var c in text)
        {
            if (c is '\'' or '‘' or '’' or '‚' or '‛')
            {
                quoted.Append(c);
            }

            quoted.Append(c);
        }

        return quoted.Append('\'').ToString();
    }

    private static bool IsShellName(string name) =>
        name.Length > 0
        && (char.IsAsciiLetter(name[0]) || name[0] == '_')
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static string Posix(IReadOnlyList<string> unload, IReadOnlyList<EnvVariable> load, HookState state, IReadOnlySet<string> exported)
    {
        var script = new StringBuilder();

        foreach (var name in unload)
        {
            var earlier = HookState.EarlierPrefix + name;
            script.Append(CultureInfo.InvariantCulture, $"unset {name}; if [ -n \"${{{earlier}+x}}\" ]; then {(exported.Contains(name) ? "export " : string.Empty)}{name}=\"${earlier}\"; unset {earlier}; fi\n");
        }

        foreach (var variable in load)
        {
            var name = variable.Key;
            var earlier = HookState.EarlierPrefix + name;
            script.Append(CultureInfo.InvariantCulture, $"if [ -n \"${{{name}+x}}\" ] && [ -z \"${{{earlier}+x}}\" ]; then {(exported.Contains(name) ? "export " : string.Empty)}{earlier}=\"${name}\"; fi; ")
                .Append(CultureInfo.InvariantCulture, $"export {name}={PosixQuoted(variable.Value)}\n");
        }

        script.Append(CultureInfo.InvariantCulture, $"export {HookState.EnvironmentVariable}={PosixQuoted(state.Encode())}\n")
            .Append(CultureInfo.InvariantCulture, $"_KEYPASTE_FOLDER={PosixQuoted(state.Folder is null ? string.Empty : "1")}\n")
            .Append(CultureInfo.InvariantCulture, $"_KEYPASTE_LOADED={PosixQuoted(string.Join(' ', state.Loaded))}\n");

        return script.ToString();
    }

    private static string Fish(IReadOnlyList<string> unload, IReadOnlyList<EnvVariable> load, HookState state, IReadOnlySet<string> exported)
    {
        var script = new StringBuilder();

        foreach (var name in unload)
        {
            var earlier = HookState.EarlierPrefix + name;
            script.Append(CultureInfo.InvariantCulture, $"set -e -g {name}; if set -q {earlier}; set {(exported.Contains(name) ? "-gx" : "-gu")} {name} ${earlier}; set -e -g {earlier}; end\n");
        }

        foreach (var variable in load)
        {
            var name = variable.Key;
            var earlier = HookState.EarlierPrefix + name;
            script.Append(CultureInfo.InvariantCulture, $"if set -q {name}; and not set -q {earlier}; set {(exported.Contains(name) ? "-gx" : "-gu")} {earlier} ${name}; end; ")
                .Append(CultureInfo.InvariantCulture, $"set -gx {name} {FishQuoted(variable.Value)}\n");
        }

        script.Append(CultureInfo.InvariantCulture, $"set -gx {HookState.EnvironmentVariable} {FishQuoted(state.Encode())}\n")
            .Append(CultureInfo.InvariantCulture, $"set -gu _KEYPASTE_FOLDER {FishQuoted(state.Folder is null ? string.Empty : "1")}\n")
            .Append("set -gu _KEYPASTE_LOADED");

        foreach (var name in state.Loaded)
        {
            script.Append(' ').Append(name);
        }

        return script.Append('\n').ToString();
    }

    private static string Json(IReadOnlyList<string> unload, IReadOnlyList<EnvVariable> load, HookState state)
    {
        using var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("state", state.Encode());
            writer.WriteBoolean("folder", state.Folder is not null);
            writer.WriteStartArray("unset");

            foreach (var name in unload)
            {
                writer.WriteStringValue(name);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("set");

            foreach (var variable in load)
            {
                writer.WriteStartObject();
                writer.WriteString("n", variable.Key);
                writer.WriteString("v", variable.Value);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        // The default encoder writes every non-ASCII character and every quote as \uXXXX, so the line is ASCII whatever the console's code page.
        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }
}
