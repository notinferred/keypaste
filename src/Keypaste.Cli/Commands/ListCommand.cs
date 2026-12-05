using System.CommandLine;
using Keypaste.Cli.Output;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>Lists the vault, or finds items in it: <c>keypaste ls [text]</c>.</summary>
/// <remarks>
/// <para>
/// With text, Core finds each word separately in titles, group paths, usernames, URLs and an item's own tags and reads no
/// password, note or protected field. Items are listed by path, never by how well they matched, so a script's order is stable. A row names which of the username and URL matched, in the app's fixed words, and never the value it
/// matched in, and names each tag that matched, since a tag is a label; nothing echoes the text back.
/// </para>
/// <para>
/// Names only — never a username, never a password. The tree is drawn with spaces and slashes
/// rather than box-drawing characters, so the output stays ASCII and survives every terminal,
/// code page and CI log. <c>--flat</c> is the machine-readable form and matches the shape of
/// <c>keepassxc-cli ls -R -f</c>.
/// </para>
/// <para>
/// <b>Every name goes through <see cref="EntryNameSanitizer"/> before it is drawn.</b> Titles and
/// group paths are attacker-reachable — anything with write access to the vault chooses them, which
/// includes KeePassXC and a vault shared with a teammate — and the sanitizer's own documentation
/// names a listing as what <see cref="SanitizedName.WasAltered"/> is for. A KDBX title cannot carry
/// a C0 control character (the format stores it in XML, and U+001B is not a legal XML 1.0
/// character), so the threat here is not a repainted terminal: it is a name that reads as something
/// it is not, through a bidi override or an invisible code point.
/// </para>
/// <para>
/// <b>The mark and the note appear only when something was actually altered</b>, so a vault of
/// ordinary names prints them as stored, with no mark and no note. <c>--flat</c> never takes the mark, because
/// it is the form something else parses; it is told on stderr instead, which a parser does not read.
/// A scrubbed row is still listed, because keypaste does not get to pretend the vault holds
/// something other than what KeePassXC shows (SECURITY.md law 14).
/// </para>
/// <para>
/// <b>The recycle bin is the one thing this listing leaves out, and it is not concealment.</b> A
/// deleted entry is on a surface that names it as deleted — <see cref="Core.Vault.ReadRecycled"/>,
/// which reports what can be recovered and where each entry came from — rather than mixed back in
/// with the live ones, where it would read as a credential somebody still uses. KeePassXC shows
/// the bin as an ordinary group, so the two disagree about that group and about nothing else; a
/// row this listing does print is still exactly what the vault holds. keypaste's own groups
/// (<see cref="ReservedGroups"/>) are left out on the same terms: they hold its records, not secrets.
/// </para>
/// </remarks>
internal static class ListCommand
{
    /// <summary>The mark put in front of a row whose displayed name is not what the vault holds.</summary>
    private const string _alteredMark = "?";

    /// <summary>How deep a path may be before segments are dropped.</summary>
    /// <remarks>
    /// Well above <see cref="EntryNameSanitizer.SanitizePath"/>'s default. This is a listing of the
    /// reader's own vault, where silently dropping a real group would be the worse failure; the cap
    /// is here to bound one absurd name, not to trim ordinary ones.
    /// </remarks>
    private const int _displayDepth = 32;

    /// <summary>The longest path drawn: generous, because this lists the reader's own vault and cutting a real name is the worse failure.</summary>
    private const int _displayLength = 512;

    private static readonly Argument<string?> _text = Syntax.Optional("text", "find items by title, group, username, website or tag; quote words that go together");

    /// <summary>The words after the first, which only a missing pair of quotes puts there.</summary>
    private static readonly Argument<string[]> _unquoted = new("unquoted") { Arity = ArgumentArity.ZeroOrMore, Hidden = true };

    private static readonly Option<bool> _flat = Syntax.Flag("--flat", "one path per line, without the tree");

