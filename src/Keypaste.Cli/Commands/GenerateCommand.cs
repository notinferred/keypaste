using System.CommandLine;
using System.Globalization;
using Keypaste.Core;

namespace Keypaste.Cli.Commands;

/// <summary>
/// <c>keypaste generate</c>: prints a password, or a passphrase with <c>--words N</c>, and stores nothing.
/// </summary>
/// <remarks>
/// <para>
/// <b>This is the one verb whose output is a fresh secret on stdout, and the exception is argued rather than assumed.</b>
/// Everywhere else keypaste refuses to print a secret without <c>--reveal</c>, because stdout is shell history,
/// scrollback and CI logs. Here no vault holds the value, so there is nothing for that rule to protect, and printing it
/// is the whole of what the verb was asked to do: a passphrase for a share travels to another person by a second
/// channel, and a password is tried here, with the same flags and default as <c>set --generate</c>, before a recipe is
/// used on an item.
/// </para>
/// <para>
/// <b>It opens no vault.</b> No <c>--vault</c>, no master-password prompt, no audit record, and nothing read from disk:
/// the word list is embedded. So it works before a vault exists.
/// </para>
/// </remarks>
internal static class GenerateCommand
{
    internal static CliVerb Command { get; } = new(
        "generate",
        "print a password, or a passphrase with --words; it is not stored\n\n"
            + string.Format(
                CultureInfo.InvariantCulture,
                "the password is {0} characters of letters, digits and symbols unless the flags below shape it. --rules "
                    + "takes a site's passwordrules, and --site the rules Apple's password-manager-resources lists for it, "
                    + "bundled with keypaste. --words gives {1} to {2} words from the {3} of {4:N0}, about {5:F1} bits each. "
                    + "it goes to stdout and is not stored; to keep one, use `keypaste set <item> --generate` with the same "
                    + "flags.",
                PasswordGenerator.DefaultLength,
                PasswordGenerator.MinimumWords,
                PasswordGenerator.MaximumWords,
                WordList.Provenance,
                WordList.Count,
                WordList.BitsPerWord),
        Execute)
    {
        GenerateOption.Listed.Shaping,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(context);

        if (!GenerateOption.Listed.TryShape(line, out var recipe, out var error))
        {
            context.Stderr.WriteLine($"keypaste generate: {error}");
            return CliApp.ExitUsageError;
        }

        using var buffer = new SecretBuffer();
        PasswordGenerator.Append(recipe, buffer);

        // The value, and nothing else, so `keypaste generate > file` holds exactly it. What it is made of goes to stderr,
        // where a person reading the terminal sees it and a redirect does not.
        context.Stdout.WriteLine(new string(buffer.Value));

        var source = recipe.Kind == SecretRecipeKind.Words
            ? string.Format(CultureInfo.InvariantCulture, " from the {0} of {1:N0}", WordList.Provenance, WordList.Count)
            : string.Empty;
        context.Stderr.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "{0}{1}, about {2:F0} bits. Nothing was stored.",
            recipe.Describe("password"),
            source,
            recipe.Bits));

        return CliApp.ExitSuccess;
    }
}
