using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

// An environment renamed in one sheet.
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

        using var read = _session.Read();

        if (RenamingEnvironment is not { } environment || read.Vault is not { } vault || renamed.Length == 0 || string.Equals(renamed, environment, StringComparison.Ordinal))
        {
            return;
        }

        var rename = StageRename.Preview(vault, Name, environment, renamed);
        _environmentRename = rename.Refusal is null ? rename : null;
        EnvironmentRenameProblem = Refused(rename.Refusal);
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

        string? stopped = null;
        WriteResult<bool> write;
        Table.Hold();

        try
        {
            write = await _session.WriteForAsync(Table.Unlock, vault => rename.TryApply(vault, out stopped), changed => changed, DroppedEdit.Of(_session.Identity, DisplayName)).ConfigureAwait(true);

            if (write.Outcome == WriteOutcome.Saved)
            {
                Table.Renamed(rename.Stage, rename.Renamed);
            }
        }
        finally
        {
            Table.LetGo();
        }

        if (write.Outcome != WriteOutcome.Saved)
        {
            PreviewEnvironmentRename();
            EnvironmentRenameProblem ??= Refused(stopped) ?? write.Problem("rename it again");
            EnvironmentRenameFocusRequest = new FocusRequest();
            return;
        }

        CancelRenameEnvironment();
        ReloadWithProjects();
        _report(null);
        _announce(UseText.RenamedEnvironment(EntryNameSanitizer.Sanitize(rename.Stage).Text, EntryNameSanitizer.Sanitize(rename.Renamed).Text), ToastTone.Success);
    }

    internal IRelayCommand CancelRenameEnvironmentCommand { get; }

    private void CancelRenameEnvironment()
    {
        RenamingEnvironment = null;
        _environmentRename = null;
        EnvironmentRenameProblem = null;
    }
}
