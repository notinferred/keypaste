using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

// Delete project… and an environment's Delete…, each asked in the one sheet that lists what goes.
internal sealed partial class EnvProjectViewModel
{
    /// <summary>What the sheet asks, or null while none waits for an answer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingRemoval))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRemovalCommand))]
    internal partial ProjectRemoval? Removal { get; private set; }

    internal bool IsConfirmingRemoval => Removal is not null;

    /// <summary>Why nothing was deleted, said in the sheet, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRemovalProblem))]
    internal partial string? RemovalProblem { get; private set; }

    internal bool HasRemovalProblem => RemovalProblem is not null;

    partial void OnRemovalChanged(ProjectRemoval? value)
    {
        if (value is null)
        {
            RemovalProblem = null;
        }
    }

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
        var unsaved = Table.UnsavedIn(stage);
        var agents = _session.ReadAccess(vault) is { } access
            ? AgentReading.Of(access, Name, [stage], _session.Clock.GetUtcNow()).Where(reading => reading.Answers is [AgentAnswer.Allowed]).ToList()
            : [];
        List<ProjectRemovalRow> rows =
        [
            .. Going("key", UseText.ValuesCounted, isFile: false),
            .. Going("file", UseText.FilesCounted, isFile: true),
            .. Names(goes: false) is { Count: > 0 } linked ? [new ProjectRemovalRow("link", UseText.LinkedValues(linked.Count), linked.Count == 1 ? Strings.ItsItemStays : Strings.TheirItemsStay) { IsName = false, Detail = UseText.FirstNames(linked) }] : Array.Empty<ProjectRemovalRow>(),
            .. unsaved.Count > 0 ? [new ProjectRemovalRow("pencil", UseText.UnsavedCounted(unsaved.Count), Strings.Dropped) { IsName = false, Detail = UseText.FirstNames(unsaved) }] : Array.Empty<ProjectRemovalRow>(),
            .. OnDisk(stage).Select(file => new ProjectRemovalRow("folder", file, string.Empty) { IsPath = true, Detail = UseText.FileStaysOnDisk(shown) }),
            .. agents.Select(reading => new ProjectRemovalRow("shield", reading.Agent is { } agent ? EntryNameSanitizer.Sanitize(agent).Text : Strings.AllAgents, string.Empty) { IsName = false, Detail = UseText.UsedWithoutAsking(shown, ends: reading.AreItsOwn[0]) }),
            .. Looser(looser),
        ];

        Removal = new ProjectRemoval(
            UseText.DeletePlace(shown),
            rows.Count == 0 ? Strings.NothingInEnvironment : null,
            rows,
            UseText.DeleteNamed(shown),
            () => RemoveEnvironmentAsync(removal, looser));

        List<string> Names(bool goes, bool? isFile = null) =>
            [.. removal.Contents.Where(content => content.Goes == goes && (isFile is null || content.IsFile == isFile)).Select(content => EntryNameSanitizer.Sanitize(content.Name).Text)];

        IEnumerable<ProjectRemovalRow> Going(string icon, Func<int, string> counted, bool isFile) => Names(goes: true, isFile) is { Count: > 0 } names
            ? [new ProjectRemovalRow(icon, counted(names.Count), removal.Recycles ? Strings.ToTrash : Strings.Erased) { IsName = false, Detail = UseText.FirstNames(names) + (removal.Recycles ? string.Empty : ". " + Strings.VaultKeepsNoTrash) }]
            : [];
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
            RemovalProblem = null;
            var problem = await asked.Confirm().ConfigureAwait(true);

            if (ReferenceEquals(Removal, asked))
            {
                RemovalProblem = problem;
                Removal = problem is null ? null : asked;
            }
        }
    }

    internal IRelayCommand CancelRemovalCommand { get; }

    private void CloseForms()
    {
        Table.EndEdit();
        Removal = null;
        CancelRename();
        StopNaming();
        CopyingValues = null;
        _report(null);
    }

    private async Task<string?> DeleteAsync(ProjectDeletion deletion, IReadOnlyList<EntryName> looser)
    {
        if (deletion.ChangesVault && await RemoveAsync(deletion.TryApply, deletion.ToUntag, looser).ConfigureAwait(true) is { } problem)
        {
            return problem;
        }

        _report(null);
        _announce(UseText.DeletedEnvironment(DisplayName), ToastTone.Success);
        Deleted?.Invoke();
        return null;
    }

    private async Task<string?> RemoveEnvironmentAsync(StageRemoval removal, IReadOnlyList<EntryName> looser)
    {
        var (shown, files, trashed) = (EntryNameSanitizer.Sanitize(removal.Stage).Text, OnDisk(removal.Stage), removal is { Recycles: true, ToTrash.Count: > 0 });
        Table.Hold();

        try
        {
            if (await RemoveAsync(removal.TryApply, removal.ToUntag, looser).ConfigureAwait(true) is { } problem)
            {
                return problem;
            }

            Table.Leave(removal.Stage);
        }
        finally
        {
            Table.LetGo();
        }

        ReloadWithProjects();
        List<string> after = [.. trashed ? [Strings.ItsValuesAreInTrash] : Array.Empty<string>(), .. files.Count > 0 ? [UseText.StillOnDisk(files)] : Array.Empty<string>()];
        _connections.Say(UseText.DeletedEnvironment(shown), after.Count > 0 ? string.Join(' ', after) : null, null);
        return null;
    }

    private delegate bool Removes(Vault vault, out string problem);

    /// <summary>Writes a removal as its sheet showed it, taken back when its save fails.</summary>
    /// <returns>Why nothing was removed, or null once it is.</returns>
    private async Task<string?> RemoveAsync(Removes apply, IReadOnlyList<ProjectTagged> leaving, IReadOnlyList<EntryName> looser)
    {
        string? stopped = null;
        var write = await _session.WriteForAsync(Table.Unlock, vault => IsAsShown(vault) && apply(vault, out stopped), changed => changed, DroppedEdit.Of(_session.Identity, DisplayName)).ConfigureAwait(true);

        return stopped is { Length: > 0 } ? EntryNameSanitizer.SanitizeProse(stopped, 1024).Text.TrimEnd('.') + "."
            : write.Outcome == WriteOutcome.Saved ? null
            : write.Problem("delete it again") ?? Strings.NotSaved;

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
