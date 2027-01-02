using System.Buffers;
using System.Text.RegularExpressions;

namespace Keypaste.Core;

/// <summary>
/// The placeholders KeePass and KeePassXC replace in a value where they use it, such as <c>{PASSWORD}</c>,
/// and keypaste's filling of the ones naming the value's own item wherever the value leaves keypaste.
/// </summary>
/// <remarks>
/// <para>
/// Keywords and prefixes match in any case, as in KeePass 2; a <c>{S:…}</c> field's name matches exactly.
/// Any other text in braces, such as a JSON value or <c>${HOME}</c>, is text, and so is an unclosed brace.
/// A <c>{S:</c> whose braces KeePassXC's pattern matches names one field by all of its inside, braces included,
/// as KeePassXC reads it: <c>{S:a{PASSWORD}b}</c> names <c>a{PASSWORD}b</c>, and nothing in the name fills in.
/// </para>
/// <para>
/// KeePassXC's escape, which it reads from 2.7.11 on, is honoured where KeePassXC honours it: a value
/// or a field filled into one, wholly wrapped in <c>\{</c> and <c>\}</c>, fills in as itself with those two made
/// braces, and nothing in it is filled in or refused. A placeholder or escape inside braces that name no
/// placeholder, such as <c>{x{PASSWORD}y}</c> or <c>{\{PASSWORD\}}</c>, refuses the value, because KeePassXC 2.7.11
/// fills in that inside and 2.8 leaves it as written or drops the braces.
/// </para>
/// <para>
/// <c>{TITLE}</c>, <c>{USERNAME}</c>, <c>{PASSWORD}</c>, <c>{URL}</c>, <c>{NOTES}</c> and <c>{S:…}</c> fill in
/// from the item's own fields, each filled in its turn; filled text is not scanned again, as in KeePassXC. A
/// <c>{S:…}</c> reads a standard field, a custom one <see cref="CredentialFields.IsCustom"/> accepts or an
/// unprotected one <see cref="KnownPlainFields"/> names, such as a database's Host, and an empty field fills in as empty. Any other placeholder, a field that cannot be read, a loop, nesting
/// deeper than <see cref="MaximumDepth"/> and a result longer than <see cref="MaximumLength"/> refuse the value
/// whole, naming the placeholder and never a value.
/// </para>
/// </remarks>
public static partial class KeePassPlaceholders
{
    /// <summary>The most placeholders one chain may nest, each in the field the one before it fills in from.</summary>
    public const int MaximumDepth = 10;

    /// <summary>The longest a filled value may be, in UTF-16 code units: 1 MiB.</summary>
    public const int MaximumLength = 1024 * 1024;

    private const string _named = "S:";
    private const string _namedShown = "{S:…}";
    private const string _referenceShown = "{REF:…}";
    private const string _dateTime = "DT_";
    private const string _dateTimeShown = "{DT_…}";
    private const string _escapeOpen = @"\{";
    private const string _escapeClose = @"\}";

    private const string _notFilled = "keypaste does not fill in";
    private const string _neverReleased = "names a field keypaste never releases";
    private const string _noField = "names no field of its item";
    private const string _loops = "leads back to itself";
    private const string _deep = "nests more than 10 deep";
    private const string _long = "fills it past 1 MiB";
    private const string _differs = "KeePassXC 2.7 and 2.8 fill in differently inside braces that name no placeholder";

    private const string _notAnAddress = "keypaste can't write an address from";

    private const string _host = "{S:" + IndexedEntry.HostField;

    private static readonly SearchValues<char> _dateTimeLetters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz");

    private static readonly KeyValuePair<string, string>[] _fills =
    [
        new("TITLE", "Title"),
        new("USERNAME", "UserName"),
        new("PASSWORD", "Password"),
        new("URL", "URL"),
        new("NOTES", "Notes"),
    ];

    private static readonly string[] _unfilled =
    [
        "UUID", "TOTP", "TIMEOTP", "DB_DIR",
        "DT_SIMPLE", "DT_YEAR", "DT_MONTH", "DT_DAY", "DT_HOUR", "DT_MINUTE", "DT_SECOND",
        "DT_UTC_SIMPLE", "DT_UTC_YEAR", "DT_UTC_MONTH", "DT_UTC_DAY", "DT_UTC_HOUR", "DT_UTC_MINUTE", "DT_UTC_SECOND",
    ];

