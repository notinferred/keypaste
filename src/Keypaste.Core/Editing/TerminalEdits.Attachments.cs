using Keypaste.Messages.Requests;

namespace Keypaste.Core.Editing;

// set --attach and rm --attachment: an item's attachments, named and sized and never shown.
public static partial class TerminalEdits
{
    private static EditCheck CheckAttach(Vault vault, AttachFile attach)
    {
        var named = Name(attach.Attachment);
        var size = new EntryAttachment(attach.Attachment, attach.Size).SizeText;

        if (vault.Find(attach.Name) is not { } entry)
        {
            return Vault.IsCreatable(attach.Name, out var refused)
                ? Ready(new EditPreview(
                    EditAction.Attach,
                    Shown(TerminalEdit.PathOf(attach.Name)),
                    [$"Creates {Shown(TerminalEdit.PathOf(attach.Name))} holding the file the terminal sent as the attachment {named}, {size}."])
                {
                    Creates = true,
                })
                : Refused(EditRefusalKind.Invalid, refused);
        }

        var item = Shown(entry.Path);

        return Ready(new EditPreview(
            EditAction.Attach,
            item,
            [Holds(vault, EntryName.Of(entry), attach.Attachment)
                ? $"Replaces the attachment {named} on {item} with the file the terminal sent, {size}; {Fate(vault, EntryName.Of(entry), "what it held stays in history")}."
                : $"Adds the file the terminal sent to {item} as the attachment {named}, {size}."]));
    }

    private static EditResult ApplyAttach(Vault vault, AttachFile attach)
    {
        if (vault.Find(attach.Name) is not { } entry)
        {
            return CreateWithAttachment(vault, attach);
        }
        var on = EntryName.Of(entry);
        var replacing = Holds(vault, on, attach.Attachment);
        bool written;

        try
        {
            using var content = new MemoryStream(attach.Content!, writable: false);
            written = replacing
                ? vault.ReplaceAttachment(on, attach.Attachment, content, out _)
                : vault.AddAttachment(on, attach.Attachment, content, out _);
        }
        catch (VaultException refused)
        {
            return Refuse(EditRefusalKind.Invalid, refused.Message);
        }

        return written
            ? Done(new EditDone(EditAction.Attach, replacing ? EditOutcome.AttachmentReplaced : EditOutcome.AttachmentAdded, entry.Path)
            {
                Names = [attach.Attachment],
                Size = attach.Size,
            })
            : Refuse(EditRefusalKind.NotFound, $"no item '{Shown(TerminalEdit.PathOf(attach.Name))}'");
    }

    private static EditResult CreateWithAttachment(Vault vault, AttachFile attach)
    {
        try
        {
            using var content = new MemoryStream(attach.Content!, writable: false);
            vault.CreateEntryWithAttachment(attach.Name, attach.Attachment, content);
        }
        catch (VaultException refused)
        {
            return Refuse(EditRefusalKind.Invalid, refused.Message);
        }

        return Done(new EditDone(EditAction.Attach, EditOutcome.Created, TerminalEdit.PathOf(attach.Name))
        {
            Names = [attach.Attachment],
            Size = attach.Size,
        });
    }

    private static EditCheck CheckRemoveAttachment(Vault vault, RemoveAttachment remove)
    {
        if (vault.Find(remove.Item) is not { } entry)
        {
            return Refused(EditRefusalKind.NotFound, $"no item '{Shown(remove.Item)}'");
        }

        if (!Holds(vault, EntryName.Of(entry), remove.Attachment))
        {
            return Refused(EditRefusalKind.NotFound, NoAttachment(entry.Path, remove.Attachment));
        }

        return Ready(new EditPreview(
            EditAction.RemoveAttachment,
            Shown(entry.Path),
            [$"Removes the attachment {Name(remove.Attachment)} from {Shown(entry.Path)}; {Fate(vault, EntryName.Of(entry), "it stays in history")}."]));
    }

    private static EditResult ApplyRemoveAttachment(Vault vault, RemoveAttachment remove)
    {
        var entry = vault.Find(remove.Item)!;

        return vault.RemoveAttachment(EntryName.Of(entry), remove.Attachment, out _)
            ? Done(new EditDone(EditAction.RemoveAttachment, EditOutcome.AttachmentRemoved, entry.Path) { Names = [remove.Attachment] })
            : Refuse(EditRefusalKind.NotFound, NoAttachment(entry.Path, remove.Attachment));
    }

    private static bool Holds(Vault vault, EntryName item, string attachment) =>
        (vault.Attachments(item) ?? []).Any(held => string.Equals(held.Name, attachment, StringComparison.Ordinal));

    private static string NoAttachment(string item, string attachment) => $"'{Shown(item)}' has no attachment '{Name(attachment)}'";
}
