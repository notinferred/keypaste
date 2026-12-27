using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

// Delete project… and Remove environment…, each asked in the one sheet that lists what goes.
internal sealed partial class EnvProjectViewModel
{
    // As many of an environment's own keys as its sheet names before it counts the rest.
    private const int _mostNamed = 3;

    /// <summary>What the sheet asks, or null while none waits for an answer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingRemoval))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRemovalCommand))]
    internal partial ProjectRemoval? Removal { get; private set; }

    internal bool IsConfirmingRemoval => Removal is not null;

    [RelayCommand(CanExecute = nameof(CanChange))]
    private void BeginDelete()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        CloseForms();
        var deletion = ProjectDeletion.Preview(vault, Name);
        var looser = _session.LooserOnceOut(vault, deletion.ToUntag);
        Removal = new ProjectRemoval(
            UseText.DeleteEnvironment(DisplayName),
            deletion.Recycles || deletion.ToTrash.Count == 0 ? Strings.DeleteProjectStatement : Strings.DeleteProjectErasingStatement,
            [
                new("braces", string.Join(" · ", Table.Environments.Select(environment => EntryNameSanitizer.Sanitize(environment).Text)), UseText.EnvironmentsAndKeys(Table.Environments.Count, Table.Keys.Count)),
                .. Files.Folders.Select(folder => new ProjectRemovalRow("folder", ShownPath.Of(folder.Path), Strings.LinkedFolder) { IsPath = true }),
                .. Looser(looser),
            ],
            UseText.DeleteNamed(DisplayName),
            () => DeleteAsync(deletion, looser));
    }

    internal void BeginRemoveEnvironment(string stage)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        CloseForms();
        var removal = StageRemoval.Preview(vault, Name, stage);
        var looser = _session.LooserOnceOut(vault, removal.ToUntag);
        var shown = EntryNameSanitizer.Sanitize(stage).Text;
        var trashed = removal.ToTrash.Select(entry => entry.Uuid).ToHashSet(StringComparer.Ordinal);
        var own = EnvResolution.List(vault, Name, stage).Sources.ToLookup(source => trashed.Contains(source.HeldBy.Uuid));
        List<string> typed = [.. own[true].Select(source => EntryNameSanitizer.Sanitize(source.Key).Text)];
        var linked = own[false].Count();
        var named = typed.Count > _mostNamed ? typed[.._mostNamed] : typed;
        var fate = removal.Recycles ? UseText.TypedInToTrash(shown) : UseText.TypedInErased(shown);

        Removal = new ProjectRemoval(
            UseText.RemoveStage(shown),
            typed.Count == 0 ? UseText.RemovesStage(shown) : removal.Recycles ? UseText.RemovesStageToTrash(shown) : UseText.RemovesStageErasing(shown),
            [
                .. named.Select(key => new ProjectRemovalRow("key", key, fate)),
                .. typed.Count > named.Count ? [new ProjectRemovalRow("key", UseText.AndMore(typed.Count - named.Count), string.Empty) { IsName = false }] : Array.Empty<ProjectRemovalRow>(),
                .. linked > 0 ? [new ProjectRemovalRow("link", UseText.LinkedValues(linked), linked == 1 ? Strings.ItsItemStays : Strings.TheirItemsStay) { IsName = false }] : Array.Empty<ProjectRemovalRow>(),
                .. Looser(looser),
            ],
            UseText.RemoveNamed(shown),
            () => RemoveEnvironmentAsync(removal, looser));
    }

    /// <summary>The row for items agents may then do more with, or none.</summary>
    private static IEnumerable<ProjectRemovalRow> Looser(IReadOnlyList<EntryName> items) =>
        items.Count == 0 ? [] : [new ProjectRemovalRow("lock-open", UseText.FirstNames([.. items.Select(TitleOf)]), Strings.AgentsMayDoMoreWithIt) { IsName = false }];

    private static string TitleOf(EntryName entry) => EntryNameSanitizer.Sanitize(entry.Title).Text;

    [RelayCommand(CanExecute = nameof(IsConfirmingRemoval))]
    private async Task ConfirmRemovalAsync()
    {
        if (Removal is { } asked)
        {
            await asked.Confirm().ConfigureAwait(true);

            if (ReferenceEquals(Removal, asked))
            {
                Removal = null;
            }
        }
    }

    internal IRelayCommand CancelRemovalCommand { get; }

    private void CloseForms()
    {
        Table.EndEdit();
        Removal = null;
        CancelRename();
        CancelRenameEnvironment();
        _report(null);
    }

    private async Task DeleteAsync(ProjectDeletion deletion, IReadOnlyList<EntryName> looser)
    {
        if (deletion.ChangesVault && !await RemovedAsync(deletion.TryApply, deletion.ToUntag, looser, "delete it again").ConfigureAwait(true))
        {
            return;
        }

        _report(null);
        _announce(UseText.DeletedEnvironment(DisplayName), ToastTone.Success);
        Deleted?.Invoke();
    }

    private async Task RemoveEnvironmentAsync(StageRemoval removal, IReadOnlyList<EntryName> looser)
    {
        Table.Hold();

        try
        {
            if (!await RemovedAsync(removal.TryApply, removal.ToUntag, looser, "remove it again").ConfigureAwait(true))
            {
                return;
            }

            Table.Leave(removal.Stage);
        }
        finally
        {
            Table.LetGo();
        }

        ReloadWithProjects();
        _announce(UseText.RemovedStage(EntryNameSanitizer.Sanitize(removal.Stage).Text), ToastTone.Success);
    }

    private delegate bool Removes(Vault vault, out string problem);

    /// <summary>Writes a removal as its sheet showed it, taken back when its save fails, and says why when nothing was removed.</summary>
    private async Task<bool> RemovedAsync(Removes apply, IReadOnlyList<ProjectTagged> leaving, IReadOnlyList<EntryName> looser, string again)
    {
        string? stopped = null;
        var write = await _session.WriteForAsync(Table.Unlock, vault => IsAsShown(vault) && apply(vault, out stopped), changed => changed, DroppedEdit.Of(_session.Identity, DisplayName)).ConfigureAwait(true);

        if (stopped is not { Length: > 0 } && write.Outcome == WriteOutcome.Saved)
        {
            return true;
        }

        _report(stopped is { Length: > 0 } ? EntryNameSanitizer.SanitizeProse(stopped, 1024).Text.TrimEnd('.') + "." : write.Problem(again));
        return false;

        bool IsAsShown(Vault vault)
        {
            if (_session.LooserOnceOut(vault, leaving).SequenceEqual(looser))
            {
                return true;
            }

            stopped = Strings.WhatAgentsMayDoChanged;
            return false;
        }
    }
}
