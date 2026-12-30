using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

// The row of environments over the table: which is in view, what each lacks, making one and renaming it.
internal sealed partial class EnvProjectViewModel
{
    /// <summary>Each environment as the row shows it, in the table's order.</summary>
    internal IReadOnlyList<EnvironmentTab> Environments =>
    [
        .. Table.Environments.Select(environment => new EnvironmentTab(environment, Table.MissingIn(environment), KeptIn(environment) is { Count: > 0 } files ? string.Join('\n', files) : null, Table.HoldsUnsavedIn(environment), environment == Table.InView)),
    ];

    private List<string> KeptIn(string environment) =>
        [.. Files.Folders.Where(folder => folder.KeepsFile && ProjectFilesViewModel.HoldsValues(folder) && folder.Environment == environment).Select(ShownFile)];

    /// <summary>The .env files here with an environment's values in them now, which until a switch is written is another than the one chosen for the file.</summary>
    private List<string> OnDisk(string environment) =>
        [.. Files.Folders.Where(folder => folder.KeepsFile && ProjectFilesViewModel.HoldsValues(folder) && (folder.File is { } file ? file.FileStage : folder.Environment) == environment).Select(ShownFile)];

    private static string ShownFile(ProjectFolder folder) => ShownPath.Of(Path.Combine(folder.Path, ProjectFilesViewModel.FileName));

    /// <summary>An environment's name being typed, or null.</summary>
    [ObservableProperty]
    internal partial EnvironmentNameViewModel? Naming { get; private set; }

    [RelayCommand(CanExecute = nameof(CanChange))]
    private void BeginNewEnvironment()
    {
        CloseForms();
        Naming = new EnvironmentNameViewModel(null, Strings.NewEnvironment, Strings.NewEnvironmentHint, Strings.Create, Table.RefusedName, AddAsync, StopNaming);
    }

    private async Task<string?> AddAsync(string name)
    {
        var problem = await Table.CreateAsync(name).ConfigureAwait(true);

        if (problem is null)
        {
            StopNaming();
        }

        return problem;
    }

    /// <summary>Asks for an environment's new name, where its menu is.</summary>
    internal void BeginRenameEnvironment(string environment)
    {
        CloseForms();
        var shown = EntryNameSanitizer.Sanitize(environment).Text;

        // What the name was checked against, which is all it renames; once that changed, trying again checks anew.
        StageRename? rename = null;
        Naming = new EnvironmentNameViewModel(
            environment,
            UseText.RenameEnvironment(shown),
            UseText.RenameHint(shown),
            Strings.Rename,
            name => Table.RefusedName(name) ?? Refused((rename = Preview(environment, name))?.Refusal),
            async name =>
            {
                var problem = await RenameAsync(environment, name, rename ?? Preview(environment, name)).ConfigureAwait(true);
                rename = null;
                return problem;
            },
            StopNaming);
    }

    private StageRename? Preview(string environment, string name)
    {
        using var read = _session.Read();
        return read.Vault is { } vault ? StageRename.Preview(vault, Name, environment, name) : null;
    }

    private async Task<string?> RenameAsync(string environment, string name, StageRename? rename)
    {
        string? stopped = null;
        WriteResult<bool> write;
        Table.Hold();

        try
        {
            write = await _session.WriteForAsync(Table.Unlock, vault => rename?.TryApply(vault, out stopped) == true, changed => changed, DroppedEdit.Of(_session.Identity, DisplayName)).ConfigureAwait(true);

            if (write.Outcome == WriteOutcome.Saved)
            {
                Table.Renamed(environment, name);
            }
        }
        finally
        {
            Table.LetGo();
        }

        if (write.Outcome != WriteOutcome.Saved)
        {
            return Refused(stopped) ?? write.Problem("rename it again") ?? Strings.NotSaved;
        }

        StopNaming();
        ReloadWithProjects();
        _report(null);
        _announce(UseText.RenamedEnvironment(EntryNameSanitizer.Sanitize(environment).Text, EntryNameSanitizer.Sanitize(name).Text), ToastTone.Success);
        return null;
    }

    internal void StopNaming() => Naming = null;

    /// <summary>The values being chosen to copy into an environment, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCopyingValues))]
    internal partial CopyValuesViewModel? CopyingValues { get; private set; }

    internal bool IsCopyingValues => CopyingValues is not null;

    /// <summary>Asks which values the environment in view takes from another.</summary>
    [RelayCommand(CanExecute = nameof(CanChange))]
    private void BeginCopyValues()
    {
        if (Table.InView is { } environment && OffersCopyValues(environment))
        {
            CloseForms();
            CopyingValues = new CopyValuesViewModel(Table, environment, () => CopyingValues = null);
        }
    }

    private bool OffersCopyValues(string environment) => CopyValuesViewModel.SourcesFor(Table, environment).Any();
}
