using System.CommandLine;
using Keypaste.Cli.Output;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>Compares stages by name: <c>keypaste project diff [project] [&lt;stageA&gt; &lt;stageB&gt;]</c>.</summary>
/// <remarks>
/// Values are compared inside <see cref="EnvMatrix"/> and never printed: a key is missing from one
/// environment, unusable in one, or holds the value another environment holds. Two environments
/// holding different values is what environments are for, so it is not a difference.
/// </remarks>
internal static class ProjectDiffCommand
{
    private const int _keyColumn = 18;

    private static readonly Argument<string?> _first = Syntax.Optional("project", "the project, or the one this folder's sealed .env.keypaste names");
    private static readonly Argument<string?> _second = Syntax.Optional("stage", "a stage to compare");
    private static readonly Argument<string?> _third = Syntax.Optional("other", "the stage to compare it with");

    internal static CliVerb Command { get; } = new(
        "diff",
        "compare stages by name, never by value\n\n"
            + $"with no stages, compares {EnvProfileNames.Default} with every other stage.",
        Execute)
    {
        _first, _second, _third, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        string[] operands = [.. new[] { line.GetValue(_first), line.GetValue(_second), line.GetValue(_third) }.OfType<string>()];

        var named = operands.Length is 1 or 3 ? operands[0] : null;
        var pair = operands.Length >= 2 ? (A: operands[^2], B: operands[^1]) : ((string A, string B)?)null;

        if (pair is { } profiles
            && (!EnvProfileNames.IsValid(profiles.A, out var invalid) || !EnvProfileNames.IsValid(profiles.B, out invalid)))
        {
            return Fail(context, invalid);
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            return Fail(context, locateError);
        }

        if (!ProjectCommand.TryProject(context, named, out var given, out var folderFile, out var inferError))
        {
            return Fail(context, inferError);
        }

        return VaultSession.Open(path, line, context, vault =>
        {
            if (!ProjectCommand.TryVerified(context, path, vault, folderFile, given, out var project, out var unverified))
            {
                return Fail(context, unverified);
            }

            var matrix = EnvMatrix.Build(vault, project, context.Clock);

            if (matrix.Profiles.Count == 0)
            {
                context.Stderr.WriteLine($"keypaste project diff: no project '{project}'");
                return CliApp.ExitNotFound;
            }

            var names = matrix.Profiles.Select(profile => profile.Name).ToList();

            if (pair is { } asked)
            {
                if (new[] { asked.A, asked.B }.FirstOrDefault(profile => !names.Contains(profile, StringComparer.Ordinal)) is { } absent)
                {
                    context.Stderr.WriteLine($"keypaste project diff: '{project}' has no '{absent}' stage");
                    return CliApp.ExitNotFound;
                }

                if (line.GetValue(CliOptions.Json))
                {
                    WriteJson(context, project, matrix, [(asked.A, asked.B)]);
                    return CliApp.ExitSuccess;
                }

                Write(context, matrix, asked.A, asked.B);
                return CliApp.ExitSuccess;
            }

            // dev comes first when the project has it, which it need not.
            var first = names[0];

            if (line.GetValue(CliOptions.Json))
            {
                WriteJson(context, project, matrix, [.. names.Skip(1).Select(other => (first, other))]);
                return CliApp.ExitSuccess;
            }

            if (names.Count == 1)
            {
                context.Stdout.WriteLine($"  {Done(context)} '{Shown(project)}' has only the {first} stage");
                return CliApp.ExitSuccess;
            }

            foreach (var other in names.Skip(1))
            {
                context.Stdout.WriteLine(context.ConsoleStyle.Paint(
                    context.Stdout, Tone.Muted, $"  {first} {context.ConsoleStyle.Glyph(context.Stdout, Mark.Dot)} {other}"));
                Write(context, matrix, first, other);
            }

            return CliApp.ExitSuccess;
        });
    }

    private static void Write(CliContext context, EnvMatrix matrix, string a, string b)
    {
        var lines = EnvDiff.Compare(matrix, a, b);

        if (lines.Count == 0)
        {
            context.Stdout.WriteLine($"  {Done(context)} {a} and {b} have the same keys");
            return;
        }

        var style = context.ConsoleStyle;

        foreach (var difference in lines)
        {
            var (mark, tone, text) = difference.Kind switch
            {
                EnvDiffKind.Missing => ("-", Tone.Danger, $"missing in {difference.Profile}"),
                EnvDiffKind.Unusable => ("~", Tone.Accent, $"{Shown(difference.Detail ?? string.Empty)} in {difference.Profile}"),
                _ => ("=", Tone.Accent, $"same value in {difference.Profile} and {difference.Detail}"),
            };

            var key = EntryNameSanitizer.Sanitize(difference.Key, 512).Text;
            context.Stdout.WriteLine($"  {style.Paint(context.Stdout, tone, mark)} {key.PadRight(_keyColumn - 1)} {text}");
        }
    }

    /// <summary>Every difference of each pair as one array of objects, by name and never by value.</summary>
    private static void WriteJson(CliContext context, string project, EnvMatrix matrix, IReadOnlyList<(string A, string B)> pairs) =>
        CliJson.WriteArray(
            context.Stdout,
            pairs.SelectMany(pair => EnvDiff.Compare(matrix, pair.A, pair.B).Select(difference => (pair, difference))),
            (json, row) =>
            {
                json.WriteString("project", project);
                json.WriteString("stage", row.pair.A);
                json.WriteString("other", row.pair.B);
                json.WriteString("key", row.difference.Key);
                json.WriteString("kind", EditJson.Snake(row.difference.Kind.ToString()));
                json.WriteString("in", row.difference.Profile);

                if (row.difference.Kind == EnvDiffKind.SameValue)
                {
                    json.WriteString("same_as", row.difference.Detail);
                }
                else if (row.difference.Detail is { } why)
                {
                    json.WriteString("reason", why);
                }
            });

    private static string Done(CliContext context) =>
        context.ConsoleStyle.Paint(context.Stdout, Tone.Ok, context.ConsoleStyle.Glyph(context.Stdout, Mark.Done));

    private static string Shown(string text) => EntryNameSanitizer.SanitizeProse(text, 512).Text;

    private static int Fail(CliContext context, string message)
    {
        context.Stderr.WriteLine($"keypaste project diff: {message}");
        return CliApp.ExitUsageError;
    }
}
