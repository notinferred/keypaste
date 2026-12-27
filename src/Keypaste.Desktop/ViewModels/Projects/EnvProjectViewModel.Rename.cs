using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

// The project renamed where its name reads.
internal sealed partial class EnvProjectViewModel
{
    private ProjectRename? _rename;
    private string _renameTo = string.Empty;

    /// <summary>Whether the project's new name is being typed where its name reads: its sidebar row, or its title over the rail.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRenameCommand))]
    internal partial bool IsRenaming { get; private set; }

    /// <summary>The new name as typed.</summary>
    internal string RenameTo
    {
        get => _renameTo;
        set
        {
            if (SetProperty(ref _renameTo, value ?? string.Empty))
            {
                PreviewRename();
            }
        }
    }

    /// <summary>Why the name typed cannot be used, or null; nothing while the box is empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRenameProblem))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRenameCommand))]
    internal partial string? RenameProblem { get; private set; }

    internal bool HasRenameProblem => RenameProblem is not null;

    /// <summary>Gives the new name's box the keyboard.</summary>
    [ObservableProperty]
    internal partial FocusRequest? RenameFocusRequest { get; private set; }

    private string? RenameDraft => IsRenaming && RenameTo.Trim() is { Length: > 0 } typed && !string.Equals(typed, Name, StringComparison.Ordinal) ? "this new name" : null;

    [RelayCommand(CanExecute = nameof(CanChange))]
    private void BeginRename()
    {
        CloseForms();
        _renameTo = Name;
        OnPropertyChanged(nameof(RenameTo));
        IsRenaming = true;
        RenameFocusRequest = new FocusRequest();
    }

    private void PreviewRename()
    {
        var renamed = RenameTo.Trim();
        _rename = null;
        RenameProblem = null;

        using var read = _session.Read();

        if (!IsRenaming || read.Vault is not { } vault || renamed.Length == 0 || string.Equals(renamed, Name, StringComparison.Ordinal))
        {
            return;
        }

        var rename = ProjectRename.Preview(vault, Name, renamed);
        _rename = rename.Refusal is null ? rename : null;
        RenameProblem = Refused(rename.Refusal);
    }

    private bool CanConfirmRename => IsRenaming && RenameProblem is null;

    [RelayCommand(CanExecute = nameof(CanConfirmRename))]
    private async Task ConfirmRenameAsync()
    {
        if (_rename is not { } rename)
        {
            // Return on the name it has leaves it as it is.
            if (string.Equals(RenameTo.Trim(), Name, StringComparison.Ordinal))
            {
                CancelRename();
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
                Table.ProjectRenamed(rename.Renamed);
            }
        }
        finally
        {
            Table.LetGo();
        }

        if (stopped is { Length: > 0 } || write.Outcome != WriteOutcome.Saved)
        {
            _report(Refused(stopped) ?? write.Problem("rename it again"));
            PreviewRename();
            return;
        }

        IsRenaming = false;
        _announce(UseText.RenamedEnvironment(DisplayName, EntryNameSanitizer.Sanitize(rename.Renamed).Text), ToastTone.Success);
        Renamed?.Invoke(rename.Renamed);

        // Opening the project under its new name clears what was said before.
        _report(null);
    }

    internal IRelayCommand CancelRenameCommand { get; }

    private void CancelRename()
    {
        IsRenaming = false;
        _rename = null;
        RenameProblem = null;
    }

    private static string? Refused(string? refusal) => refusal is { Length: > 0 } ? EntryNameSanitizer.SanitizeProse(refusal, 1024).Text.TrimEnd('.') + "." : null;
}