    private static readonly string[] _unfilledPrefixes = ["REF:", "URL:", "T-CONV:", "T-REPLACE-RX:"];

    // KeePass 2 finds each by this text alone, with no closing brace needed, and takes {C:…} out first, so one can hide another.
    private static readonly string[] _acting =
    [
        "{CMD:", "{CLIPBOARD-SET:", "{C:", "{NEWPASSWORD}", "{NEWPASSWORD:", "{HMACOTP}",
        "{PICKCHARS}", "{PICKCHARS:", "{PICKPASSWORDCHARS", "{PICKFIELD}", "{CLIPBOARD}",
    ];

    // KeePass 2 fills these in too, but they are ordinary text in a program's settings.
    private static readonly string[] _surrounding =
    [
        "{BASE}", "{BASE:", "{PASSWORD_ENC}",
        "{GROUP}", "{GROUP_PATH}", "{GROUPPATH}", "{GROUP_NOTES}", "{GROUP_SEL}", "{GROUP_SEL_PATH}", "{GROUP_SELPATH}", "{GROUP_SEL_NOTES}",
        "{DB_PATH}", "{DB_NAME}", "{DB_BASENAME}", "{DB_EXT}", "{DOCDIR}", "{APPDIR}", "{ENV_DIRSEP}", "{ENV_PROGRAMFILES_X86}",
        "{INTERNETEXPLORER}", "{FIREFOX}", "{OPERA}", "{GOOGLECHROME}", "{SAFARI}", "{EDGE}",
    ];

    private static readonly Placeholder _escape = new(@"\{…\}", null);

    /// <summary>Whether a value holds any placeholder, filled in or not, or an escape: whether it leaves keypaste other than as it is held.</summary>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when <see cref="Fill"/> would change or refuse it.</returns>
    internal static bool Holds(ReadOnlySpan<char> value) => Scan(value).Count > 0;

    /// <summary>Whether a value holds a placeholder, filled in or not, an escape aside: the test made before any field is read.</summary>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when <see cref="Fill"/> could read its item's fields or would refuse it.</returns>
    internal static bool HoldsPlaceholder(ReadOnlySpan<char> value) => Scan(value).Exists(token => token.Placeholder is not null);

    /// <summary>Whether a text from an agent or a page isn't taken as a value of its own: one <see cref="LeadsElsewhere"/> refuses from anyone but the person, or one KeePass 2 <see cref="FillsFromAround"/>.</summary>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when only the person may write it; the browser's saves ask this, the full question.</returns>
    internal static bool StandsForAnotherValue(string value) => LeadsElsewhere(value) || FillsFromAround(value);

    /// <summary>Whether a text from anyone but the person, a <c>.env</c> included, isn't taken as a value: a whole reference, a placeholder of the item's own anywhere in it, one <see cref="Acts"/> names, or a character the vault's format can't hold.</summary>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> for <c>{REF:…}</c>, a whole <c>kp://</c> reference and <c>{PASSWORD}</c>; <see langword="false"/> for braces that name nothing, such as JSON.</returns>
    /// <remarks>
    /// A text the format can't hold whole is refused as it is, whatever it says without those characters. An escape is judged by the text
    /// it gives, because that text can be saved as a value in turn, such as in another stage.
    /// </remarks>
    internal static bool LeadsElsewhere(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return !StoredText.CanHold(value) || Acts(value)
            || FieldReferences.IsReference(value) || HoldsPlaceholder(Escaped(value) ? Unescaped(value) : value);
    }

