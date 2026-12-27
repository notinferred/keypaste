
namespace Keypaste.Core.Requests;

/// <summary>Which change a terminal asks for, one per CLI verb that edits items.</summary>
public enum EditAction
{
    /// <summary><c>keypaste add</c> from a 1.0.0 command line, and an agent's save of a new item.</summary>
    Add = 0,

    /// <summary><c>keypaste set</c>.</summary>
    Set = 1,

    /// <summary><c>keypaste set --field</c>.</summary>
    SetFields = 2,

    /// <summary><c>keypaste rm</c>.</summary>
    Remove = 3,

    /// <summary><c>keypaste rotate</c> from a 1.0.0 command line.</summary>
    Rotate = 4,

    /// <summary><c>keypaste rm --field</c>.</summary>
    RemoveField = 5,

    /// <summary><c>keypaste project set</c>.</summary>
    EnvSet = 6,

    /// <summary><c>keypaste project rm</c>.</summary>
    EnvRemove = 7,

    /// <summary><c>keypaste project import</c>.</summary>
    EnvPull = 8,

    /// <summary><c>keypaste project tag</c>.</summary>
    EnvTag = 9,

    /// <summary><c>keypaste project untag</c>.</summary>
    EnvUntag = 10,

    /// <summary><c>keypaste set --username</c>, <c>--url</c> or <c>--notes</c>.</summary>
    SetDetails = 11,

    /// <summary><c>keypaste set --attach</c>.</summary>
    Attach = 12,

    /// <summary><c>keypaste rm --attachment</c>.</summary>
    RemoveAttachment = 13,

    /// <summary><c>keypaste share open --add</c>.</summary>
    AddShared = 14,

    /// <summary><c>keypaste share revoke</c> with an id.</summary>
    RevokeShare = 15,

    /// <summary><c>keypaste share revoke --expired</c>.</summary>
    ForgetExpiredShares = 16,

    /// <summary><c>keypaste share &lt;item&gt;</c>.</summary>
    CreateShare = 17,
}

/// <summary>A new secret: the text a person typed or piped, or a recipe the vault's holder generates from.</summary>
/// <remarks>Its text never reaches a string a person or a log reads: <see cref="ToString"/> names only which it is.</remarks>
public sealed record NewSecret
{
    private NewSecret(string? text, SecretRecipe? recipe)
    {
        Text = text;
        Recipe = recipe;
    }

    /// <summary>The value, or null while a recipe has not been generated from.</summary>
    public string? Text { get; }

    /// <summary>What it is generated from, or null when a person gave it.</summary>
    public SecretRecipe? Recipe { get; }

    /// <summary>A value a person gave.</summary>
    /// <param name="text">The value.</param>
    /// <returns>The secret.</returns>
    public static NewSecret Of(string text) => new(text ?? throw new ArgumentNullException(nameof(text)), null);

    /// <summary>A value to generate where the edit is made, so it never crosses to the vault's holder.</summary>
    /// <param name="recipe">What to generate.</param>
    /// <returns>The secret.</returns>
    public static NewSecret Generated(SecretRecipe recipe) => new(null, recipe);

    /// <summary>This secret with its value generated, when it is a recipe not yet generated from.</summary>
    /// <exception cref="ArgumentException">The recipe is invalid.</exception>
    internal NewSecret Generate()
    {
        if (Text is not null)
        {
            return this;
        }

        using var generated = new SecretBuffer();
        PasswordGenerator.Append(Recipe!.Value, generated);
        return new NewSecret(new string(generated.Value), Recipe);
    }

    /// <summary>What a person is told it is, never the value.</summary>
    /// <param name="noun">What a character secret is called here.</param>
    /// <returns>Such as <c>a generated 20-character password</c> or <c>the password the terminal sent</c>.</returns>
    public string Describe(string noun) => Recipe is { } recipe ? $"a generated {recipe.Describe(noun)}" : $"the {noun} the terminal sent";

    /// <inheritdoc/>
    public override string ToString() => Describe("value");
}

/// <summary>
/// One change a terminal makes to a vault, as the CLI runs it on a vault it opened and as the vault's
/// holder runs it when the CLI hands it over.
/// </summary>
/// <remarks>
/// A value is optional so the same edit can be checked before anything is typed; it is applied only
/// with every value present. <see cref="ToString"/> is sealed, so no record below prints a value.
/// </remarks>
public abstract record TerminalEdit
{
    /// <summary>Which change this is.</summary>
    public abstract EditAction Action { get; }

    /// <summary>The verb, as a person types it after <c>keypaste</c>.</summary>
    public string Verb => VerbOf(Action);

