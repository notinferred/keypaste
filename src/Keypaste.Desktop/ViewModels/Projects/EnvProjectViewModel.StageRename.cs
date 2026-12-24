using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

// A stage renamed where its name reads, asked first only when the new name drops its protection.
internal sealed partial class EnvProjectViewModel
{
    private StageRename? _stageRename;
    private string _stageRenameTo = string.Empty;

    /// <summary>The stage whose name is being edited in place, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRenamingStage), nameof(IsRenamingShownStage), nameof(IsFormOpen))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRenameStageCommand), nameof(CancelRenameStageCommand))]
    internal partial string? RenamingStage { get; private set; }

    internal bool IsRenamingStage => RenamingStage is not null;

    /// <summary>Whether the stage in view is the one being renamed, whose header takes the name where the window has no room for the list.</summary>
    internal bool IsRenamingShownStage => string.Equals(RenamingStage, SelectedProfile, StringComparison.Ordinal);

    /// <summary>The icon of the stage being renamed, which its row keeps.</summary>
    internal string? RenamingStageIcon => Columns.FirstOrDefault(column => column.IsRenaming)?.Icon;

    /// <summary>What that row says at its end, which it keeps too.</summary>
    internal string? RenamingStageState => Columns.FirstOrDefault(column => column.IsRenaming)?.State;

    /// <summary>The stage's new name, in lower case with dashes as it is typed.</summary>
    internal string StageRenameTo
    {
        get => _stageRenameTo;
        set
        {
            if (SetProperty(ref _stageRenameTo, EnvNameTyping.Stage(value ?? string.Empty)))
            {
                PreviewStageRename();
            }
        }
    }

    /// <summary>Why the name typed cannot be used, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStageRenameProblem))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRenameStageCommand))]
    internal partial string? StageRenameProblem { get; private set; }

    internal bool HasStageRenameProblem => StageRenameProblem is not null;

    /// <summary>Gives the in-place name the keyboard.</summary>
    [ObservableProperty]
    internal partial FocusRequest? StageRenameFocusRequest { get; private set; }

    /// <summary>What the rename asks about first, or null: a new name that drops the stage's protection.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingLoosening))]
    [NotifyCanExecuteChangedFor(nameof(CancelLooseningCommand))]
    internal partial StageLoosening? Loosening { get; private set; }

    internal bool IsConfirmingLoosening => Loosening is not null;

    /// <summary>Goes back to the name being typed.</summary>
    internal RelayCommand CancelLooseningCommand { get; }

    /// <summary>Rename stage… from the ⋯ menu: the stage in view.</summary>
    internal RelayCommand BeginRenameSelectedStageCommand { get; }

    internal AsyncRelayCommand ConfirmRenameStageCommand { get; }

    internal RelayCommand CancelRenameStageCommand { get; }

    private string? StageRenameDraft => IsRenamingStage && StageRenameTo.Length > 0 && !string.Equals(StageRenameTo, RenamingStage, StringComparison.Ordinal) ? "this new name" : null;

    internal void BeginRenameStage(string stage)
    {
        CloseKeyForms();
        CancelRename();
        CancelRemoval();
        _stageRename = null;
        _stageRenameTo = stage;
        OnPropertyChanged(nameof(StageRenameTo));
        StageRenameProblem = null;
        RenamingStage = stage;
        Layout();
        StageRenameFocusRequest = new FocusRequest();
        _report(null);
    }

    private void PreviewStageRename()
    {
        var renamed = StageRenameTo;

        using var read = _session.Read();

        if (RenamingStage is not { } stage || read.Vault is not { } vault || renamed.Length == 0 || string.Equals(renamed, stage, StringComparison.Ordinal))
        {
            _stageRename = null;
            StageRenameProblem = null;
            return;
        }

        var rename = StageRename.Preview(vault, Name, stage, renamed);
        _stageRename = rename.Refusal is null ? rename : null;
        StageRenameProblem = rename.Refusal is { } refusal ? EntryNameSanitizer.SanitizeProse(refusal, 1024).Text.TrimEnd('.') + "." : null;
    }

    private async Task ConfirmRenameStageAsync()
    {
        if (_stageRename is not { } rename)
        {
            // Return on the name it has leaves it as it is.
            if (string.Equals(StageRenameTo, RenamingStage, StringComparison.Ordinal))
            {
                CancelRenameStage();
            }

            return;
        }

        if (rename.BecomesProtected == false && !IsConfirmingLoosening)
        {
            Loosening = new StageLoosening(rename);
            return;
        }

        Loosening = null;
        var folders = LinkedFolders();
        var endGrants = TerminalGrantsOf?.Invoke(Name, rename.Stage);
        string? stopped = null;
        var write = await _session.WriteAsync(vault => rename.TryApply(vault, out stopped), changed => changed, DroppedEdit.Of(_session.Identity, DisplayName)).ConfigureAwait(true);

        if (write.Outcome != WriteOutcome.Saved)
        {
            _report(stopped is { Length: > 0 } ? EntryNameSanitizer.SanitizeProse(stopped, 1024).Text.TrimEnd('.') + "." : write.Problem("rename it again"));
            PreviewStageRename();
            StageRenameFocusRequest = new FocusRequest();
            return;
        }

        endGrants?.Invoke();
        var problem = FollowInFolders(folders, (Vault vault, string path, out string text, out string why) => ProjectReferenceRename.PlanStage(vault, path, Name, rename.Stage, rename.Renamed, out text, out why));
        RenamingStage = null;
        _stageRename = null;
        ReloadWithProjects();
        _renamingSelected = string.Equals(SelectedProfile, rename.Stage, StringComparison.Ordinal);

        // Another stage renamed leaves a variable being typed where it is.
        if (_renamingSelected || Paste.Draft() is null)
        {
            SelectedProfile = rename.Renamed;
        }

        _renamingSelected = false;
        _report(problem);
        _announce(UseText.RenamedEnvironment(EntryNameSanitizer.Sanitize(rename.Stage).Text, EntryNameSanitizer.Sanitize(rename.Renamed).Text), ToastTone.Success);
    }

    private void CancelRenameStage()
    {
        RenamingStage = null;
        _stageRename = null;
        StageRenameProblem = null;
        Loosening = null;
        Layout();
    }

    private void CancelLoosening()
    {
        Loosening = null;
        StageRenameFocusRequest = new FocusRequest();
    }
}
