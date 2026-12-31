namespace Keypaste.Core.Projects;

/// <summary>Reads project memberships from an open vault.</summary>
public static class VaultProjectMemberships
{
    extension(ProjectMemberships)
    {
        /// <summary>Reads the vault as it is now, saved or not.</summary>
        /// <param name="vault">The open vault.</param>
        /// <returns>Every item's memberships.</returns>
        public static ProjectMemberships Read(Vault vault)
        {
            ArgumentNullException.ThrowIfNull(vault);

            return vault.ReadMemberships();
        }
    }
}
