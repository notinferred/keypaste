using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One edit from the project screen, which never runs on a later unlock's vault.</summary>
internal sealed class ProjectVariableSave(AppVaultSession session, string project)
{
    // Named as the edit is asked, since a lock may close the vault before its turn comes.
    private readonly DroppedEdit? _project = DroppedEdit.Of(session.Identity, project);

    // The unlock the edit was asked in, so one still waiting at a lock never runs on a later unlock's vault.
    private readonly SessionLifetime? _unlock = session.Lifetime;

    internal Task<WriteResult<bool>> WriteAsync(Func<Vault, bool> edit, DroppedEdit? about = null) => session.WritingAsync(() => Write(edit, about));

    // An import already runs on the session's write queue and calls this inside its vault step.
    internal WriteResult<bool> Write(Func<Vault, bool> edit, DroppedEdit? about = null)
    {
        about ??= _project;

        return _unlock is null
            ? new WriteResult<bool>(WriteOutcome.Locked)
            : session.WriteFor(_unlock, edit, changed => changed, lockApart: false, about);
    }
}
