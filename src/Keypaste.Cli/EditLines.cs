using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Editing;
using Keypaste.Messages.Requests;

namespace Keypaste.Cli;

/// <summary>How a verb that edits items reports a refused edit, and what it checks an edit against.</summary>
internal static class EditLines
{
    /// <summary>Prints the refusal after the verb and returns its exit code.</summary>
    internal static int Refuse(CliContext context, string verb, EditRefusal refusal)
    {
        context.Refuse($"keypaste {verb}: {refusal.Reason}");

        foreach (var line in refusal.Then)
        {
            context.Stderr.WriteLine(line);
        }

        return ExitOf(refusal.Kind);
    }

    internal static int ExitOf(EditRefusalKind kind) => kind switch
    {
        EditRefusalKind.NotFound => ExitCode.NotFound,
        EditRefusalKind.Conflict => ExitCode.InternalError,
        _ => ExitCode.UsageError,
    };

    /// <summary>Whether a refusal's audit method is a person's no or a rule's, which exits <see cref="ExitCode.Refused"/>.</summary>
    /// <remarks>A cooldown repeats a Deny given a moment ago; silence, a busy prompt and a failure are not refusals, and keep their own codes.</remarks>
    internal static bool IsRefusal(AuditMethod method) =>
        method is AuditMethod.Prompt or AuditMethod.Cooldown or AuditMethod.Blocked or AuditMethod.NameDenied;

    /// <summary>A question's line: the blue prompt mark, then the words.</summary>
    internal static string Ask(CliContext context, string words) =>
        $"{context.ConsoleStyle.Paint(context.Stderr, Tone.Accent, context.ConsoleStyle.Glyph(context.Stderr, Mark.Prompt))} {words}";

    /// <summary>The facts above a question, in one box.</summary>
    internal static void Box(CliContext context, IReadOnlyList<string> lines)
    {
        var unicode = context.Stderr.Encoding.CodePage is 65001 or 1200 or 1201;

        for (var i = 0; i < lines.Count; i++)
        {
            var corner = !unicode ? "|" : lines.Count == 1 ? "─" : i == 0 ? "┌" : i == lines.Count - 1 ? "└" : "│";
            context.Stderr.WriteLine($"{corner} {lines[i]}");
        }
    }

    /// <summary>This computer's settings and the time, which a tag change is judged by.</summary>
    internal static EditScene Scene(CliContext context) =>
        new(context.Clock.GetUtcNow());

    /// <summary>Prints an item verb's done line, <c>  ✓ &lt;what&gt; · &lt;detail&gt;</c>, leaving out each detail that is null.</summary>
    /// <returns>Success.</returns>
    internal static int Done(CliContext context, string what, params string?[] details)
    {
        var style = context.ConsoleStyle;
        var mark = style.Paint(context.Stderr, Tone.Success, style.Glyph(context.Stderr, Mark.Done));
        var dot = $" {style.Glyph(context.Stderr, Mark.Dot)} ";

        context.Stderr.WriteLine(string.Join(dot, new[] { $"  {mark} {what}" }.Concat(details.OfType<string>())));
        return ExitCode.Success;
    }

    /// <summary>What a done line says history keeps, or null when the edit left no earlier version, which <see cref="Output.EditJson"/> says instead.</summary>
    internal static string? Kept(EditDone done, string kept) => done.HistoryDropped ? null : kept;

    /// <summary>What a question says becomes of the value it takes: <paramref name="kept"/>, unless the vault's history limits won't keep it.</summary>
    internal static string Fate(Vault vault, EntryName item, string kept) =>
        vault.KeepsNextRevision(item) ? kept : HistoryWords.WontKeepSentence;

    /// <summary>An item's path as a terminal may print it.</summary>
    internal static string Shown(string path) => EntryNameSanitizer.SanitizePath(path).Text;

    /// <summary>A field's or an attachment's name as a terminal may print it.</summary>
    internal static string Named(string name) => EntryNameSanitizer.Sanitize(name).Text;

    /// <summary>Whether a person answered yes to a question asked on the terminal.</summary>
    internal static bool Confirmed(string? answer) =>
        answer is not null && (answer.Trim().StartsWith('y') || answer.Trim().StartsWith('Y'));
}
