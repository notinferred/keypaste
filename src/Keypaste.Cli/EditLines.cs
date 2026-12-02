using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Editing;

namespace Keypaste.Cli;

/// <summary>How a verb that edits items reports a refused edit, and what it checks an edit against.</summary>
internal static class EditLines
{
    /// <summary>Prints the refusal after the verb and returns its exit code.</summary>
    internal static int Refuse(CliContext context, string verb, EditRefusal refusal)
    {
        context.Stderr.WriteLine($"keypaste {verb}: {refusal.Reason}");

        foreach (var line in refusal.Then)
        {
            context.Stderr.WriteLine(line);
        }

        return ExitOf(refusal.Kind);
    }

    internal static int ExitOf(EditRefusalKind kind) => kind switch
    {
        EditRefusalKind.NotFound => CliApp.ExitNotFound,
        EditRefusalKind.Conflict => CliApp.ExitInternalError,
        _ => CliApp.ExitUsageError,
    };

    /// <summary>This computer's settings and the time, which a tag change is judged by.</summary>
    internal static EditScene Scene(CliContext context) =>
        new(context.Clock.GetUtcNow());

    /// <summary>Prints an item verb's done line, <c>  ✓ &lt;what&gt; · &lt;detail&gt;</c>, leaving out each detail that is null.</summary>
    /// <returns>Success.</returns>
    internal static int Done(CliContext context, string what, params string?[] details)
    {
        var style = context.ConsoleStyle;
        var mark = style.Paint(context.Stderr, Tone.Ok, style.Glyph(context.Stderr, Mark.Done));
        var dot = $" {style.Glyph(context.Stderr, Mark.Dot)} ";

        context.Stderr.WriteLine(string.Join(dot, new[] { $"  {mark} {what}" }.Concat(details.OfType<string>())));
        return CliApp.ExitSuccess;
    }

    /// <summary>An item's path as a terminal may print it.</summary>
    internal static string Shown(string path) => EntryNameSanitizer.SanitizePath(path).Text;

    /// <summary>A field's or an attachment's name as a terminal may print it.</summary>
    internal static string Named(string name) => EntryNameSanitizer.Sanitize(name).Text;

    /// <summary>Whether a person answered yes to a question asked on the terminal.</summary>
    internal static bool Confirmed(string? answer) =>
        answer is not null && (answer.Trim().StartsWith('y') || answer.Trim().StartsWith('Y'));
}