    internal static CliVerb Command { get; } = new("ls", "list groups and items, or find items with text", Execute)
    {
        _text, _unquoted, _flat, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        if (line.GetValue(_unquoted) is { Length: > 0 })
        {
            context.Stderr.WriteLine("keypaste ls: expected one text to look for; quote words that go together");
            return CliApp.ExitUsageError;
        }

        var query = line.GetValue(_text);
        if (query is not null && string.IsNullOrWhiteSpace(query))
        {
            context.Stderr.WriteLine("keypaste ls: the text cannot be empty; ls with no text lists every item");
            return CliApp.ExitUsageError;
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            context.Stderr.WriteLine($"keypaste ls: {locateError}");
            return CliApp.ExitUsageError;
        }

        var flat = line.GetValue(_flat);
        var json = line.GetValue(CliOptions.Json);

        return VaultSession.Open(path, line, context, vault =>
        {
            if (query is not null)
            {
                return Find(context, vault, query, flat, json);
            }

            // Groups and entries are collected separately because a group holding no entries is
            // invisible in an entry listing, and KeePassXC lists it.
            var groups = vault.ReadGroupPaths();
            var entries = vault.ReadEntries();

            if (json)
            {
                WriteJson(groups, entries, context);
                return CliApp.ExitSuccess;
            }

            List<string> paths = [];
            foreach (var group in groups)
            {
                paths.Add(group + "/");
            }

            foreach (var entry in entries)
            {
                paths.Add(entry.Path);
            }

            // Sorted on the stored name rather than the drawn one, so the order is the vault's and
            // two names that scrub to the same text keep a stable relative position.
            paths.Sort(StringComparer.Ordinal);

            var rows = new List<(string Text, bool Altered)>(paths.Count);
            var anyAltered = false;

            foreach (var item in paths)
            {
                var row = Safe(item);
                rows.Add(row);
                anyAltered |= row.Altered;
            }

            foreach (var (text, altered) in rows)
            {
                var body = flat ? text : Indent(text);

                context.Stdout.WriteLine(
                    flat || !anyAltered ? body : (altered ? _alteredMark : " ") + " " + body);
            }

            if (anyAltered)
            {
                context.Stderr.WriteLine(flat
                    ? "note: a displayed name is not what the vault holds. Run without --flat to see which."
                    : $"{_alteredMark}  the displayed name is not what the vault holds.");
            }

            return CliApp.ExitSuccess;
        });
    }

    /// <summary>The items that match the text, sorted by path rather than score so scripts get a stable order, each with why it matched.</summary>
    private static int Find(CliContext context, Vault vault, string query, bool flat, bool json)
    {
        var matches = vault.Search(query)
            .Select(match => (Path: PathOf(match.Name), Match: match))
            .OrderBy(found => found.Path, StringComparer.Ordinal)
            .ToList();

        if (json)
        {
            CliJson.WriteArray(context.Stdout, matches, (writer, found) =>
            {
                writer.WriteString("type", "entry");
                writer.WriteString("path", found.Path);
                writer.WriteString("group", found.Match.Name.GroupPath);
                writer.WriteString("title", found.Match.Name.Title);
                writer.WriteStartArray("matched");
                foreach (var field in Matched(found.Match.Fields))
                {
                    writer.WriteStringValue(field);
                }

                writer.WriteEndArray();
                writer.WriteStartArray("tags");
                foreach (var tag in found.Match.Tags)
                {
                    writer.WriteStringValue(tag);
                }

                writer.WriteEndArray();
            });

            return CliApp.ExitSuccess;
        }

        if (matches.Count == 0)
        {
            context.Stderr.WriteLine("no item matches");
            return CliApp.ExitSuccess;
        }

        var style = context.ConsoleStyle;
        var anyAltered = false;

        foreach (var (itemPath, match) in matches)
        {
            var (text, altered) = Safe(itemPath);
            anyAltered |= altered;

            if (flat)
            {
                context.Stdout.WriteLine(text);
                continue;
            }

            var tags = match.Tags.Select(tag => EntryNameSanitizer.Sanitize(tag)).ToList();
            anyAltered |= tags.Any(tag => tag.WasAltered);

            var why = Why(match.Fields, tags);
            context.Stdout.WriteLine(why.Length == 0 ? text : $"{text}  {style.Paint(context.Stdout, Tone.Muted, why)}");
        }

        if (anyAltered)
        {
            context.Stderr.WriteLine("note: a displayed name is not what the vault holds. Use --json to see it.");
        }

        return CliApp.ExitSuccess;
    }

