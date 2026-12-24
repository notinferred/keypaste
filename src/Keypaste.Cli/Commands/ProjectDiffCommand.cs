using System.CommandLine;
using Keypaste.Cli.Output;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>Compares stages by name: <c>keypaste project diff [project] [&lt;stageA&gt; &lt;stageB&gt;]</c>.</summary>
/// <remarks>
/// Values are compared where the vault is open and never printed: a key is missing from one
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

        return OwnerProjects.Read("diff", path, line, context, new ProjectQuestion(given, Compares: true) { Stages = pair }, folderFile, reading =>
        {
            if (reading.Projects is not [var listing])
            {
                context.Refuse($"keypaste project diff: no project '{given}'");
                return ExitCode.NotFound;
            }

            var project = listing.Name;

            if (pair is { } asked
                && new[] { asked.A, asked.B }.FirstOrDefault(stage => listing.Environments.All(held => !string.Equals(held.Name, stage, StringComparison.Ordinal))) is { } absent)
            {
                context.Refuse($"keypaste project diff: '{project}' has no '{absent}' stage");
                return ExitCode.NotFound;
            }

            if (line.GetValue(CliOptions.Json))
            {
                WriteJson(context, project, reading.Comparisons);
                return ExitCode.Success;
            }

            if (reading.Comparisons.Count == 0)
            {
                context.Stdout.WriteLine($"  {Done(context)} '{Shown(project)}' has only the {listing.Environments[0].Name} stage");
                return ExitCode.Success;
            }

            foreach (var comparison in reading.Comparisons)
            {
                if (pair is null)
                {
                    context.Stdout.WriteLine(context.ConsoleStyle.Paint(
                        context.Stdout, Tone.Muted, $"  {comparison.A} {context.ConsoleStyle.Glyph(context.Stdout, Mark.Dot)} {comparison.B}"));
                }

                Write(context, comparison);
            }

            return ExitCode.Success;
        });
    }

    private static void Write(CliContext context, StageComparison comparison)
    {
        if (comparison.Lines.Count == 0)
        {
            context.Stdout.WriteLine($"  {Done(context)} {comparison.A} and {comparison.B} have the same keys");
            return;
        }

        var style = context.ConsoleStyle;

        foreach (var difference in comparison.Lines)
        {
            var (mark, tone, text) = difference.Kind switch
            {
                EnvDiffKind.Missing => ("-", Tone.Danger, $"missing in {difference.Profile}"),
                EnvDiffKind.Unusable => ("~", Tone.Warn, $"{Shown(difference.Detail ?? string.Empty)} in {difference.Profile}"),
                _ => ("=", Tone.Warn, $"same value in {difference.Profile} and {difference.Detail}"),
            };

            var key = EntryNameSanitizer.Sanitize(difference.Key, 512).Text;
            context.Stdout.WriteLine($"  {style.Paint(context.Stdout, tone, mark)} {key.PadRight(_keyColumn - 1)} {text}");
        }
    }

    /// <summary>Every difference of each pair as one array of objects, by name and never by value.</summary>
    private static void WriteJson(CliContext context, string project, IReadOnlyList<StageComparison> comparisons) =>
        CliJson.WriteArray(
            context.Stdout,
            comparisons.SelectMany(pair => pair.Lines.Select(difference => (pair, difference))),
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
        context.ConsoleStyle.Paint(context.Stdout, Tone.Success, context.ConsoleStyle.Glyph(context.Stdout, Mark.Done));

    private static string Shown(string text) => EntryNameSanitizer.SanitizeProse(text, 512).Text;

    private static int Fail(CliContext context, string message)
    {
        context.Refuse($"keypaste project diff: {message}");
        return ExitCode.UsageError;
    }
}
