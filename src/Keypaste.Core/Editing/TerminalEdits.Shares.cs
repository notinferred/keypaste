using Keypaste.Core.Sharing;

namespace Keypaste.Core.Editing;

// share open --add and share revoke: a share link's item added, and the links this vault recorded ended or forgotten, named and never shown.
public static partial class TerminalEdits
{
    private static EditCheck CheckAddShared(Vault vault, AddSharedItem add)
    {
        var name = new EntryName(string.Empty, add.Title?.Trim() ?? ShareReceipt.FreeTitle(vault, add.Payload.Title));
        var title = Shown(name.Title);

        if (!Vault.IsCreatable(name, out var invalid))
        {
            return Refused(EditRefusalKind.Invalid, invalid);
        }

        if (vault.Find(name) is not null)
        {
            return Refused(EditRefusalKind.Invalid, $"'{title}' already exists");
        }

        var from = add.SharedBy is { } sender ? $"a share link {Prose(sender)} sent" : "a share link";
        var fields = add.Payload.Fields.Select(field => Name(field.Name)).Distinct(StringComparer.Ordinal).ToList();
        var standard = add.Payload.Fields.Where(field => field.IsStandard).ToDictionary(field => field.Name, field => field.Value, StringComparer.Ordinal);

        List<string> changes =
        [
            $"Creates {title} from {from}, holding its {Joined(fields)}.",
            "Tags it shared, and adds a line to its notes saying who shared it and when.",
            .. add.Payload.Fields
                .Where(field => !field.IsStandard && !FieldNameRules.IsWritable(field.Name, out _))
                .Select(field => $"Leaves out {Name(field.Name)}, a field keypaste does not write."),
            .. Planting(
                [
                    new("Its shared password", standard.GetValueOrDefault("password"), "Password"),
                    new("Its shared username", standard.GetValueOrDefault("username"), "UserName"),
                    new("Its shared URL", standard.GetValueOrDefault("url"), "URL"),
                    new("Its shared notes", standard.GetValueOrDefault("notes"), "Notes") { Plural = true },
                ],
                () => [.. add.Payload.Fields.Where(field => !field.IsStandard).Select(field => new EntryField(field.Name, IsProtected: field.Protected, IsReadOnly: false))]),
        ];

        return Ready(new EditPreview(EditAction.AddShared, title, changes) { Creates = true, Entry = name });
    }

    private static EditResult ApplyAddShared(Vault vault, AddSharedItem add, EditPreview preview)
    {
        ShareReceived received;

        try
        {
            received = ShareReceipt.AddItem(vault, add.Payload, preview.Entry!.Title, add.SharedBy);
        }
        catch (VaultException refused)
        {
            return Refuse(EditRefusalKind.Invalid, refused.Message);
        }

        return Done(new EditDone(EditAction.AddShared, EditOutcome.Created, received.Name.Title) { Names = received.Skipped, Entry = received.Name });
    }

    private static EditCheck CheckRevokeShare(Vault vault, RevokeShare revoke)
    {
        if (new ShareStore(vault).Find(revoke.Id, out var ambiguous) is not { } info)
        {
            return ambiguous
                ? Refused(EditRefusalKind.Invalid, $"more than one share starts with '{Name(revoke.Id)}'; give more of the id")
                : Refused(EditRefusalKind.NotFound, $"no share starts with '{Name(revoke.Id)}'");
        }

        var to = info.Recipient is { } recipient ? $", to {Prose(recipient)}" : string.Empty;

        return Ready(new EditPreview(
            EditAction.RevokeShare,
            Shown(info.What),
            [$"Ends the share link {Name(ShortId(info.Id))} to the {Name(info.Field)} of {Shown(info.What)}{to}, so it no longer opens, and forgets it."]));
    }

    private static EditCheck CheckForgetExpired(Vault vault, EditScene scene)
    {
        var expired = Expired(vault, scene);

        if (expired.Count == 0)
        {
            return new EditCheck { Unchanged = new EditDone(EditAction.ForgetExpiredShares, EditOutcome.Unchanged, string.Empty) };
        }

        return Ready(new EditPreview(
            EditAction.ForgetExpiredShares,
            Count(expired.Count, "expired share link"),
            [
                $"Forgets {Count(expired.Count, "share link")} past {(expired.Count == 1 ? "its" : "their")} expiry, which no longer open{(expired.Count == 1 ? "s" : string.Empty)}:",
                .. expired.Select(info => $"{Name(ShortId(info.Id))}, the {Name(info.Field)} of {Shown(info.What)}"),
            ]));
    }

    private static EditResult ApplyForgetExpired(Vault vault, EditScene scene)
    {
        var store = new ShareStore(vault);
        List<string> forgotten = [.. Expired(vault, scene).Where(info => store.Remove(info.Id)).Select(info => info.Id)];

        return Done(new EditDone(EditAction.ForgetExpiredShares, EditOutcome.SharesForgotten, Count(forgotten.Count, "expired share link")) { Names = forgotten });
    }

    private static List<ShareInfo> Expired(Vault vault, EditScene scene) =>
        [.. new ShareStore(vault).List().Where(info => info.Expires <= scene.Now)];

    /// <summary>A share's id as its list shows it, which a person types back to name it.</summary>
    internal static string ShortId(string id) => id[..Math.Min(8, id.Length)];
}
