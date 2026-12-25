using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

// The project renamed where its name reads, and its linked folders' reference files, which follow a rename of it or of an environment.
internal sealed partial class EnvProjectViewModel
{
    private ProjectRename? _rename;
    private string _renameTo = string.Empty;

    private delegate int PlansReferences(Vault vault, string path, out string text, out string problem);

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

    [RelayCommand]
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

        var folders = Seal.Folders;
        var endGrants = _connections.TerminalGrantsOf?.Invoke(Name, null);
        string? stopped = null;
        var write = await _session.WriteAsync(vault => rename.TryApply(vault, out stopped), changed => changed, DroppedEdit.Of(_session.Identity, DisplayName)).ConfigureAwait(true);

        if (stopped is { Length: > 0 } || write.Outcome != WriteOutcome.Saved)
        {
            _report(Refused(stopped) ?? write.Problem("rename it again"));
            PreviewRename();
            return;
        }

        endGrants?.Invoke();
        var problem = FollowInFolders(folders, (Vault vault, string path, out string text, out string why) => ProjectReferenceRename.Plan(vault, path, Name, rename.Renamed, out text, out why));
        IsRenaming = false;
        _announce(UseText.RenamedEnvironment(DisplayName, EntryNameSanitizer.Sanitize(rename.Renamed).Text), ToastTone.Success);
        Renamed?.Invoke(rename.Renamed);

        // Opening the project under its new name clears what was said before.
        _report(problem);
    }

    internal IRelayCommand CancelRenameCommand { get; }

    private void CancelRename()
    {
        IsRenaming = false;
        _rename = null;
        RenameProblem = null;
    }

    private static string? Refused(string? refusal) => refusal is { Length: > 0 } ? EntryNameSanitizer.SanitizeProse(refusal, 1024).Text.TrimEnd('.') + "." : null;

    /// <summary>Points every linked folder's file at the new name, sealed again where it was sealed.</summary>
    /// <param name="folders">The folders linked when the rename was saved, since a lock forgets them.</param>
    /// <param name="plan">Reads what the rename changes in one file.</param>
    /// <returns>Each file left with the old name and why, or null.</returns>
    private string? FollowInFolders(IReadOnlyList<string> folders, PlansReferences plan)
    {
        List<string> problems = [];

        foreach (var path in folders.Select(folder => Path.Combine(folder, EnvReferenceFile.FileName)))
        {
            using var read = _session.Read();
            var problem = "the vault locked first";

            if (read.Vault is { } vault && plan(vault, path, out var text, out problem) > 0)
            {
                ProjectReferenceRename.TryWrite(path, text, out problem);
            }

            if (problem.Length > 0)
            {
                problems.Add($"{ShownPath.Of(path)} was not updated: {problem.TrimEnd('.')}.");
            }
        }

        return problems.Count > 0 ? string.Join(" ", problems) : null;
    }
}