    /// <summary>The verb for one action.</summary>
    /// <param name="action">The action.</param>
    /// <returns>Such as <c>set</c> or <c>project import</c>.</returns>
    public static string VerbOf(EditAction action) => action switch
    {
        EditAction.Add or EditAction.Set or EditAction.SetFields or EditAction.SetDetails => "set",
        EditAction.Remove => "rm",
        EditAction.Rotate => "rotate",
        EditAction.RemoveField => "rm --field",
        EditAction.EnvSet => "project set",
        EditAction.EnvRemove => "project rm",
        EditAction.EnvPull => "project import",
        EditAction.EnvTag => "project tag",
        EditAction.EnvUntag => "project untag",
        EditAction.Attach => "set --attach",
        EditAction.RemoveAttachment => "rm --attachment",
        EditAction.AddShared => "share open --add",
        EditAction.RevokeShare => "share revoke",
        EditAction.ForgetExpiredShares => "share revoke --expired",
        EditAction.CreateShare => "share",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    /// <summary>Whether every value the edit writes is present, which applying it needs.</summary>
    public abstract bool IsComplete { get; }

    /// <summary>The item, or the project and environment, as the terminal typed it, so it says nothing of what the vault holds.</summary>
    public string Subject => this switch
    {
        AddItem add => PathOf(add.Name),
        SetPassword set => PathOf(set.Name),
        SetFields set => PathOf(set.Name),
        SetDetails set => PathOf(set.Name),
        RotatePassword rotate => PathOf(rotate.Name),
        AttachFile attach => PathOf(attach.Name),
        RemoveItem remove => remove.Item,
        RemoveField remove => remove.Item,
        RemoveAttachment remove => remove.Item,
        TagItem tag => tag.Item,
        EnvSetKey env => $"{env.Project}/{env.Environment}",
        EnvRemoveKey env => $"{env.Project}/{env.Environment}",
        EnvPullFile pull => $"{pull.Project}/{pull.Environment}",
        AddSharedItem add => add.Title ?? add.Payload.Title,
        RevokeShare revoke => $"share {revoke.Id}",
        ForgetExpiredShares => "expired share links",
        CreateShare create => create.Item,
        _ => string.Empty,
    };

    /// <summary>The rules that need no vault, as the CLI applies them before it opens one.</summary>
    /// <param name="reason">Why the edit is refused, or empty.</param>
    /// <returns>Whether the edit may be checked against a vault.</returns>
    public abstract bool TryValidate(out string reason);

    /// <inheritdoc/>
    public sealed override string ToString() => $"keypaste {Verb}";

    /// <summary>Whether a terminal may name this item: a title, a group spelled as the vault stores it, and not keypaste's own group.</summary>
    internal static bool TryName(EntryName name, out string error)
    {
        if (name.Title.Length == 0)
        {
            error = "the item name cannot be empty";
            return false;
        }

        if (!string.Equals(WrittenGroup.Normalize(name.GroupPath), name.GroupPath, StringComparison.Ordinal))
        {
            error = "the item's group is not spelled as the vault stores it";
            return false;
        }

        if (ReservedGroups.IsReserved(name.GroupPath))
        {
            error = $"{EntryNameSanitizer.SanitizePath(PathOf(name)).Text} is keypaste's own group; it cannot be written here";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private protected static bool TrySecret(NewSecret? secret, out string error)
    {
        if (secret?.Recipe is { } recipe && !recipe.TryValidate(out error))
        {
            return false;
        }

        error = string.Empty;
        return true;
    }

    private protected static bool TryProfile(string environment, out string error) =>
        EnvProfileNames.IsValid(environment, out error);

    /// <summary>The path a person types for a name.</summary>
    internal static string PathOf(EntryName name) => name.GroupPath.Length == 0 ? name.Title : name.GroupPath + "/" + name.Title;
}

/// <summary>A new item, its password given or generated: an agent's save, and <c>keypaste add</c> from a 1.0.0 command line.</summary>
/// <param name="Name">Where it goes.</param>
/// <param name="Username">Its username, or empty.</param>
/// <param name="Url">Its URL, or empty.</param>
/// <param name="Notes">Its notes, or empty.</param>
/// <param name="Password">Its password, or null before it is read.</param>
public sealed record AddItem(EntryName Name, string Username, string Url, string Notes, NewSecret? Password) : TerminalEdit
{
    /// <inheritdoc/>
    public override EditAction Action => EditAction.Add;

    /// <inheritdoc/>
    public override bool IsComplete => Password is not null;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason)
    {
        if (!TryName(Name, out reason))
        {
            return false;
        }

        if (!Vault.IsCreatable(Name, out reason))
        {
            return false;
        }

        return TrySecret(Password, out reason);
    }
}

/// <summary><c>keypaste set</c>: creates an item, or replaces its password.</summary>
/// <param name="Name">The item.</param>
/// <param name="Password">The new password, or null before it is read.</param>
public sealed record SetPassword(EntryName Name, NewSecret? Password) : TerminalEdit
{
    /// <inheritdoc/>
    public override EditAction Action => EditAction.Set;

    /// <inheritdoc/>
    public override bool IsComplete => Password is not null;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason) => TryName(Name, out reason) && TrySecret(Password, out reason);
}

/// <summary><c>keypaste set --field</c>: custom fields of an item that exists, in one revision.</summary>
/// <param name="Name">The item.</param>
/// <param name="Fields">Each field once, with its value once read; a new one takes <see cref="FieldWrite.Type"/>, which decides whether it is protected, and an existing one keeps its type and protection.</param>
public sealed record SetFields(EntryName Name, IReadOnlyList<FieldWrite> Fields) : TerminalEdit
{
    /// <summary>The most fields one edit sets.</summary>
    public const int MaximumFields = 64;

