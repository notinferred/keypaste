using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Keypaste.Model;

/// <summary>A <c>kp://</c> reference: where a value lives in a vault, never the value.</summary>
/// <remarks>Records compare by what they name; <see cref="ToString"/> is the one canonical spelling.</remarks>
public abstract record KpReference
{
    /// <summary>The reference, percent-encoded as <see cref="KpReferences"/> writes it.</summary>
    /// <returns>The canonical text.</returns>
    public abstract override string ToString();
}

/// <summary>One variable of one profile of a project: <c>kp://&lt;project&gt;/&lt;profile&gt;/&lt;KEY&gt;[?id=&lt;variable ID&gt;]</c>.</summary>
/// <param name="Project">The project.</param>
/// <param name="Profile">The profile.</param>
/// <param name="Key">The variable name.</param>
/// <param name="Id">The variable's ID in its project's record, which finds it after a rename, or null for a reference by name alone.</param>
public sealed record EnvReference(string Project, string Profile, string Key, string? Id = null) : KpReference
{
    /// <inheritdoc/>
    public override string ToString() => KpReferences.WithId(KpReferences.For(Project, Profile, Key), Id);
}

/// <summary>One variable of a project in whichever stage the run chooses: <c>kp://&lt;project&gt;/&lt;KEY&gt;[?id=&lt;variable ID&gt;]</c>.</summary>
/// <param name="Project">The project.</param>
/// <param name="Key">The variable name.</param>
/// <param name="Id">The variable's ID in its project's record, or null for a reference by name alone.</param>
/// <remarks>Nothing resolves it until <see cref="In"/> gives it a stage, so a run with no stage chosen releases nothing.</remarks>
public sealed record StageFreeReference(string Project, string Key, string? Id = null) : KpReference
{
    /// <summary>The same variable in one stage.</summary>
    /// <param name="stage">The stage the run chose.</param>
    /// <returns>The stage-named reference.</returns>
    public EnvReference In(string stage) => new(Project, stage, Key, Id);

    /// <inheritdoc/>
    public override string ToString() => KpReferences.WithId(KpReferences.For(Project, Key), Id);
}

/// <summary>One field of one vault entry: <c>kp:///&lt;group…&gt;/&lt;title&gt;[?id=&lt;UUID&gt;][#field]</c>.</summary>
/// <param name="Entry">The entry, by group and title.</param>
/// <param name="Field">A field <see cref="CredentialFields.IsReleasable"/> accepts, <c>password</c> when the reference names none.</param>
/// <param name="Item">The item's UUID as upper-case hex, which finds it whatever its name is now, or null for a reference by name alone.</param>
public sealed record EntryReference(EntryName Entry, string Field, string? Item = null) : KpReference
{
    /// <inheritdoc/>
    public override string ToString() => KpReferences.For(Entry, Field, Item);
}

/// <summary>Reads and writes <c>kp://</c> references.</summary>
/// <remarks>
/// A non-empty authority names an env value, in a named stage or the one the run chooses, optionally
/// with <c>?id=</c> and its variable's ID, and an empty one (<c>kp:///</c>) a vault entry, optionally with <c>?id=</c> and its UUID, its field after <c>#</c>. Every byte outside <c>ALPHA / DIGIT / - . _ ~</c> is
/// percent-encoded, so a written reference never holds whitespace, a quote or a separator of its
/// own, and a title holding <c>/</c> stays one segment.
/// </remarks>
public static class KpReferences
{
    /// <summary>Hex digits as upper-case hex, as an item's UUID prints.</summary>
    internal static string UpperHex(string hex) => Convert.ToHexString(Convert.FromHexString(hex));

    /// <summary>The scheme and separator every reference starts with, lowercase.</summary>
    public const string Scheme = "kp://";

    /// <summary>The longest reference read.</summary>
    public const int MaximumLength = 2048;

    private const string _defaultField = "password";

    private const string _idQuery = "?id=";

    /// <summary>Parses a reference.</summary>
    /// <param name="text">The reference as written.</param>
    /// <param name="reference">The reference, when this returns true.</param>
    /// <param name="error">Why it is not one, otherwise empty.</param>
    /// <returns>Whether <paramref name="text"/> is a well-formed reference.</returns>
    public static bool TryParse(string text, [NotNullWhen(true)] out KpReference? reference, out string error) =>
        TryParseAny(text, anyField: false, out reference, out error);

