using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One edit from the project screen. A draft follows only changes made by this edit in the same unlock.</summary>
internal sealed class ProjectVariableSave(
    AppVaultSession session,
    string project,
    SessionLifetime? lifetime = null,
    ProjectFolderChoice? choice = null)
{
    // Named as the edit is asked, since a lock may close the vault before its turn comes.
    private readonly DroppedEdit? _project = DroppedEdit.Of(session.Identity, project);

    // The unlock the edit was asked in, so one still waiting at a lock never runs on a later unlock's vault.
    private readonly SessionLifetime? _unlock = lifetime ?? session.Lifetime;

    internal ProjectFolderChoice? Choice { get; } = choice;

    internal ProjectFolderChoice? Updated { get; private set; }

    internal bool Saved { get; private set; }

    internal bool HasVariables { get; private set; }

    internal Task<WriteResult<bool>> WriteAsync(Func<Vault, bool> edit, DroppedEdit? about = null) => session.WritingAsync(() => Write(edit, about));

    // Folder adoption already runs on the session's write queue and calls this inside its vault step.
    internal WriteResult<bool> Write(Func<Vault, bool> edit, DroppedEdit? about = null)
    {
        about ??= _project;

        if (lifetime is null)
        {
            return _unlock is null
                ? new WriteResult<bool>(WriteOutcome.Locked)
                : session.WriteFor(_unlock, edit, changed => changed, lockApart: false, about);
        }

        var write = session.WriteFor(lifetime, vault =>
        {
            var matches = Choice?.Matches(vault) == true;

            if (!edit(vault))
            {
                return false;
            }

            // Tagging an item can create a project without adding a single variable.
            HasVariables = ProjectCatalog.Read(vault).Find(project)?.Environments
                .Any(stage => EnvResolution.List(vault, project, stage.Name).Variables.Count != 0) == true;
            Updated = matches ? Choice!.AfterEdit(vault) : null;
            return true;
        }, changed => changed, lockApart: false, about);

        Saved = write.Outcome == WriteOutcome.Saved;
        return write;
    }
}
