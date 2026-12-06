namespace Keypaste.Core.Projects;

/// <summary>
/// A <c>.env.keypaste</c> with a project line that the person named with <c>run --env-file</c>: read whole, its seal neither
/// required nor checked, because naming the file is the person's own choice of what runs.
/// </summary>
/// <remarks>
/// Never for a file keypaste found by itself: discovery, the shell hook and the app use <see cref="SealedEnvFile"/>, which reads
/// nothing under the header until the seal holds. Its literals are shown before anything is released, as every named file's are.
/// </remarks>
public sealed class NamedEnvFile
{
    private NamedEnvFile(string projectId, EnvReferenceDocument document)
    {
        ProjectId = projectId;
        Document = document;
    }

    /// <summary>The project ID the project line names.</summary>
    public string ProjectId { get; }

    /// <summary>The lines under the project line: stage-free references and literals.</summary>
    public EnvReferenceDocument Document { get; }

    /// <summary>Reads a named file with a project line; a seal line, held or not, is left out.</summary>
    /// <param name="bytes">The file's bytes.</param>
    /// <param name="file">The file, when it has a project line and every line can be used.</param>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>What reading its frame found: <see cref="SealedEnvFileRead.NoHeader"/> for a reference file without a project line.</returns>
    public static SealedEnvFileRead TryRead(ReadOnlySpan<byte> bytes, out NamedEnvFile? file, out string problem)
    {
        file = null;
        var read = SealedEnvFile.TryRead(bytes, out var frame, out problem);

        if (read != SealedEnvFileRead.Read)
        {
            return read;
        }

        if (!VerifiedEnvFile.TryBody(frame!.ShownText.Split('\n'), out var document, out problem))
        {
            return SealedEnvFileRead.Refused;
        }

        file = new NamedEnvFile(frame.ProjectId, document);
        return SealedEnvFileRead.Read;
    }

    /// <summary>Resolves the file in one stage: the project's whole stage, with the file's lines added or in place of the same names.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="stage">The stage chosen.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <returns>The variables, or why none of them.</returns>
    public EnvResolved Resolve(Vault vault, string stage, TimeProvider clock) => VerifiedEnvFile.Resolve(vault, ProjectId, Document, stage, clock);
}
