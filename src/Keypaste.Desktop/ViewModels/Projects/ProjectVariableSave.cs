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
    internal ProjectFolderChoice? Choice { get; } = choice;

    internal ProjectFolderChoice? Updated { get; private set; }

    internal bool Saved { get; private set; }

    internal bool HasVariables { get; private set; }

    internal Task<WriteResult<bool>> WriteAsync(Func<Core.Vault, bool> edit) => session.WritingAsync(() => Write(edit));

    // Folder adoption already runs on the session's write queue and calls this inside its vault step.
    internal WriteResult<bool> Write(Func<Core.Vault, bool> edit)
    {
        if (lifetime is null)
        {
            return session.Write(edit, changed => changed);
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
        }, changed => changed, lockApart: false);

        Saved = write.Outcome == WriteOutcome.Saved;
        return write;
    }
}
