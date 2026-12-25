using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

// An environment renamed in one sheet, which says first when the new name ends its protection.
internal sealed partial class EnvProjectViewModel
{
    private StageRename? _environmentRename;
    private string _environmentRenameTo = string.Empty;

    /// <summary>The environment being renamed, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRenamingEnvironment), nameof(RenameEnvironmentQuestion))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRenameEnvironmentCommand))]
    internal partial string? RenamingEnvironment { get; private set; }

    internal bool IsRenamingEnvironment => RenamingEnvironment is not null;

    internal string RenameEnvironmentQuestion => UseText.RenameEnvironment(EntryNameSanitizer.Sanitize(RenamingEnvironment ?? string.Empty).Text);

    /// <summary>The new name, in lower case with dashes as it is typed.</summary>
    internal string EnvironmentRenameTo
    {
        get => _environmentRenameTo;
        set
        {
            if (SetProperty(ref _environmentRenameTo, EnvNameTyping.Stage(value ?? string.Empty)))
            {
                PreviewEnvironmentRename();
            }
        }
    }

    /// <summary>Why the name typed cannot be used, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEnvironmentRenameProblem))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRenameEnvironmentCommand))]
    internal partial string? EnvironmentRenameProblem { get; private set; }

    internal bool HasEnvironmentRenameProblem => EnvironmentRenameProblem is not null;

    /// <summary>What the new name changes for agents and for the items tagged into it, or null while it keeps its protection.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LosesProtection), nameof(HasLinkedItems))]
    internal partial StageLoosening? Loosening { get; private set; }

    internal bool LosesProtection => Loosening is not null;

    internal bool HasLinkedItems => Loosening is { Items: not null };

    /// <summary>Gives the name the keyboard.</summary>
    [ObservableProperty]
    internal partial FocusRequest? EnvironmentRenameFocusRequest { get; private set; }

    private string? EnvironmentRenameDraft => IsRenamingEnvironment && EnvironmentRenameTo.Length > 0 && !string.Equals(EnvironmentRenameTo, RenamingEnvironment, StringComparison.Ordinal) ? "this new name" : null;

    internal void BeginRenameEnvironment(string environment)
    {
        CloseForms();
        _environmentRename = null;
        _environmentRenameTo = environment;
        OnPropertyChanged(nameof(EnvironmentRenameTo));
        RenamingEnvironment = environment;
        EnvironmentRenameFocusRequest = new FocusRequest();
    }

    private void PreviewEnvironmentRename()
    {
        var renamed = EnvironmentRenameTo;
        _environmentRename = null;
        EnvironmentRenameProblem = null;
        Loosening = null;

        using var read = _session.Read();

        if (RenamingEnvironment is not { } environment || read.Vault is not { } vault || renamed.Length == 0 || string.Equals(renamed, environment, StringComparison.Ordinal))
        {
            return;
        }

        var rename = StageRename.Preview(vault, Name, environment, renamed);
        _environmentRename = rename.Refusal is null ? rename : null;
        EnvironmentRenameProblem = Refused(rename.Refusal);
        Loosening = rename is { Refusal: null, BecomesProtected: false } ? new StageLoosening(rename) : null;
    }

    private bool CanConfirmRenameEnvironment => IsRenamingEnvironment && EnvironmentRenameProblem is null;

    [RelayCommand(CanExecute = nameof(CanConfirmRenameEnvironment))]
    private async Task ConfirmRenameEnvironmentAsync()
    {
        if (_environmentRename is not { } rename)
        {
            // Return on the name it has leaves it as it is.
            if (string.Equals(EnvironmentRenameTo, RenamingEnvironment, StringComparison.Ordinal))
            {
                CancelRenameEnvironment();
            }

            return;
        }

        var folders = Seal.Folders;
        var endGrants = _connections.TerminalGrantsOf?.Invoke(Name, rename.Stage);
        string? stopped = null;
        var write = await _session.WriteAsync(vault => rename.TryApply(vault, out stopped), changed => changed, DroppedEdit.Of(_session.Identity, DisplayName)).ConfigureAwait(true);

        if (write.Outcome != WriteOutcome.Saved)
        {
            PreviewEnvironmentRename();
            EnvironmentRenameProblem ??= Refused(stopped) ?? write.Problem("rename it again");
            EnvironmentRenameFocusRequest = new FocusRequest();
            return;
        }

        endGrants?.Invoke();
        var problem = FollowInFolders(folders, (Vault vault, string path, out string text, out string why) => ProjectReferenceRename.PlanStage(vault, path, Name, rename.Stage, rename.Renamed, out text, out why));
        CancelRenameEnvironment();
        Table.Renamed(rename.Stage, rename.Renamed);
        ReloadWithProjects();
        _report(problem);
        _announce(UseText.RenamedEnvironment(EntryNameSanitizer.Sanitize(rename.Stage).Text, EntryNameSanitizer.Sanitize(rename.Renamed).Text), ToastTone.Success);
    }

    internal IRelayCommand CancelRenameEnvironmentCommand { get; }

    private void CancelRenameEnvironment()
    {
        RenamingEnvironment = null;
        _environmentRename = null;
        EnvironmentRenameProblem = null;
        Loosening = null;
    }
}
