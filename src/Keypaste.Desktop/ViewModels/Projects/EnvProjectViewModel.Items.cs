using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

// Where a variable's value comes from when it is not typed in the project: the item, opening it, and taking it out of a stage.
internal sealed partial class EnvProjectViewModel
{
    /// <summary>Opens an item in its own place, as the window does it.</summary>
    internal Action<EntryName>? OpenItem { get; init; }

    /// <summary>Says an outcome with a button that takes it back.</summary>
    internal Action<string, ToastAction>? OfferUndo { get; init; }

    /// <summary>Whether an item is the project's own, made for a value typed in it.</summary>
    private bool IsOwn(EntryName item) => string.Equals(item.GroupPath, EnvConvention.GroupPath(Name), StringComparison.Ordinal);

    private static string IconOf(Vault vault, EntryName item) => EntryKinds.Icon(vault.Find(item) is { } entry ? EntryKinds.Of(entry) : default);

    private static ReferenceSource? Followed(Vault vault, EnvSource source)
    {
        try
        {
            return vault.FollowReference(source.Entry, source.Field)?.Reached;
        }
        catch (VaultException)
        {
            return null;
        }
    }

    /// <summary>Gives a row where its value comes from and what its menu does about it.</summary>
    private EnvKeyRow Sourced(EnvKeyRow row)
    {
        var follows = row.Variable?.Follows;
        var held = row.Selected.IsOwn ? null : row.Variable?.Source.Entry;
        var opens = follows?.Item ?? held;

        return row with
        {
            Follows = follows is null ? null : $"{TitleOf(follows.Item)} › {EntryNameSanitizer.Sanitize(follows.Field).Text}",
            Open = opens is null ? null : new RelayCommand(() => OpenItem?.Invoke(opens)),
            OpenLabel = opens is null ? string.Empty : UseText.OpenNamed(TitleOf(opens)),
            OpenIcon = row.Variable?.ItemIcon,
            TakeOut = held is null ? null : new AsyncRelayCommand(() => TakeOutAsync(held, SelectedProfile)),
        };
    }

    /// <summary>Takes an item out of a stage by every tag of its own that puts it there, and offers to put it back; the item and its fields stay.</summary>
    private async Task TakeOutAsync(EntryName item, string stage)
    {
        CloseForms();
        CloseEntryForms();
        List<string> tags = [];
        var save = Setup.PrepareSave();
        var write = await save.WriteAsync(
            vault =>
            {
                tags =
                [
                    .. (vault.Tags(item) ?? []).Where(tag => ProjectTag.Read(tag) is { Kind: ProjectTagKind.Member } read
                        && string.Equals(read.Project, Name, StringComparison.Ordinal)
                        && string.Equals(read.Environment, stage, StringComparison.Ordinal)),
                ];
                return tags.Count > 0 && vault.RemoveTags(item, tags);
            },
            undoes: true).ConfigureAwait(true);
        var shown = EntryNameSanitizer.Sanitize(stage).Text;

        if (write.Outcome == WriteOutcome.NothingToSave)
        {
            _report($"{EntryName.Shown(item)} is no longer in {shown}, so nothing was written. Check the list, then try again.");
            Reload();
            return;
        }

        if (write.Problem("make this change again") is { } problem)
        {
            _report(problem);
            Reload();
            return;
        }

        await Setup.SavedAsync(save).ConfigureAwait(true);
        ReloadWithProjects();
        var said = UseText.TookOut(TitleOf(item), shown);

        if (OfferUndo is { } offer)
        {
            offer(said, new ToastAction(Strings.Undo, () => _ = PutBackAsync(item, tags)));
        }
        else
        {
            _announce(said, ToastTone.Success);
        }
    }

    private async Task PutBackAsync(EntryName item, IReadOnlyList<string> tags)
    {
        var save = Setup.PrepareSave();
        var write = await save.WriteAsync(
            vault =>
            {
                var changed = false;

                foreach (var tag in tags)
                {
                    changed |= vault.AddTag(item, tag);
                }

                return changed;
            },
            undoes: true).ConfigureAwait(true);

        if (write.Outcome == WriteOutcome.NothingToSave)
        {
            _announce(UseText.CouldNotPutBack(TitleOf(item)), ToastTone.Warning);
        }
        else if (write.Problem("put it back again") is { } problem)
        {
            _announce(problem, ToastTone.Warning);
        }
        else
        {
            await Setup.SavedAsync(save).ConfigureAwait(true);
        }

        _screenChanged();
    }
}
