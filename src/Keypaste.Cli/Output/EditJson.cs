using System.Text;
using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Requests;

namespace Keypaste.Cli.Output;

/// <summary>What every write ends with: the note its history needs, and for <c>--json</c> one object on stdout saying what was done, by name, never a value.</summary>
internal static class EditJson
{
    /// <summary>Says on stderr when an edit left no earlier version, and prints the edit's object when the line asked for <c>--json</c>.</summary>
    /// <param name="context">Where it goes.</param>
    /// <param name="json">Whether the line asked for it.</param>
    /// <param name="done">What the edit did.</param>
    /// <param name="exit">The verb's exit code; nothing is printed unless it is success.</param>
    /// <param name="project">The project a project verb wrote, or null.</param>
    /// <param name="stage">The stage a project verb wrote, or null.</param>
    /// <returns><paramref name="exit"/>.</returns>
    internal static int Write(CliContext context, bool json, EditDone done, int exit, string? project = null, string? stage = null)
    {
        if (done.HistoryNote is { } note)
        {
            context.Stderr.WriteLine(note);
        }

        if (!json || exit != ExitCode.Success)
        {
            return exit;
        }

        CliJson.WriteObject(context.Stdout, writer =>
        {
            writer.WriteString("action", TerminalEdit.VerbOf(done.Action));
            writer.WriteString("outcome", Snake(done.Outcome.ToString()));
            writer.WriteString("item", done.Item);

            if (project is not null)
            {
                writer.WriteString("project", project);
            }

            if (stage is not null)
            {
                writer.WriteString("stage", stage);
            }

            if (done.Size is { } size)
            {
                writer.WriteNumber("size", size);
            }

            if (done.Entry is { } entry)
            {
                writer.WriteString("entry", PathOf(entry));
            }

            writer.WriteStartArray("names");
            foreach (var name in done.Names)
            {
                writer.WriteStringValue(name);
            }

            writer.WriteEndArray();

            writer.WriteStartArray("variables");
            foreach (var key in done.Keys)
            {
                writer.WriteStartObject();
                writer.WriteString("name", key.Key);
                writer.WriteString("change", Snake(key.Change.ToString()));
                writer.WriteString("item", PathOf(key.Entry));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });

        return exit;
    }

    /// <summary>Prints one object of a write that is not an item edit, when the line asked for <c>--json</c>.</summary>
    /// <returns><paramref name="exit"/>.</returns>
    internal static int Write(CliContext context, bool json, int exit, Action<Utf8JsonWriter> write)
    {
        if (json && exit == ExitCode.Success)
        {
            CliJson.WriteObject(context.Stdout, write);
        }

        return exit;
    }

    /// <summary>An item's path as a person types it.</summary>
    private static string PathOf(EntryName name) => name.GroupPath.Length == 0 ? name.Title : name.GroupPath + "/" + name.Title;

    /// <summary>An enum member's name as a snake_case key's value, such as <c>fields_set</c>.</summary>
    internal static string Snake(string pascal)
    {
        var text = new StringBuilder(pascal.Length + 4);

        for (var i = 0; i < pascal.Length; i++)
        {
            if (char.IsUpper(pascal[i]) && i > 0)
            {
                text.Append('_');
            }

            text.Append(char.ToLowerInvariant(pascal[i]));
        }

        return text.ToString();
    }
}
