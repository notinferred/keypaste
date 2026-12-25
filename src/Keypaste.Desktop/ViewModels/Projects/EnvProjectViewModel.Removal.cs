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

    [RelayCommand]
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
        Removal = new ProjectRemoval(
            UseText.DeleteEnvironment(DisplayName),
            deletion.Recycles || deletion.ToTrash.Count == 0 ? Strings.DeleteProjectStatement : Strings.DeleteProjectErasingStatement,
            [
                new("braces", string.Join(" · ", Table.Environments.Select(environment => EntryNameSanitizer.Sanitize(environment).Text)), UseText.EnvironmentsAndKeys(Table.Environments.Count, Table.Keys.Count)),
                .. Seal.Folders.Select(folder => new ProjectRemovalRow("folder", ShownPath.Of(folder), Strings.LinkedFolder) { IsPath = true }),
                .. Unprotected(deletion.Loosened),
            ],
            UseText.DeleteNamed(DisplayName),
            () => DeleteAsync(deletion));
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
                .. Unprotected(removal.Loosened),
            ],
            UseText.RemoveNamed(shown),
            () => RemoveEnvironmentAsync(removal));
    }

    /// <summary>The row for items left in no protected stage, or none.</summary>
    private static IEnumerable<ProjectRemovalRow> Unprotected(IReadOnlyList<EntryName> loosened) =>
        loosened.Count == 0 ? [] : [new ProjectRemovalRow("lock-open", UseText.FirstNames([.. loosened.Select(TitleOf)]), Strings.AgentsMayNotHaveToAsk) { IsName = false }];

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

    private async Task DeleteAsync(ProjectDeletion deletion)
    {
        var endGrants = _connections.TerminalGrantsOf?.Invoke(Name, null);

        if ((deletion.ToTrash.Count > 0 || deletion.ToUntag.Count > 0) && !await RemovedAsync(deletion.TryApply, "delete it again").ConfigureAwait(true))
        {
            return;
        }

        endGrants?.Invoke();
        _report(Seal.RemoveAll());
        _announce(UseText.DeletedEnvironment(DisplayName), ToastTone.Success);
        Deleted?.Invoke();
    }

    private async Task RemoveEnvironmentAsync(StageRemoval removal)
    {
        var endGrants = _connections.TerminalGrantsOf?.Invoke(Name, removal.Stage);

        if (!await RemovedAsync(removal.TryApply, "remove it again").ConfigureAwait(true))
        {
            return;
        }

        endGrants?.Invoke();
        ReloadWithProjects();
        _announce(UseText.RemovedStage(EntryNameSanitizer.Sanitize(removal.Stage).Text), ToastTone.Success);
    }

    private delegate bool Removes(Vault vault, out string problem);

    /// <summary>Writes a removal as its sheet showed it, taken back when its save fails, and says why when nothing was removed.</summary>
    private async Task<bool> RemovedAsync(Removes apply, string again)
    {
        string? stopped = null;
        var write = await _session.WriteAsync(vault => apply(vault, out stopped), changed => changed, DroppedEdit.Of(_session.Identity, DisplayName)).ConfigureAwait(true);

        if (stopped is not { Length: > 0 } && write.Outcome == WriteOutcome.Saved)
        {
            return true;
        }

        _report(stopped is { Length: > 0 } ? EntryNameSanitizer.SanitizeProse(stopped, 1024).Text.TrimEnd('.') + "." : write.Problem(again));
        return false;
    }
}
