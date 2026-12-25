using System.Text.RegularExpressions;

namespace Keypaste.Core.Online;

/// <summary>What of an item a link carries: the whole item, or the fields named. A field called <c>item</c> or <c>login</c> is that field and nothing more.</summary>
public sealed partial class ShareContents : IEquatable<ShareContents>
{
    /// <summary>The word a terminal and a record use for the whole item.</summary>
    public const string WholeWord = "item";

    /// <summary>The word a terminal and a record use for the username, password and URL together.</summary>
    public const string LoginWord = "login";

    private ShareContents(IReadOnlyList<string> fields) => Fields = fields;

    /// <summary>
    /// The whole item: its username, password, website, notes and every custom field, under its title. Its one-time code's setup and
    /// the fields KeePassXC keeps for itself stay behind, and so do attachments.
    /// </summary>
    public static ShareContents Whole { get; } = new([]);

    /// <summary>The username, password and URL.</summary>
    public static ShareContents Login { get; } = new(["username", "password", "url"]);

    /// <summary>These fields and no other, each by its standard share name or its custom field's own name.</summary>
    /// <param name="fields">The fields, one at least.</param>
    /// <returns>What a link with them carries.</returns>
    /// <exception cref="ArgumentException">No field is named.</exception>
    public static ShareContents Of(params IEnumerable<string> fields)
    {
        List<string> named = [.. fields];
        return named.Count > 0 ? new(named) : throw new ArgumentException("a link that is not the whole item names its fields", nameof(fields));
    }

    /// <summary>What a share's record says it carries, read back from <see cref="Text"/>.</summary>
    public static ShareContents Recorded(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return text switch
        {
            WholeWord => Whole,
            LoginWord => Login,
            _ when text.StartsWith("field ", StringComparison.Ordinal) && ReadsAsWord().IsMatch(text[6..]) => new([text[6..]]),
            _ => new([.. text.Split(", ")]),
        };
    }

    /// <summary>What a word typed at a terminal means: <see cref="WholeWord"/>, <see cref="LoginWord"/>, or the one field it names.</summary>
    /// <param name="word">The word.</param>
    /// <returns>What a link made with it carries.</returns>
    public static ShareContents OfWord(string word) => word switch
    {
        WholeWord => Whole,
        LoginWord => Login,
        _ => Of(word),
    };

    /// <summary>Whether it is the whole item.</summary>
    public bool IsWhole => Fields.Count == 0;

    /// <summary>The fields named, in the order the link holds them; empty for the whole item.</summary>
    public IReadOnlyList<string> Fields { get; }

    /// <summary>
    /// What a share's record and its audit line say: <see cref="WholeWord"/>, <see cref="LoginWord"/> or the fields' names, and
    /// <c>field item</c> for a field whose name reads as one of those words.
    /// </summary>
    public string Text =>
        IsWhole ? WholeWord
        : Equals(Login) ? LoginWord
        : Fields is [var one] && ReadsAsWord().IsMatch(one) ? $"field {one}"
        : string.Join(", ", Fields);

    /// <inheritdoc/>
    public bool Equals(ShareContents? other) => other is not null && Fields.SequenceEqual(other.Fields, StringComparer.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as ShareContents);

    /// <inheritdoc/>
    public override int GetHashCode() => Fields.Aggregate(0, (hash, field) => HashCode.Combine(hash, field.GetHashCode(StringComparison.Ordinal)));

    /// <inheritdoc/>
    public override string ToString() => Text;

    // A name that already starts with "field" is marked too, so no two names are written alike.
    [GeneratedRegex(@"^(field )*(item|login)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReadsAsWord();
}