    /// <summary>Whether a text holds a placeholder that, where the text is copied or typed, KeePass 2 carries out, such as <c>{CMD:…}</c>, which runs a command line, or fills in with what the person last copied, <c>{CLIPBOARD}</c>.</summary>
    /// <param name="text">The text.</param>
    /// <returns><see langword="true"/> wherever in the text it sits, KeePassXC's escape included, which KeePass 2 doesn't read.</returns>
    /// <remarks>keypaste carries out and fills in none, and a value a person saved with one leaves as its text.</remarks>
    internal static bool Acts(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return _acting.Any(placeholder => text.Contains(placeholder, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Whether KeePass 2 fills in part of a text from around the item where the text is copied or typed: its folder, the vault's file, a program's path or an environment variable, such as <c>{GROUP}</c> or <c>%API_KEY%</c>.</summary>
    /// <param name="text">The text.</param>
    /// <returns><see langword="true"/> for text an agent or a page can't save; in a <c>.env</c> it is a setting, taken as written.</returns>
    internal static bool FillsFromAround(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return _surrounding.Any(placeholder => text.Contains(placeholder, StringComparison.OrdinalIgnoreCase)) || EnvironmentName().IsMatch(text);
    }

    // KeePass 2 fills in any name its computer has; these shapes are a variable's, where a password's or a web address's own percent signs seldom are.
    [GeneratedRegex("%(?:[A-Z]{4,}|[a-z]{4,}|[A-Za-z][A-Za-z0-9]*_[A-Za-z0-9_]*)%", RegexOptions.CultureInvariant)]
    private static partial Regex EnvironmentName();

    /// <summary>Fills in every placeholder a value holds from its own item's fields, or refuses it whole.</summary>
    /// <param name="value">The value as the vault holds it.</param>
    /// <param name="fields">Reads the item's fields, called at most once and only when a placeholder could fill in.</param>
    /// <param name="draftField">The field being edited, if any. A reference back to it is a loop.</param>
    /// <param name="field">The field the value is stored in, if any: a database's DATABASE_URL is written from its fields where they lead.</param>
    /// <returns>The filled value and what was filled in, or the refusal.</returns>
    internal static PlaceholderFill Fill(string value, Func<PlaceholderFields> fields, string? draftField = null, string? field = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(fields);

        var filling = new Filling(fields, draftField);

        return filling.Stored(field, HeldValue.Of(value), 1) is { } filled
            ? PlaceholderFill.Filled(filled.Text, filling.Parts)
            : PlaceholderFill.Refused(filling.Refusal!);
    }

    /// <summary>A field by the name a request gives it, which for a standard one isn't the name the file keeps it under.</summary>
    /// <param name="field">The name in the file.</param>
    internal static string Requested(string field) => field switch { "UserName" => "username", "Password" => "password", "URL" => "url", "Notes" => "notes", "Title" => "title", _ => field };

    /// <summary>The item's fields <see cref="Fill"/> reads for a value, at any depth, up to the one that refuses it: a change to any of them changes what the value gives.</summary>
    /// <remarks>No value is made text, so one refused for its length, or for an address its fields can't write, is read on past that.</remarks>
    /// <param name="value">The value as the vault holds it.</param>
    /// <param name="fields">Reads the item's fields, called at most once and only when a placeholder could fill in.</param>
    /// <param name="field">The field the value is stored in, as <see cref="Fill"/> takes it.</param>
    /// <returns>Their names, such as <c>Password</c> or <c>API_KEY</c>.</returns>
    internal static IReadOnlySet<string> Reads(HeldValue value, Func<PlaceholderFields> fields, string? field)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(fields);

        var filling = new Filling(fields, null, composes: false);
        filling.Stored(field, value, 1);
        return filling.Reads;
    }

    /// <summary>A Database item's connection as its fields hold it, each filled in, and the address written from it, which everything that leaves is.</summary>
    /// <param name="fields">The item's fields.</param>
    /// <returns>The connection, or null where a field can't leave, and the address or why there is none.</returns>
    internal static (DatabaseConnection? Connection, PlaceholderFill Address) Database(PlaceholderFields fields)
    {
        var filling = new Filling(() => fields, null);
        var connection = filling.Connection(1, out _);
        return (connection, connection is not null && filling.Address(1) is { } address ? PlaceholderFill.Filled(address.Text, filling.Parts) : PlaceholderFill.Refused(filling.Refusal!));
    }

    /// <summary>The placeholders a value an edit writes plants, judged by name before any value is read.</summary>
    /// <param name="value">The value the edit writes.</param>
    /// <param name="held">Each custom field its item has once the edit is written, with whether it is protected.</param>
    /// <param name="field">The field the value is written to, such as <c>Password</c> or <c>API_KEY</c>, so a value naming it is a loop; null when none.</param>
    /// <returns>What fills in when the value leaves, or the first placeholder that refuses it.</returns>
    /// <remarks>
    /// Only the value's own placeholders are judged; what the fields they name hold is judged when the value leaves.
    /// An escape plants nothing, so a value that is wholly one fills in nothing and is refused nowhere.
    /// </remarks>
    internal static PlantedPlaceholders Planted(string value, IEnumerable<EntryField> held, string? field = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(held);

        var fields = PlaceholderFields.Named(held);
        List<string> fills = [];

        foreach (var placeholder in Scan(value).Select(token => token.Placeholder).OfType<Placeholder>())
        {
            var shown = placeholder.Shown(fields);
            var refused = placeholder.Refused is { } why ? why
                : placeholder.Field is not { } named ? _notFilled
                : fields.Value(named) is null ? Unreadable(named, fields)
                : string.Equals(named, field, StringComparison.Ordinal) ? _loops
                : null;

            if (refused is not null)
            {
                return new PlantedPlaceholders(fills, new PlaceholderRefusal(shown, refused));
            }

            if (!fills.Contains(shown))
            {
                fills.Add(shown);
            }
        }

        return new PlantedPlaceholders(fills, null);
    }

    /// <summary>Whether a value holds a <c>{S:…}</c> naming this field exactly, which renaming the field would leave naming nothing.</summary>
    /// <param name="value">The value.</param>
    /// <param name="field">The field's name.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    internal static bool Names(string value, string field)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(field);

        return Scan(value).Exists(token =>
            token.Placeholder is { Keyword: null } named && string.Equals(named.Field, field, StringComparison.Ordinal));
    }

    /// <summary>Each placeholder and escape in a text, left to right.</summary>
    /// <remarks>
    /// <para>
    /// A brace opens a placeholder only when the next brace after it closes one; text between them that is no
    /// placeholder leaves the opening brace as text, and the scan goes on after it. A conversion or reference
    /// that another brace opens inside, such as <c>{T-CONV:/{USERNAME}/Upper/}</c>, which KeePass fills in before
    /// converting, is a placeholder keypaste does not fill in, so the value is refused rather than half filled.
    /// A <c>{S:</c> runs to the brace KeePassXC's pattern pairs with its own, and is text up to the next brace when
    /// the pattern pairs it with none.
    /// </para>
    /// <para>
    /// A text wholly wrapped in <c>\{</c> and <c>\}</c> is one escape and holds nothing else. A placeholder or
    /// escape inside <see cref="Groups"/> refuses the value, whatever it would fill in.
    /// </para>
    /// </remarks>
    private static List<Token> Scan(ReadOnlySpan<char> text)
    {
        if (!text.Contains('{'))
        {
            return [];
        }

        if (Escaped(text))
        {
            return [new Token(0, text.Length - 1, null)];
        }

        var matched = new MatchedBraces(text);
        var tokens = Tokens(text, matched);
        var groups = tokens.Count > 0 ? Groups(text, matched) : [];
        var group = 0;

        for (var at = 0; at < tokens.Count; at++)
        {
            var token = tokens[at];

            while (group < groups.Count && groups[group].Close < token.Open)
            {
                group++;
            }

            if (group < groups.Count && groups[group].Open < token.Open)
            {
                tokens[at] = token with { Placeholder = (token.Placeholder ?? _escape) with { Refused = _differs } };
            }
        }

        return tokens;
    }

    /// <summary>Where the next opening brace at or after <paramref name="from"/> is, or -1.</summary>
    private static int NextOpen(ReadOnlySpan<char> text, int from) => text[from..].IndexOf('{') is var at and >= 0 ? from + at : -1;

    /// <summary>Each placeholder and escape in a text that is not wholly an escape, left to right, wherever it sits.</summary>
    /// <remarks>
    /// Braces whose inside is wholly an escape, such as <c>{\{PASSWORD\}}</c>, give that inside as an escape.
    /// </remarks>
    private static List<Token> Tokens(ReadOnlySpan<char> text, MatchedBraces matched)
    {
        List<Token> tokens = [];

        for (var open = NextOpen(text, 0); open >= 0;)
        {
            if (EscapeInside(text, open, matched) is { } close)
            {
                tokens.Add(new Token(open + 1, close - 1, null));
                open = NextOpen(text, close + 1);
                continue;
            }

            if (Named(text, open) && matched.Close(open) is { } end)
            {
                tokens.Add(new Token(open, end, new Placeholder(null, text[(open + 1 + _named.Length)..end].ToString())));
                open = NextOpen(text, end + 1);
                continue;
            }

            var next = text[(open + 1)..].IndexOfAny('{', '}') is var brace and >= 0 ? open + 1 + brace : -1;

            if (next < 0)
            {
                break;
            }

            if (text[next] == '{')
            {
                if (Prefixed(text[(open + 1)..next]) is { } enclosing && text[(next + 1)..].Contains('}'))
                {
                    tokens.Add(new Token(open, next - 1, enclosing));
                }

                open = next;
                continue;
            }

            if (Classify(text[(open + 1)..next]) is { } placeholder)
            {
                tokens.Add(new Token(open, next, placeholder));
            }

            open = NextOpen(text, next + 1);
        }

        return tokens;
    }

    /// <summary>
    /// The braces KeePassXC's pattern matches, left to right, that hold another brace and name no placeholder: those
    /// whose inside 2.7.11 fills in and 2.8 does not. A <c>{S:…}</c> names a field by all its inside in both.
    /// </summary>
    /// <remarks>The pattern goes on after the partner of a brace it matches from, or after a brace it does not.</remarks>
    private static List<(int Open, int Close)> Groups(ReadOnlySpan<char> text, MatchedBraces matched)
    {
        List<(int Open, int Close)> groups = [];

        for (var open = NextOpen(text, 0); open >= 0;)
        {
            if (matched.Close(open) is { } close)
            {
                if (text[(open + 1)..close].Contains('{') && !Named(text, open))
                {
                    groups.Add((open, close));
                }

                open = NextOpen(text, close + 1);
            }
            else
            {
                open = NextOpen(text, open + 1);
            }
        }

        return groups;
    }

    /// <summary>Whether a text is wholly KeePassXC's escape, starting <c>\{</c> and ending <c>\}</c>.</summary>
    private static bool Escaped(ReadOnlySpan<char> text) =>
        text.StartsWith(_escapeOpen, StringComparison.Ordinal) && text.EndsWith(_escapeClose, StringComparison.Ordinal);

    /// <summary>The text a wholly escaped one gives: itself, with <c>\{</c> and <c>\}</c> made braces.</summary>
    private static string Unescaped(string text) => "{" + (text.Length > 4 ? text[2..^2] : string.Empty) + "}";

    /// <summary>Where the braces opening at <paramref name="open"/> close when KeePassXC's pattern matches them and their inside is wholly an escape; null when not.</summary>
    private static int? EscapeInside(ReadOnlySpan<char> text, int open, MatchedBraces matched) =>
        text[(open + 1)..].StartsWith(_escapeOpen, StringComparison.Ordinal)
        && matched.Close(open) is { } close
        && Escaped(text[(open + 1)..close])
            ? close
            : null;

    /// <summary>Whether the brace at <paramref name="open"/> starts <c>{S:</c>, which KeePassXC reads in capitals only, as a field's name.</summary>
    private static bool Named(ReadOnlySpan<char> text, int open) => text[(open + 1)..].StartsWith(_named, StringComparison.Ordinal);

    /// <summary>The placeholder the text between two braces names, or null when it is text.</summary>
    /// <remarks>
    /// Exact keywords are matched before prefixes, so <c>{URL}</c> fills in and <c>{URL:RMVSCM}</c> does not. A
    /// <c>{DT_…}</c> that is not one of KeePass's date and time names is shown without its letters, which a value
    /// could have supplied.
    /// </remarks>
    private static Placeholder? Classify(ReadOnlySpan<char> inner)
    {
        foreach (var (keyword, field) in _fills)
        {
            if (inner.Equals(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return new Placeholder("{" + keyword + "}", field);
            }
        }

        foreach (var unfilled in _unfilled)
        {
            if (inner.Equals(unfilled, StringComparison.OrdinalIgnoreCase))
            {
                return new Placeholder("{" + unfilled + "}", null);
            }
        }

        if (inner.StartsWith(_dateTime, StringComparison.OrdinalIgnoreCase)
            && inner.Length > _dateTime.Length
            && !inner.ContainsAnyExcept(_dateTimeLetters))
        {
            return new Placeholder(_dateTimeShown, null);
        }

        if (inner.StartsWith(_named, StringComparison.OrdinalIgnoreCase))
        {
            return new Placeholder(null, inner[_named.Length..].ToString());
        }

        return Prefixed(inner);
    }

    /// <summary>The placeholder keypaste does not fill in that text after an opening brace starts, such as <c>{REF:…}</c>, or null.</summary>
    private static Placeholder? Prefixed(ReadOnlySpan<char> inner)
    {
        foreach (var prefix in _unfilledPrefixes)
        {
            if (inner.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return new Placeholder("{" + prefix + "…}", null);
            }
        }

        return null;
    }

    /// <summary>Why a field a placeholder names cannot be read.</summary>
    /// <summary>Whether a placeholder is refused because it reaches past its own item: a <c>{S:…}</c> naming a field the item lacks, or a <c>{REF:…}</c> among other text.</summary>
    /// <param name="refusal">The refusal <see cref="Planted"/> found.</param>
    /// <returns><see langword="true"/> for a value built from another item's field.</returns>
    internal static bool ReachesAnotherItem(PlaceholderRefusal refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);

        return refusal.Ending == _noField || refusal.Placeholder == _referenceShown;
    }

    private static string Unreadable(string field, PlaceholderFields fields) => fields.Has(field) ? _neverReleased : _noField;

    /// <summary>
    /// One placeholder in a text, from its opening brace to its closing one, or to just before a brace that opens
    /// inside it; or, with no placeholder, an escape from its backslash to its closing brace.
    /// </summary>
    private readonly record struct Token(int Open, int Close, Placeholder? Placeholder);

    /// <summary>
    /// Where KeePassXC's pattern, from 2.7.10 on, matches each opening brace of a text to: its partner, when every
    /// pair between them, itself included, is balanced and none is empty.
    /// </summary>
    /// <remarks>Each brace's partner and each empty pair are found once, so a value of a million braces is read in one pass.</remarks>
    private sealed class MatchedBraces
    {
        private readonly Dictionary<int, int> _partners = [];
        private readonly int[] _empties;

        internal MatchedBraces(ReadOnlySpan<char> text)
        {
            var opens = new Stack<int>();
            _empties = new int[text.Length + 1];

            for (var at = 0; at < text.Length; at++)
            {
                _empties[at + 1] = _empties[at] + (text[at] == '}' && at > 0 && text[at - 1] == '{' ? 1 : 0);

                if (text[at] == '{')
                {
                    opens.Push(at);
                }
                else if (text[at] == '}' && opens.Count > 0)
                {
                    _partners[opens.Pop()] = at;
                }
            }
        }

        /// <summary>Where the pattern matching from the brace at <paramref name="open"/> closes, or null when it does not match there.</summary>
        internal int? Close(int open) =>
            _partners.TryGetValue(open, out var close) && _empties[close + 1] == _empties[open + 1] ? close : null;
    }

    /// <summary>One placeholder as written.</summary>
    /// <param name="Keyword">How it is shown, or null for a <c>{S:…}</c>, whose field is named only when its item has one by that name.</param>
    /// <param name="Field">The field it fills in from, matched exactly, or null when keypaste does not fill it in.</param>
    /// <param name="Refused">Why it refuses the value wherever it sits, or null when that depends on its field.</param>
    private sealed record Placeholder(string? Keyword, string? Field, string? Refused = null)
    {
        /// <summary>How a refusal or a prompt shows it.</summary>
        /// <param name="fields">The item's fields, or null when they were not read.</param>
        internal string Shown(PlaceholderFields? fields) =>
            Keyword ?? (Field is { } name && fields?.Has(name) == true ? "{S:" + EntryNameSanitizer.Sanitize(name).Text + "}" : _namedShown);
    }

    /// <summary>A text with its placeholders filled in, and how many more placeholders nest beneath it.</summary>
    private sealed record FilledText(string Text, int Height)
    {
        /// <summary>Its type only, so a debugger never shows what was filled in.</summary>
        /// <returns>The type's name.</returns>
        public override string ToString() => nameof(FilledText);
    }

    /// <summary>One value's filling: each field filled in once, whatever fans out to it, and the first refusal.</summary>
    /// <param name="read">Reads the item's fields.</param>
    /// <param name="draftField">The field being edited, if any.</param>
    /// <param name="composes">Whether the filled text is written; without it no value is made text, and only <see cref="Reads"/> is told.</param>
    private sealed class Filling(Func<PlaceholderFields> read, string? draftField, bool composes = true)
    {
        private readonly Dictionary<string, FilledText> _filled = new(StringComparer.Ordinal);
        // A draft replaces its field. Following a reference back to it must never release the previous value.
        private readonly HashSet<string> _open = draftField is null ? new(StringComparer.Ordinal) : new(StringComparer.Ordinal) { draftField };
        private readonly List<string> _parts = [];
        private readonly HashSet<string> _reads = new(StringComparer.Ordinal);
        private PlaceholderFields? _fields;

        /// <summary>Why the value was refused, once it was.</summary>
        internal PlaceholderRefusal? Refusal { get; private set; }

        /// <summary>Each distinct non-empty secret text filled in, innermost first: a known plain field's counts only once a placeholder in it filled something in.</summary>
        internal IReadOnlyList<string> Parts => _parts;

        /// <summary>Each field a placeholder named, whether or not it could be read.</summary>
        internal IReadOnlySet<string> Reads => _reads;

        private PlaceholderFields Fields => _fields ??= read();

        /// <summary>Fills in a text whose placeholders sit at this level, the value's own at 1.</summary>
        /// <returns>The filled text, or null once <see cref="Refusal"/> is set.</returns>
        /// <param name="value">The text, as it is held.</param>
        /// <param name="level">How deep it sits.</param>
        /// <param name="encode">How each filled part is written into it, or null for as it is.</param>
        private FilledText? Text(HeldValue value, int level, Func<string, string>? encode)
        {
            if (!composes)
            {
                return Followed(value.Look(Scan), level);
            }

            var text = value.Text();
            var builder = new StringBuilder();
            var height = 0;
            var position = 0;
            var scanned = false;
            Placeholder? last = null;

            foreach (var token in Scan(text))
            {
                builder.Append(text, position, token.Open - position);
                position = token.Close + 1;
                scanned = true;

                if (token.Placeholder is not { } placeholder)
                {
                    builder.Append('{').Append(text, token.Open + 2, token.Close - token.Open - 3).Append('}');
                    continue;
                }

                last = placeholder;

                if (Resolve(placeholder, level) is not { } filled)
                {
                    return null;
                }

                if (builder.Length + filled.Text.Length > MaximumLength)
                {
                    return Refuse(placeholder, _long);
                }

                builder.Append(encode is null ? filled.Text : encode(filled.Text));
                height = Math.Max(height, filled.Height + 1);
            }

            if (!scanned)
            {
                return new FilledText(text, 0);
            }

            builder.Append(text, position, text.Length - position);

            return last is not null && builder.Length > MaximumLength ? Refuse(last, _long) : new FilledText(builder.ToString(), height);
        }

        /// <summary>Follows each placeholder to what it names, at any depth, writing nothing.</summary>
        private FilledText? Followed(List<Token> tokens, int level)
        {
            var height = 0;

            foreach (var placeholder in tokens.Select(token => token.Placeholder).OfType<Placeholder>())
            {
                if (Resolve(placeholder, level) is not { } filled)
                {
                    return null;
                }

                height = Math.Max(height, filled.Height + 1);
            }

            return new FilledText(string.Empty, height);
        }

        /// <summary>A field's stored value filled in: written from the item's fields for the DATABASE_URL that follows them.</summary>
        internal FilledText? Stored(string? field, HeldValue value, int level, Func<string, string>? encode = null) =>
            field == DatabaseEngines.UrlField && value.Meets(text => text.Contains(_host, StringComparison.Ordinal)) && Fields.IsAddress(value) ? Address(level) : Text(value, level, encode);

        /// <summary>A Database item's connection, each field filled in; null once one refuses.</summary>
        internal DatabaseConnection? Connection(int level, out int height)
        {
            var tallest = 0;
            var refused = false;

            string Part(string field, string? keyword = null, Func<string, string>? encode = null)
            {
                if (refused || !Fields.Has(field))
                {
                    return string.Empty;
                }

                var filled = Resolve(new Placeholder(keyword, field), level, encode);
                refused = filled is null;
                tallest = Math.Max(tallest, (filled?.Height ?? 0) + 1);
                return filled?.Text ?? string.Empty;
            }

            var engine = DatabaseEngines.Named(Part(DatabaseEngines.EngineField));
            var ssl = Part(DatabaseEngines.SslModeField).Trim();
            var connection = new DatabaseConnection(
                Part(IndexedEntry.HostField).Trim(),
                Part(DatabaseEngines.PortField).Trim(),
                Part("UserName", "{USERNAME}"),
                Part("Password", "{PASSWORD}"),
                Part(DatabaseEngines.DatabaseField),
                DatabaseConnection.QueryOf(Part(KindFieldNames.Options, encode: DatabaseConnection.Encode)))
            {
                Engine = engine,
                SslMode = engine?.WordFor(ssl) ?? ssl,
            };

            height = tallest;
            return refused ? null : connection;
        }

        /// <summary>A Database item's address, written from its fields by <see cref="DatabaseConnection.Write"/>.</summary>
        internal FilledText? Address(int level)
        {
            if (Connection(level, out var height) is not { } connection)
            {
                return null;
            }

            if (!composes)
            {
                return new FilledText(string.Empty, height);
            }

            if (connection.Write() is not { } address)
            {
                var wrong = connection.Problem is DatabaseProblem.Engine ? DatabaseEngines.EngineField : connection.Problem is DatabaseProblem.Port or DatabaseProblem.PortElsewhere ? DatabaseEngines.PortField : IndexedEntry.HostField;
                return Refuse(new Placeholder(null, wrong), _notAnAddress);
            }

            // A run's output can hold a secret as the address spells it.
            foreach (var spelled in _parts.Select(DatabaseConnection.Encode).Where(spelled => !_parts.Contains(spelled) && address.Contains(spelled, StringComparison.Ordinal)).ToList())
            {
                _parts.Add(spelled);
            }

            return address.Length > MaximumLength ? Refuse(new Placeholder(null, IndexedEntry.HostField), _long) : new FilledText(address, height);
        }

        private FilledText? Resolve(Placeholder placeholder, int level, Func<string, string>? encode = null)
        {
            if (placeholder.Refused is { } why)
            {
                return Refuse(placeholder, why);
            }

            if (placeholder.Field is not { } field)
            {
                return Refuse(placeholder, _notFilled);
            }

            _reads.Add(field);

            if (Fields.Value(field) is not { } value)
            {
                return Refuse(placeholder, Unreadable(field, Fields));
            }

            if (_filled.TryGetValue(field, out var done))
            {
                return level + done.Height > MaximumDepth ? Refuse(placeholder, _deep) : done;
            }

            if (level > MaximumDepth)
            {
                return Refuse(placeholder, _deep);
            }

            if (!_open.Add(field))
            {
                return Refuse(placeholder, _loops);
            }

            var filled = Stored(field, value, level + 1, encode);
            _open.Remove(field);

            if (filled is not null)
            {
                _filled[field] = filled;

                var secret = !Fields.IsPlain(field) || filled.Height > 0;

                if (secret && filled.Text.Length > 0 && !_parts.Contains(filled.Text))
                {
                    _parts.Add(filled.Text);
                }
            }

            return filled;
        }

        private FilledText? Refuse(Placeholder placeholder, string ending)
        {
            Refusal = new PlaceholderRefusal(placeholder.Shown(_fields), ending);
            return null;
        }
    }
}