    /// <summary>Parses a reference, as a Reference field holds one: an item reference may then name any custom field an agent may name, percent-encoded after <c>#</c>.</summary>
    /// <param name="text">The reference as written.</param>
    /// <param name="anyField">Whether an item reference may name any field <see cref="CredentialFields.IsAgentCustom"/> accepts, not only one <see cref="CredentialFields.IsReleasable"/> does.</param>
    /// <param name="reference">The reference, when this returns true.</param>
    /// <param name="error">Why it is not one, otherwise empty.</param>
    /// <returns>Whether <paramref name="text"/> is a well-formed reference.</returns>
    internal static bool TryParseAny(string text, bool anyField, [NotNullWhen(true)] out KpReference? reference, out string error)
    {
        ArgumentNullException.ThrowIfNull(text);

        reference = null;

        if (text.Length > MaximumLength)
        {
            error = $"a reference has at most {MaximumLength} characters";
            return false;
        }

        if (!text.StartsWith(Scheme, StringComparison.Ordinal))
        {
            error = $"a reference starts with {Scheme}";
            return false;
        }

        var rest = text[Scheme.Length..];

        return rest.StartsWith('/', StringComparison.Ordinal)
            ? TryParseEntry(rest[1..], anyField, out reference, out error)
            : TryParseEnv(rest, out reference, out error);
    }

    /// <summary>The reference to one variable of one profile.</summary>
    /// <param name="project">The project.</param>
    /// <param name="profile">The profile.</param>
    /// <param name="key">The variable name.</param>
    /// <returns>The canonical reference.</returns>
    public static string For(string project, string profile, string key)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(key);

