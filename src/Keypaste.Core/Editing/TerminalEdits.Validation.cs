using Keypaste.Core.Online;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Editing;

public static partial class TerminalEdits
{
    /// <summary>The rules that need no vault, as the CLI applies them before it opens one.</summary>
    /// <param name="edit">The edit as sent.</param>
    /// <param name="reason">Why the edit is refused, or empty.</param>
    /// <returns>Whether the edit may be checked against a vault.</returns>
    public static bool TryValidate(this TerminalEdit edit, out string reason)
    {
        ArgumentNullException.ThrowIfNull(edit);

        reason = string.Empty;
        return edit switch
        {
            AddItem request => Validate(request, out reason),
            SetPassword request => Validate(request, out reason),
            SetFields request => Validate(request, out reason),
            SetDetails request => Validate(request, out reason),
            RemoveItem request => Validate(request, out reason),
            RotatePassword request => Validate(request, out reason),
            RemoveField request => Validate(request, out reason),
            EnvSetKey request => Validate(request, out reason),
            EnvRemoveKey request => Validate(request, out reason),
            EnvPullFile request => Validate(request, out reason),
            TagItem request => Validate(request, out reason),
            AttachFile request => Validate(request, out reason),
            RemoveAttachment request => Validate(request, out reason),
            AddSharedItem request => Validate(request, out reason),
            RevokeShare request => Validate(request, out reason),
            ForgetExpiredShares => true,
            CreateShare request => Validate(request, out reason),
            _ => throw new ArgumentOutOfRangeException(nameof(edit)),
        };
    }

    private static bool Validate(AddItem edit, out string reason)
    {
        if (!TryName(edit.Name, out reason))
        {
            return false;
        }

        if (!Vault.IsCreatable(edit.Name, out reason))
        {
            return false;
        }

        return TrySecret(edit.Password, out reason);
    }

    private static bool Validate(SetPassword edit, out string reason) => TryName(edit.Name, out reason) && TrySecret(edit.Password, out reason);

