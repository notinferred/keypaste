namespace Keypaste.Core.Projects;

/// <summary>
/// What Rotate seal key seals again on this computer: each folder allowed for the project whose file still holds exactly the copy
/// last verified here. Any other file, one sealed under the old key by someone this computer never checked included, is left to
/// ask Seal again, where the person sees it against that copy.
/// </summary>
/// <remarks>
/// Whether a file's seal holds under the old key says only that someone with the key sealed it, and a former holder of the key has
/// it; the copy verified here is what this computer's person accepted, so only that copy is carried over to the new key.
/// </remarks>
public sealed class SealKeyRotation
{
    private readonly string _project;
    private readonly List<(DiscoveredEnvFile Found, byte[] Bytes)> _carried;
    private readonly List<string> _left;

    private SealKeyRotation(string project, List<(DiscoveredEnvFile, byte[])> carried, List<string> left)
    {
        _project = project;
        _carried = carried;
        _left = left;
    }

    /// <summary>The folders whose files were left to ask Seal again, so far.</summary>
    public IReadOnlyList<string> Left => _left;

    /// <summary>Reads each allowed folder's file before the key changes, keeping only those that equal the copy last verified here.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project whose key rotates.</param>
    /// <param name="allows">The folders this computer allowed, of every project.</param>
    /// <returns>The plan, whose <see cref="Reseal"/> runs once the new key is saved.</returns>
    public static SealKeyRotation Plan(Vault vault, string project, IEnumerable<FolderAllowance> allows)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(allows);

        List<(DiscoveredEnvFile, byte[])> carried = [];
        List<string> left = [];

        if (ProjectRecords.Find(vault, project) is not { } record)
        {
            return new SealKeyRotation(project, carried, left);
        }

        foreach (var allow in allows.Where(allow => string.Equals(ProjectRecords.FindById(vault, allow.ProjectId)?.Id, record.Id, StringComparison.Ordinal)))
        {
            var found = new DiscoveredEnvFile(allow.Folder, Path.Combine(allow.Folder, EnvReferenceFile.FileName));

            if (EnvFileDiscovery.TryRead(found, out var bytes, out _)
                && SealedEnvFile.TryRead(bytes, out var file, out _) == SealedEnvFileRead.Read
                && string.Equals(file!.ShownText, allow.VerifiedCopy, StringComparison.Ordinal))
            {
                carried.Add((found, bytes));
            }
            else
            {
                left.Add(allow.Folder);
            }
        }

        return new SealKeyRotation(project, carried, left);
    }

    /// <summary>Seals each carried file under the project's new key, once that key is saved, and keeps it as the folder's verified copy.</summary>
    /// <param name="vault">The open vault, holding the new key.</param>
    /// <param name="folders">This computer's allows, which keep each file sealed as its verified copy, or null.</param>
    /// <param name="now">When it was sealed.</param>
    /// <returns>The folders sealed again; any that could not be are added to <see cref="Left"/>.</returns>
    public IReadOnlyList<string> Reseal(Vault vault, FolderAllowances? folders, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(vault);

        List<string> resealed = [];

        foreach (var (found, bytes) in _carried)
        {
            var sealedText = FolderSeal.Reseal(vault, bytes, _project);

            if (sealedText is { Sealed: true, VaultChanged: false } && FolderSeal.TryReplace(found, bytes, sealedText.Text, out _))
            {
                if (SealedEnvFile.TryRead(Encoding.UTF8.GetBytes(sealedText.Text), out var file, out _) == SealedEnvFileRead.Read)
                {
                    folders?.TryKeepCopy(found.Folder, file!.ShownText, now, out _);
                }

                resealed.Add(found.Folder);
            }
            else
            {
                _left.Add(found.Folder);
            }
        }

        _carried.Clear();
        return resealed;
    }
}
