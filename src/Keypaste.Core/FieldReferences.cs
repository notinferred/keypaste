using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Keypaste.Core;

/// <summary>Where a field's whole-value reference leads: an item, by its UUID, and one of its fields.</summary>
/// <param name="Item">The item's UUID as upper-case hex.</param>
/// <param name="Field">The field as a request names it: <c>title</c>, <c>username</c>, <c>password</c>, <c>url</c>, <c>notes</c> or a custom field's name.</param>
public sealed record ReferenceTarget(string Item, string Field);

/// <summary>
/// A field whose whole value is a reference: KeePass's <c>{REF:&lt;field&gt;@I:&lt;UUID&gt;}</c> to a standard field, or keypaste's
/// <c>kp:///</c> item reference to a custom one, which KeePass apps show as text.
/// </summary>
/// <remarks>
/// keypaste writes a reference by UUID, KeePassXC's form, which both KeePass apps match exactly. A reference by title or text names no one
/// item in both apps alike, and anyone can write a <c>kp:///</c> without a UUID by guessing a name, so each is read as a reference keypaste does not follow. KeePass's <c>O</c> only searches, so it is never a wanted field.
/// </remarks>
public static partial class FieldReferences
{
    /// <summary>The longest chain of references followed, KeePassXC's own limit.</summary>
    public const int MaximumDepth = 10;

    private const string _opening = "{REF:";
    private const string _wantedFields = "TUPANItupani";
    private const string _textFields = "TUPANOtupano";
    private const int _uuidLength = 32;

    private static readonly SearchValues<char> _spaces = SearchValues.Create(" \t\r\n");
    private static readonly SearchValues<char> _hex = SearchValues.Create("0123456789abcdefABCDEF");

    /// <summary>Whether a value is, as a whole, a reference: any <c>{REF:…}</c> KeePass reads, or a <c>kp://</c> reference.</summary>
    /// <param name="value">The value as stored.</param>
    /// <returns>True for a reference, followable or not; a value that holds one among other text is not one.</returns>
    public static bool IsReference(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return KeePassPattern().IsMatch(value) || (value.StartsWith(KpReferences.Scheme, StringComparison.Ordinal) && KpReferences.TryParseAny(value, anyField: true, out _, out _));
    }

    /// <summary>Whether <see cref="IsReference"/> may take a value for one, told from how it begins, so a secret is looked at without being made a string.</summary>
    /// <param name="value">The value.</param>
    /// <returns><see langword="false"/> only when it is none.</returns>
    internal static bool MayBeReference(ReadOnlySpan<char> value) =>
        value.StartsWith(_opening, StringComparison.OrdinalIgnoreCase) || value.StartsWith(KpReferences.Scheme, StringComparison.Ordinal);

    /// <summary>Where a whole-value reference leads, when keypaste follows it.</summary>
    /// <param name="value">The value as stored.</param>
    /// <param name="target">The target, when this returns true.</param>
    /// <returns>
    /// True for a <c>{REF:&lt;T|U|P|A|N&gt;@I:&lt;UUID&gt;}</c> and for a <c>kp:///</c> item reference with its item's UUID; false for any other
    /// value, a reference that names its item by title, text or path and a reference to a project's variable included.
    /// </returns>
    public static bool TryTarget(string value, [NotNullWhen(true)] out ReferenceTarget? target)
    {
        ArgumentNullException.ThrowIfNull(value);

        target = null;

        if (ByUuid().Match(value) is { Success: true } match)
        {
            var field = match.Groups[1].Value[0] switch
            {
                'T' or 't' => "title",
                'U' or 'u' => "username",
                'P' or 'p' => "password",
                'A' or 'a' => "url",
                _ => "notes",
            };

            target = new ReferenceTarget(KpReferences.UpperHex(match.Groups[2].Value), field);
            return true;
        }

        if (value.StartsWith(KpReferences.Scheme, StringComparison.Ordinal) && KpReferences.TryParseAny(value, anyField: true, out var parsed, out _) && parsed is EntryReference { Item: { } item } entry)
        {
            target = new ReferenceTarget(item, entry.Field);
            return true;
        }

        return false;
    }

    /// <summary>Why a value a person sets can't be kept, completing a sentence about its field, or null: a <c>kp://</c> reference without its item's UUID, which nothing follows.</summary>
    /// <param name="value">The value.</param>
    internal static string? Unkept(string value) =>
        Internal.KeePassInterop.AsSaved(value) is var kept && kept.StartsWith(KpReferences.Scheme, StringComparison.Ordinal) && IsReference(kept) && !TryTarget(kept, out _)
            ? "is given a kp:// reference without its item's ID, which keypaste doesn't follow; link the field in the app, or write kp:///<group>/<title>?id=<UUID>#<field>"
            : null;