    private static bool Validate(SetFields edit, out string reason)
    {
        if (!TryName(edit.Name, out reason))
        {
            return false;
        }

        if (edit.Fields.Count is 0 or > SetFields.MaximumFields)
        {
            reason = $"give between 1 and {SetFields.MaximumFields} fields";
            return false;
        }

        HashSet<string> named = new(StringComparer.Ordinal);

        foreach (var field in edit.Fields)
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

    private static bool Validate(SetDetails edit, out string reason)
    {
        if (!TryName(edit.Name, out reason))
        {
            return false;
        }

        if (edit.Username is null && edit.Url is null && edit.Notes is null)
        {
            reason = "give the username, URL or notes to set";
            return false;
        }

        if (edit.PasswordIfNew is { } ifNew && (edit.Password is not null || ifNew.Text is null))
        {
            reason = "a password for a new item only is typed, and is the only password given";
            return false;
        }

        return TrySecret(edit.Password, out reason);
    }

    private static bool Validate(RemoveItem edit, out string reason)
    {
        reason = edit.Item.Length == 0 ? "the item name cannot be empty" : string.Empty;
        return reason.Length == 0;
    }

    private static bool Validate(RotatePassword edit, out string reason) => TryName(edit.Name, out reason) && edit.Recipe.TryValidate(out reason);

    private static bool Validate(RemoveField edit, out string reason) => FieldNameRules.IsWritable(edit.Field, out reason);

    private static bool Validate(EnvSetKey edit, out string reason)
    {
        if (edit.Key.Length == 0)
        {
            reason = "the variable name cannot be empty";
            return false;
        }

        if (edit.Type is { } type && !EnvStore.IsSettableType(type, out reason))
        {
            return false;
        }

        return TryProfile(edit.Environment, out reason) && TrySecret(edit.Value, out reason);
    }

    private static bool Validate(EnvRemoveKey edit, out string reason) => TryProfile(edit.Environment, out reason);

    private static bool Validate(EnvPullFile edit, out string reason)
    {
        if (!EnvConvention.IsValidProject(edit.Project, out reason) || !TryProfile(edit.Environment, out reason))
        {
            return false;
        }

        if (edit.FromItem is null && !DotEnv.TryParse(edit.Text, out var document))
        {
            reason = $"the file has {document.Problems.Count} problem(s); nothing was imported";
            return false;
        }

        return true;
    }

    private static bool Validate(TagItem edit, out string reason) => ProjectTag.TryFor(edit.Project, edit.Environment, out _, out reason);

    private static bool Validate(AttachFile edit, out string reason)
    {
        if (!TryName(edit.Name, out reason) || !VaultNameRules.IsValidAttachmentName(edit.Attachment, out reason))
        {
            return false;
        }

        if (edit.Size is < 0 or > EntryAttachment.MaximumSize)
        {
            reason = $"the file is larger than {EntryAttachment.MaximumSize / (1024 * 1024)} MiB, the most keypaste attaches";
            return false;
        }

        if (edit.Sha256.Length != 64 || !edit.Sha256.All(char.IsAsciiHexDigitLower))
        {
            reason = "the file's digest is not a SHA-256";
            return false;
        }

        if (edit.Content is null)
        {
            return true;
        }

        if (edit.Content.Length != edit.Size)
        {
            reason = "the file did not arrive whole; nothing was written";
            return false;
        }

        if (!string.Equals(AttachFile.Digest(edit.Content), edit.Sha256, StringComparison.Ordinal))
        {
            reason = "the file that arrived is not the one the terminal named; nothing was written";
            return false;
        }

        return true;
    }

    private static bool Validate(RemoveAttachment edit, out string reason)
    {
        reason = edit.Item.Length == 0 ? "the item name cannot be empty" : edit.Attachment.Length == 0 ? "the attachment name cannot be empty" : string.Empty;
        return reason.Length == 0;
    }

    private static bool Validate(AddSharedItem edit, out string reason)
    {
        reason = edit.Title is { } title && title.Trim().Length == 0 ? "the item name cannot be empty"
            : edit.Payload.Fields.Count == 0 ? "the link held nothing to add"
            : !ShareCrypto.Fits(edit.Payload) ? "the link held more than a share link holds"
            : string.Empty;
        return reason.Length == 0;
    }

    private static bool Validate(RevokeShare edit, out string reason)
    {
        reason = edit.Id.Length < RevokeShare.MinimumIdLength ? "give at least the first 6 characters of the id" : string.Empty;
        return reason.Length == 0;
    }

    private static bool Validate(CreateShare edit, out string reason)
    {
        reason = edit.Item.Length == 0 ? "the item name cannot be empty"
            : !Enum.IsDefined(edit.Seal) ? "the link's seal is not one keypaste makes"
            : (edit.Seal == ShareSeal.Typed) != (edit.Passphrase is not null) ? "a passphrase goes only with a link sealed by a typed one"
            : edit.Passphrase is not null && !ShareService.IsValidPassphrase(edit.Passphrase) ? ShareService.PassphraseLengthRule
            : ShareService.Validate(new ShareRequest(new EntryName(string.Empty, edit.Item), ShareContents.OfWord(edit.Field), edit.Ttl, edit.Views, null, edit.Recipient)) ?? string.Empty;
        return reason.Length == 0;
    }

    /// <summary>Whether a terminal may name this item: a title, a group spelled as the vault stores it, and not keypaste's own group.</summary>
    private static bool TryName(EntryName name, out string error)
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
            error = $"{EntryNameSanitizer.SanitizePath(TerminalEdit.PathOf(name)).Text} is keypaste's own group; it cannot be written here";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TrySecret(NewSecret? secret, out string error)
    {
        if (secret?.Recipe is { } recipe && !recipe.TryValidate(out error))
        {
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryProfile(string environment, out string error) =>
        EnvProfileNames.IsValid(environment, out error);
}