        return Scheme + Encode(project) + "/" + Encode(profile) + "/" + Encode(key);
    }

    /// <summary>The stage-free reference to one variable of a project.</summary>
    /// <param name="project">The project.</param>
    /// <param name="key">The variable name.</param>
    /// <returns>The canonical reference.</returns>
    public static string For(string project, string key)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(key);

        return Scheme + Encode(project) + "/" + Encode(key);
    }

    /// <summary>A variable's reference with its ID as <c>?id=</c>, or as it is when there is no ID.</summary>
    /// <param name="reference">A reference <see cref="For(string, string)"/> or <see cref="For(string, string, string)"/> wrote.</param>
    /// <param name="id">The variable's ID, or null.</param>
    /// <returns>The reference.</returns>
    /// <exception cref="ArgumentException"><paramref name="id"/> is not one <see cref="ProjectIds.IsValid"/> accepts.</exception>
    public static string WithId(string reference, string? id)
    {
        ArgumentNullException.ThrowIfNull(reference);

        if (id is null)
        {
            return reference;
        }

        if (!ProjectIds.IsValid(id))
        {
            throw new ArgumentException("not a variable ID", nameof(id));
        }

        return reference + _idQuery + id;
    }

    /// <summary>The reference to one field of one vault entry.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="field">The field; the password is written without a fragment.</param>
    /// <param name="item">The item's UUID as 32 hex digits, written upper-case as <c>?id=</c>, or null for a reference by name alone.</param>
    /// <returns>The canonical reference.</returns>
    /// <exception cref="ArgumentException"><paramref name="item"/> is not 32 hex digits.</exception>
    public static string For(EntryName entry, string field = _defaultField, string? item = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(field);

        var path = new StringBuilder(Scheme).Append('/');

        if (entry.GroupPath.Length > 0)
        {
            foreach (var segment in entry.GroupPath.Split('/'))
            {
                path.Append(Encode(segment)).Append('/');
            }
        }

        path.Append(Encode(entry.Title));

        if (item is not null)
        {
            if (!IsItemId(item))
            {
                throw new ArgumentException("not an item's UUID", nameof(item));
            }

            path.Append(_idQuery).Append(UpperHex(item));
        }

        // A field a run reads is written as it is; any other a Reference field names is percent-encoded like a segment.
        return string.Equals(field, _defaultField, StringComparison.Ordinal) ? path.ToString()
            : path.Append('#').Append(CredentialFields.IsReleasable(field) ? field : Encode(field)).ToString();
    }

    /// <summary>How a screen names an entry: its entry reference, with the item's UUID, which a field needs to follow it.</summary>
    /// <param name="entry">The entry, with its UUID where the vault gave it one.</param>
    /// <returns>The reference, or null for an entry no reference resolves: untitled, or in a reserved group.</returns>
    public static string? ForEntry(EntryName entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return entry.Title.Length == 0 || ReservedGroups.IsReserved(entry.GroupPath) ? null : For(entry, item: entry.Uuid);
    }

    private static bool TryParseEnv(string rest, [NotNullWhen(true)] out KpReference? reference, out string error)
    {
        reference = null;

        if (rest.Contains('#', StringComparison.Ordinal))
        {
            error = "a reference to an env value takes no #field";
            return false;
        }

        string? id = null;
        var query = rest.IndexOf('?', StringComparison.Ordinal);

        if (query >= 0)
        {
            id = rest[query..].StartsWith(_idQuery, StringComparison.Ordinal) ? rest[(query + _idQuery.Length)..] : null;

            if (!ProjectIds.IsValid(id))
            {
                error = $"a reference to an env value ends, if at all, with {_idQuery}<variable ID>, an ID of 6 to 16 lowercase letters and digits";
                return false;
            }

            rest = rest[..query];
        }

        var segments = rest.Split('/');

        if (segments.Length is not (2 or 3))
        {
            error = $"a reference to an env value is {Scheme}<project>/<KEY> or {Scheme}<project>/<stage>/<KEY>, either followed by ?id=<variable ID> or not";
            return false;
        }

        if (!TryDecode(segments[0], out var project, out error))
        {
            return false;
        }

        if (!EnvConvention.IsValidProject(project, out error)
            || (segments.Length == 3 && !EnvProfileNames.IsValid(segments[1], out error))
            || !EnvConvention.IsValidKey(segments[^1], out error))
        {
            return false;
        }

        reference = segments.Length == 3
            ? new EnvReference(project, segments[1], segments[2], id)
            : new StageFreeReference(project, segments[1], id);
        return true;
    }

    private static bool TryParseEntry(string rest, bool anyField, [NotNullWhen(true)] out KpReference? reference, out string error)
    {
        reference = null;

        var hash = rest.IndexOf('#', StringComparison.Ordinal);
        var field = hash < 0 ? _defaultField : rest[(hash + 1)..];

        if (anyField && field.Contains('%', StringComparison.Ordinal) && !TryDecode(field, out field, out error))
        {
            return false;
        }

        var path = hash < 0 ? rest : rest[..hash];
        string? item = null;
        var query = path.IndexOf('?', StringComparison.Ordinal);

        if (query >= 0)
        {
            item = path[query..].StartsWith(_idQuery, StringComparison.Ordinal) ? path[(query + _idQuery.Length)..] : null;

            if (item is null || !IsItemId(item))
            {
                error = $"a reference to an item ends its path, if at all, with {_idQuery}<item UUID>, 32 hex digits";
                return false;
            }

            path = path[..query];
        }

        var segments = path.Split('/');

        if (!CredentialFields.IsReleasable(field) && !(anyField && CredentialFields.IsAgentCustom(field)))
        {
            error = $"'{field}' is not a field; use {CredentialFields.Rule}";
            return false;
        }

        var decoded = new string[segments.Length];

        for (var i = 0; i < segments.Length; i++)
        {
            if (!TryDecode(segments[i], out decoded[i], out error))
            {
                return false;
            }

            if (i < segments.Length - 1 && decoded[i].Contains('/', StringComparison.Ordinal))
            {
                error = "a group name in a reference cannot hold '/'";
                return false;
            }
        }

        reference = new EntryReference(new EntryName(string.Join('/', decoded[..^1]), decoded[^1]), field, item is null ? null : UpperHex(item));
        error = string.Empty;
        return true;
    }

    /// <summary>Decodes one segment: non-empty, only unreserved characters and well-formed UTF-8 escapes, no control character.</summary>
    private static bool TryDecode(string segment, out string decoded, out string error)
    {
        decoded = string.Empty;

        if (segment.Length == 0)
        {
            error = "a reference has an empty segment";
            return false;
        }

        var bytes = new List<byte>(segment.Length);

        for (var i = 0; i < segment.Length; i++)
        {
            var c = segment[i];

            if (c == '%')
            {
                if (i + 2 >= segment.Length
                    || !byte.TryParse(segment.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var escaped))
                {
                    error = "a reference has a '%' that is not followed by two hex digits";
                    return false;
                }

                bytes.Add(escaped);
                i += 2;
            }
            else if (IsUnreserved(c))
            {
                bytes.Add((byte)c);
            }
            else
            {
                error = $"a reference cannot hold '{c}' unencoded";
                return false;
            }
        }

        try
        {
            decoded = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString([.. bytes]);
        }
        catch (DecoderFallbackException)
        {
            error = "a reference has an escape that is not UTF-8";
            return false;
        }

        if (decoded.Any(char.IsControl))
        {
            decoded = string.Empty;
            error = "a reference cannot name a control character";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static string Encode(string segment)
    {
        var encoded = new StringBuilder(segment.Length);

        foreach (var b in Encoding.UTF8.GetBytes(segment))
        {
            if (b < 0x80 && IsUnreserved((char)b))
            {
                encoded.Append((char)b);
            }
            else
            {
                encoded.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return encoded.ToString();
    }

    private static bool IsItemId(string item) => item.Length == 32 && item.All(char.IsAsciiHexDigit);

    private static bool IsUnreserved(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~';
}
