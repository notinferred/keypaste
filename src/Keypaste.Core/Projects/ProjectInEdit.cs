namespace Keypaste.Core.Projects;

/// <summary>A project's items as one edit reads them: read again only once the vault has changed, so the steps between two changes share one walk of the vault.</summary>
/// <param name="vault">The open vault.</param>
/// <param name="project">The project.</param>
/// <remarks>It holds the project's values, so it lives no longer than the edit.</remarks>
internal sealed class ProjectInEdit(Vault vault, string project)
{
    private EnvSnapshot? _read;
    private long _at;

    internal Vault Vault => vault;

    internal string Project => project;

    /// <summary>The project's items now.</summary>
    internal EnvSnapshot Now
    {
        get
        {
            // Before the reading, so a change that lands while it runs has them read again.
            var at = vault.ChangeNumber;

            if (_read is null || _at != at)
            {
                (_read, _at) = (vault.ReadEnvSnapshot(project), at);
            }

            return _read;
        }
    }
}