    /// <inheritdoc/>
    public override EditAction Action => EditAction.SetFields;

    /// <inheritdoc/>
    public override bool IsComplete => Fields.All(write => write.Value is not null);

    /// <inheritdoc/>
    /// <remarks>A Reference's text must be a whole reference (<see cref="FieldReferences.IsReference"/>).</remarks>
    public override bool TryValidate(out string reason)
    {
        if (!TryName(Name, out reason))
        {
            return false;
        }

        if (Fields.Count is 0 or > MaximumFields)
        {
            reason = $"give between 1 and {MaximumFields} fields";
            return false;
        }

        HashSet<string> named = new(StringComparer.Ordinal);

        foreach (var field in Fields)
        {
            if (!FieldNameRules.IsWritable(field.Name, out reason))
            {
                return false;
            }

            if (!named.Add(field.Name))
            {
                reason = $"--field '{field.Name}' is given twice";
                return false;
            }

            if (field.Protect is not null)
            {
                reason = "a new field's type decides whether it is protected";
                return false;
            }

            if (field.Type is { } type && !FieldTypes.IsForText(type))
            {
                reason = $"a {FieldTypes.Word(type)} is not set as a field's text";
                return false;
            }

            if (field.Value is { } text && FieldReferences.Unkept(text) is { } unkept)
            {
                reason = $"--field '{field.Name}' {unkept}";
                return false;
            }

            // A Reference holds only a whole reference, so its text is never released as a value in its place.
            if (field.Type == FieldType.Reference && field.Value is { } value && !FieldReferences.IsReference(value))
            {
                reason = $"--field '{field.Name}' is typed reference, so its value is a whole {{REF:<T|U|P|A|N>@I:<UUID>}} or kp:///<group>/<title>?id=<UUID>#<field>";
                return false;
            }
        }

        return true;
    }
}

/// <summary><c>keypaste set --username</c>, <c>--url</c> or <c>--notes</c>: creates an item, or sets those of the one there.</summary>
/// <param name="Name">The item.</param>
/// <param name="Username">Its new username, or null to leave it.</param>
/// <param name="Url">Its new URL, or null to leave it.</param>
/// <param name="Notes">Its new notes, or null to leave them.</param>
/// <param name="Password">Its new password, or null to leave it; a new item is refused without one.</param>
public sealed record SetDetails(EntryName Name, string? Username, string? Url, string? Notes, NewSecret? Password) : TerminalEdit
{
    /// <summary>The password a new item takes, left unused on an item already there, since a terminal gives it without knowing which it is.</summary>
    public NewSecret? PasswordIfNew { get; init; }

    /// <summary>This edit once it is known whether the item is new, so it holds the one password it writes.</summary>
    /// <param name="isNew">Whether the vault has no such item.</param>
    internal SetDetails Settled(bool isNew) => this with { Password = Password ?? (isNew ? PasswordIfNew : null), PasswordIfNew = null };

    /// <inheritdoc/>
    public override EditAction Action => EditAction.SetDetails;

    /// <inheritdoc/>
    public override bool IsComplete => true;

    /// <summary>The standard fields it writes, in the order the CLI names them: <c>username</c>, <c>url</c>, <c>notes</c>, then <c>password</c>.</summary>
    public IReadOnlyList<string> Written =>
        [.. new[] { ("username", Username), ("url", Url), ("notes", Notes) }.Where(part => part.Item2 is not null).Select(part => part.Item1), .. Password is null ? Array.Empty<string>() : ["password"]];