    private static string PathOf(EntryName name) => name.GroupPath.Length == 0 ? name.Title : name.GroupPath + "/" + name.Title;

    private static IEnumerable<string> Matched(MatchedFields fields)
    {
        if (fields.HasFlag(MatchedFields.Title))
        {
            yield return "title";
        }

        if (fields.HasFlag(MatchedFields.GroupPath))
        {
            yield return "group";
        }

        if (fields.HasFlag(MatchedFields.Username))
        {
            yield return "username";
        }

        if (fields.HasFlag(MatchedFields.Url))
        {
            yield return "url";
        }

        if (fields.HasFlag(MatchedFields.Tag))
        {
            yield return "tag";
        }
    }

    /// <summary>The matched fields a row's path does not already show, in the app's words for them, then each tag that matched.</summary>
    private static string Why(MatchedFields fields, List<SanitizedName> tags)
    {
        List<string> parts = [];

        if (fields.HasFlag(MatchedFields.Username))
        {
            parts.Add("username");
        }

        if (fields.HasFlag(MatchedFields.Url))
        {
            parts.Add("URL");
        }

        if (tags.Count > 0)
        {
            parts.Add((tags.Count == 1 ? "tag " : "tags ") + string.Join(", ", tags.Select(tag => tag.Text)));
        }

        return string.Join(", ", parts);
    }

    /// <summary>The listing as one JSON array, in the text listing's order.</summary>
    /// <remarks>Raw names, not scrubbed ones: a parser needs what the vault holds, and the encoder escapes every control and non-ASCII character.</remarks>
    private static void WriteJson(IReadOnlyList<string> groups, IReadOnlyList<VaultEntry> entries, CliContext context)
    {
        var items = groups
            .Select(group => (Key: group + "/", Entry: (VaultEntry?)null, Path: group))
            .Concat(entries.Select(entry => (Key: entry.Path, Entry: (VaultEntry?)entry, entry.Path)))
            .OrderBy(item => item.Key, StringComparer.Ordinal);

        CliJson.WriteArray(context.Stdout, items, (json, item) =>
        {
            json.WriteString("type", item.Entry is null ? "group" : "entry");
            json.WriteString("path", item.Path);

            if (item.Entry is { } entry)
            {
                json.WriteString("group", entry.GroupPath);
                json.WriteString("title", entry.Title);
            }
        });
    }

    /// <summary>Scrubs one path for display, keeping the trailing slash that marks a group.</summary>
    /// <remarks>
    /// The slash is removed before sanitizing and put back after, because an empty trailing segment
    /// is not something <see cref="EntryNameSanitizer.SanitizePath"/> should have to reason about.
    /// </remarks>
    internal static (string Text, bool Altered) Safe(string path)
    {
        var isGroup = path.EndsWith('/');
        var body = isGroup ? path[..^1] : path;

        var sanitized = EntryNameSanitizer.SanitizePath(
            body,
            maximumDepth: _displayDepth,
            maximumLength: _displayLength);

        return (isGroup ? sanitized.Text + "/" : sanitized.Text, sanitized.WasAltered);
    }

    private static string Indent(string path)
    {
        var trimmed = path.TrimEnd('/');
        var depth = 0;
        foreach (var c in trimmed)
        {
            if (c == '/')
            {
                depth++;
            }
        }

        var name = trimmed[(trimmed.LastIndexOf('/') + 1)..];
        return new string(' ', depth * 2) + name + (path.EndsWith('/') ? "/" : string.Empty);
    }
}