    /// <summary>
    /// The value a Reference field keeps to name another item's field: KeePass's <c>{REF:…@I:…}</c> for a standard field, and a
    /// <c>kp:///</c> item reference with the item's UUID for a custom one.
    /// </summary>
    /// <param name="item">The item, with the UUID it has.</param>
    /// <param name="field">The field as a request names it: <c>title</c>, <c>username</c>, <c>password</c>, <c>url</c>, <c>notes</c> or a custom field's name.</param>
    /// <returns>The reference.</returns>
    /// <exception cref="ArgumentException">The item carries no UUID, or the field is neither a standard field nor one a reference names.</exception>
    public static string To(EntryName item, string field)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(field);

        if (item.Uuid is not { Length: _uuidLength } uuid || uuid.AsSpan().ContainsAnyExcept(_hex))
        {
            throw new ArgumentException("a reference names its item by UUID", nameof(item));
        }

        var wanted = field switch
        {
            "title" => 'T',
            "username" => 'U',
            "password" => 'P',
            "url" => 'A',
            "notes" => 'N',
            _ => (char?)null,
        };

        if (wanted is { } code)
        {
            return $"{_opening}{code}@I:{KpReferences.UpperHex(uuid)}}}";
        }

        if (!CredentialFields.IsAgentCustom(field))
        {
            throw new ArgumentException($"'{field}' is not a field a reference names", nameof(field));
        }

        return KpReferences.For(item, field, KpReferences.UpperHex(uuid));
    }

    /// <summary>Adds the UUID, as upper-case hex, of every item a value's KeePass field references name by UUID, anywhere in the value.</summary>
    /// <param name="value">The value, read where it is held and cleared by the caller.</param>
    /// <param name="uuids">Where each UUID is added.</param>
    internal static void Collect(ReadOnlySpan<char> value, ISet<string> uuids)
    {
        for (var start = value.IndexOf(_opening, StringComparison.OrdinalIgnoreCase); start >= 0; start = Next(value, start))
        {
            var rest = value[(start + _opening.Length)..];

            if (rest.Length >= _uuidLength + 5
                && _wantedFields.AsSpan().Contains(rest[0])
                && rest[1] == '@'
                && rest[2] is 'I' or 'i'
                && rest[3] == ':'
                && rest[_uuidLength + 4] == '}'
                && !rest.Slice(4, _uuidLength).ContainsAnyExcept(_hex))
            {
                uuids.Add(Convert.ToHexString(Convert.FromHexString(rest.Slice(4, _uuidLength))));
            }
        }
    }

    /// <summary>Each KeePass field reference in a value that finds its item by text: the letter of the field searched, in the case it is written in, and where in the value the text is.</summary>
    /// <param name="value">The value, read where it is held and cleared by the caller.</param>
    internal static List<(char Field, Range Text)> TextSearches(ReadOnlySpan<char> value)
    {
        List<(char, Range)> searches = [];

        for (var start = value.IndexOf(_opening, StringComparison.OrdinalIgnoreCase); start >= 0; start = Next(value, start))
        {
            var rest = value[(start + _opening.Length)..];

            if (rest.Length > 4
                && _wantedFields.AsSpan().Contains(rest[0])
                && rest[1] == '@'
                && _textFields.AsSpan().Contains(rest[2])
                && rest[3] == ':'
                && rest[4..].IndexOf('}') is > 0 and var length)
            {
                var text = start + _opening.Length + 4;
                searches.Add((rest[2], text..(text + length)));
            }
        }

        return searches;
    }

    /// <summary>Whether a KeePass app could find an item by <paramref name="text"/> in a field holding <paramref name="held"/>.</summary>
    /// <remarks>KeePass wants every word and KeePassXC the whole text, so every word being there covers both.</remarks>
    internal static bool MayFind(ReadOnlySpan<char> held, ReadOnlySpan<char> text)
    {
        var words = false;

        foreach (var part in text.SplitAny(_spaces))
        {
            var word = text[part].Trim('"');

            // KeePass leaves out what a word after a minus finds.
            if (word.IsEmpty || word[0] == '-')
            {
                continue;
            }

            if (!held.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            words = true;
        }

        return words || held.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    private static int Next(ReadOnlySpan<char> value, int start)
    {
        var next = value[(start + 1)..].IndexOf(_opening, StringComparison.OrdinalIgnoreCase);
        return next < 0 ? -1 : start + 1 + next;
    }

    // KeePassXC's own pattern for a field reference, here the whole value; KeePass 2 also reads I as a wanted field.
    [GeneratedRegex(@"^\{REF:[TUPANI]@[TUPANIO]:[^}]+\}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeePassPattern();

    [GeneratedRegex(@"^\{REF:([TUPAN])@I:([0-9A-F]{32})\}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ByUuid();
}