    /// <inheritdoc/>
    public override bool TryValidate(out string reason)
    {
        if (!TryName(Name, out reason))
        {
            return false;
        }

        if (Username is null && Url is null && Notes is null)
        {
            reason = "give the username, URL or notes to set";
            return false;
        }

        if (PasswordIfNew is { } ifNew && (Password is not null || ifNew.Text is null))
        {
            reason = "a password for a new item only is typed, and is the only password given";
            return false;
        }

        return TrySecret(Password, out reason);
    }
}

/// <summary><c>keypaste rm</c>: an item, to the recycle bin when the vault keeps one.</summary>
/// <param name="Item">The item's path, as typed.</param>
public sealed record RemoveItem(string Item) : TerminalEdit
{
    /// <inheritdoc/>
    public override EditAction Action => EditAction.Remove;

    /// <inheritdoc/>
    public override bool IsComplete => true;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason)
    {
        reason = Item.Length == 0 ? "the item name cannot be empty" : string.Empty;
        return reason.Length == 0;
    }
}

/// <summary><c>keypaste rotate</c> from a 1.0.0 command line: a new generated password, generated where the edit is applied.</summary>
/// <param name="Name">The item.</param>
/// <param name="Recipe">What to generate.</param>
public sealed record RotatePassword(EntryName Name, SecretRecipe Recipe) : TerminalEdit
{
    /// <inheritdoc/>
    public override EditAction Action => EditAction.Rotate;

    /// <inheritdoc/>
    public override bool IsComplete => true;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason) => TryName(Name, out reason) && Recipe.TryValidate(out reason);
}

/// <summary><c>keypaste rm --field</c>: one custom field, whose value stays in history.</summary>
/// <param name="Item">The item's path, as typed.</param>
/// <param name="Field">The field's name.</param>
public sealed record RemoveField(string Item, string Field) : TerminalEdit
{
    /// <inheritdoc/>
    public override EditAction Action => EditAction.RemoveField;

    /// <inheritdoc/>
    public override bool IsComplete => true;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason) => FieldNameRules.IsWritable(Field, out reason);
}

/// <summary><c>keypaste project set</c>: one variable of a project's environment.</summary>
/// <param name="Project">The project.</param>
/// <param name="Environment">The environment.</param>
/// <param name="Key">The variable's name.</param>
/// <param name="Entry">The path <c>--entry</c> names, or null.</param>
/// <param name="Value">The value, or null before it is read.</param>
/// <param name="Type">The type <c>--type</c> names, or null to guess a new variable's and keep an existing one's.</param>
public sealed record EnvSetKey(string Project, string Environment, string Key, string? Entry, NewSecret? Value, FieldType? Type = null) : TerminalEdit
{
    /// <inheritdoc/>
    public override EditAction Action => EditAction.EnvSet;

    /// <inheritdoc/>
    public override bool IsComplete => Value is not null;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason)
    {
        if (Key.Length == 0)
        {
            reason = "the variable name cannot be empty";
            return false;
        }

        if (Type is { } type && !EnvStore.IsSettableType(type, out reason))
        {
            return false;
        }

        return TryProfile(Environment, out reason) && TrySecret(Value, out reason);
    }
}

/// <summary><c>keypaste project rm</c>: one variable, whose value stays in its item's history.</summary>
/// <param name="Project">The project.</param>
/// <param name="Environment">The environment.</param>
/// <param name="Key">The variable's name.</param>
/// <param name="Entry">The path <c>--entry</c> names, or null.</param>
public sealed record EnvRemoveKey(string Project, string Environment, string Key, string? Entry) : TerminalEdit
{
    /// <inheritdoc/>
    public override EditAction Action => EditAction.EnvRemove;

    /// <inheritdoc/>
    public override bool IsComplete => true;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason) => TryProfile(Environment, out reason);
}

/// <summary><c>keypaste project import</c>: a <c>.env</c> file's variables, all or none.</summary>
/// <param name="Project">The project.</param>
/// <param name="Environment">The environment.</param>
/// <param name="Entry">The path <c>--entry</c> names, or null.</param>
/// <param name="Text">The file, decoded; parsed again wherever the edit is checked.</param>
/// <param name="Link">Whether a variable whose value one other item's field holds is linked to that field rather than copied (<see cref="EnvImport.LinkOffers"/>).</param>
/// <param name="FromItem">The path of an item whose <c>.env</c> text is imported in place of <paramref name="Text"/> (<see cref="EnvImport.TryTextOf"/>), read wherever the edit is checked; null for the text given.</param>
public sealed record EnvPullFile(string Project, string Environment, string? Entry, string Text, bool Link = false, string? FromItem = null) : TerminalEdit
{
    /// <inheritdoc/>
    public override EditAction Action => EditAction.EnvPull;

    /// <inheritdoc/>
    public override bool IsComplete => true;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason)
    {
        if (!EnvConvention.IsValidProject(Project, out reason) || !TryProfile(Environment, out reason))
        {
            return false;
        }

        if (FromItem is null && !DotEnv.TryParse(Text, out var document))
        {
            reason = $"the file has {document.Problems.Count} problem(s); nothing was imported";
            return false;
        }

        return true;
    }
}

/// <summary><c>keypaste project tag</c> and <c>untag</c>: an item into or out of an environment by its own tag.</summary>
/// <param name="Project">The project.</param>
/// <param name="Environment">The environment.</param>
/// <param name="Item">The item's path, as typed.</param>
/// <param name="Tagging">Whether the tag is added rather than removed.</param>
public sealed record TagItem(string Project, string Environment, string Item, bool Tagging) : TerminalEdit
{
    /// <inheritdoc/>
    public override EditAction Action => Tagging ? EditAction.EnvTag : EditAction.EnvUntag;

    /// <inheritdoc/>
    public override bool IsComplete => true;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason) => ProjectTag.TryFor(Project, Environment, out _, out reason);
}

/// <summary><c>keypaste set --attach</c>: a file attached to an item that exists, or replacing its attachment of that name.</summary>
/// <param name="Name">The item.</param>
/// <param name="Attachment">The attachment's name.</param>
/// <param name="Size">The file's length in bytes, which the bytes that arrive must match.</param>
/// <param name="Sha256">The file's SHA-256 in lowercase hex, which the bytes that arrive must match.</param>
/// <remarks>
/// The bytes travel apart from the edit to the vault's holder, in parts, so the edit carries only their length and digest,
/// and the holder joins them to it before it is checked. Its <see cref="TerminalEdit.ToString"/> never prints them.
/// </remarks>
public sealed record AttachFile(EntryName Name, string Attachment, int Size, string Sha256) : TerminalEdit
{
    /// <summary>The file's bytes, or null before they are joined to the edit.</summary>
    public byte[]? Content { get; init; }

    /// <summary>The edit for a file's bytes, naming their length and digest.</summary>
    /// <param name="name">The item.</param>
    /// <param name="attachment">The attachment's name.</param>
    /// <param name="content">The file's bytes, which the edit holds and does not copy.</param>
    /// <returns>The edit.</returns>
    public static AttachFile Of(EntryName name, string attachment, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);

        return new AttachFile(name, attachment, content.Length, Digest(content)) { Content = content };
    }

    /// <inheritdoc/>
    public override EditAction Action => EditAction.Attach;

    /// <inheritdoc/>
    public override bool IsComplete => Content is not null;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason)
    {
        if (!TryName(Name, out reason) || !VaultNameRules.IsValidAttachmentName(Attachment, out reason))
        {
            return false;
        }

        if (Size is < 0 or > EntryAttachment.MaximumSize)
        {
            reason = $"the file is larger than {EntryAttachment.MaximumSize / (1024 * 1024)} MiB, the most keypaste attaches";
            return false;
        }

        if (Sha256.Length != 64 || !Sha256.All(char.IsAsciiHexDigitLower))
        {
            reason = "the file's digest is not a SHA-256";
            return false;
        }

        if (Content is null)
        {
            return true;
        }

        if (Content.Length != Size)
        {
            reason = "the file did not arrive whole; nothing was written";
            return false;
        }

        if (!string.Equals(Digest(Content), Sha256, StringComparison.Ordinal))
        {
            reason = "the file that arrived is not the one the terminal named; nothing was written";
            return false;
        }

        return true;
    }

    private static string Digest(byte[] content) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content));
}

/// <summary><c>keypaste rm --attachment</c>: one attachment, which stays in the item's history.</summary>
/// <param name="Item">The item's path, as typed.</param>
/// <param name="Attachment">The attachment's name, matched exactly.</param>
public sealed record RemoveAttachment(string Item, string Attachment) : TerminalEdit
{
    /// <inheritdoc/>
    public override EditAction Action => EditAction.RemoveAttachment;

    /// <inheritdoc/>
    public override bool IsComplete => true;

    /// <inheritdoc/>
    public override bool TryValidate(out string reason)
    {
        reason = Item.Length == 0 ? "the item name cannot be empty" : Attachment.Length == 0 ? "the attachment name cannot be empty" : string.Empty;
        return reason.Length == 0;
    }
}
