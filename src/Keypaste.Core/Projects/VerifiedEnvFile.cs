using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Keypaste.Core.Projects;

/// <summary>
/// A <c>.env.keypaste</c> whose seal held under its project's current key: the only form in which keypaste reads the references and
/// literals under its header. Only <c>SealedEnvFile.TryVerify</c> makes one.
/// </summary>
/// <remarks>
/// The file loads the whole stage the person chooses of the project its ID names, with each line under the header added or put in
/// place of the stage's variable of the same name. A reference follows the chosen stage and its own project only, so a file never
/// chooses a stage, a vault or another project's value.
/// </remarks>
public sealed class VerifiedEnvFile
{
    private VerifiedEnvFile(string projectId, string keyId, string shownText, EnvReferenceDocument document)
    {
        ProjectId = projectId;
        KeyId = keyId;
        ShownText = shownText;
        Document = document;
    }

    /// <summary>The project ID the verified header names.</summary>
    public string ProjectId { get; }

    /// <summary>The ID of the key that sealed it.</summary>
    public string KeyId { get; }

    /// <summary>The file's covered lines as text, the verified copy a later change is shown against.</summary>
    public string ShownText { get; }

    /// <summary>The lines under the header: stage-free references to its project and literals.</summary>
    public EnvReferenceDocument Document { get; }

    /// <summary>The lines under the header as a prompt shows them: <c>NAME ← KEY</c> for a reference, <c>NAME=value</c> for a literal.</summary>
    public IReadOnlyList<string> ShownLines =>
        [.. Document.Lines.Select(line => line.Reference is StageFreeReference free ? $"{line.Name} ← {free.Key}" : $"{line.Name}={line.Literal}")];

    /// <summary>Reads the lines of a file whose seal held.</summary>
    internal static bool TryRead(SealedEnvFile frame, IReadOnlyList<string> covered, [NotNullWhen(true)] out VerifiedEnvFile? verified, out string problem)
    {
        verified = TryBody(covered, out var document, out problem) ? new VerifiedEnvFile(frame.ProjectId, frame.KeyId!, string.Join('\n', covered), document) : null;
        return verified is not null;
    }

    /// <summary>The lines under a header: stage-free references and literals, each line keeping its number; a stage-named or item reference is refused.</summary>
    internal static bool TryBody(IReadOnlyList<string> covered, [NotNullWhen(true)] out EnvReferenceDocument? document, out string problem)
    {
        // The header's line is left blank, so every other line keeps its number.
        var body = string.Join('\n', covered.Skip(1).Prepend(string.Empty));
        document = null;

        if (!EnvReferenceFile.TryParse(Encoding.UTF8.GetBytes(body), out var parsed))
        {
            problem = parsed.Problems[0].Message;
            return false;
        }

        foreach (var line in parsed.Lines)
        {
            switch (line.Reference)
            {
                case EnvReference staged:
                    problem = string.Create(
                        CultureInfo.InvariantCulture,
                        $"line {line.Line}: '{line.Name}' names the stage '{staged.Profile}'; a folder's references follow the stage you choose, so write {KpReferences.For(staged.Project, staged.Key)}");
                    return false;

                case EntryReference:
                    problem = string.Create(CultureInfo.InvariantCulture, $"line {line.Line}: '{line.Name}' names a vault item; a folder's file names its project's variables");
                    return false;
            }
        }

        document = parsed;
        problem = string.Empty;
        return true;
    }

    /// <summary>The project this file's ID names in a vault: its primary record, or null when the vault has none.</summary>
    /// <param name="vault">The open vault.</param>
    /// <returns>The record.</returns>
    public ProjectRecord? ProjectIn(Vault vault) => ProjectRecords.FindById(vault, ProjectId);

    /// <summary>Resolves the file in one stage: the project's whole stage, with the file's lines added or in place of the same names.</summary>
    /// <remarks>A reference spelling one of the project's former names is read under its name now, since the header's ID decides the project.</remarks>
    /// <param name="vault">The open vault.</param>
    /// <param name="stage">The stage the person chose, <c>dev</c> unless they chose another.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <returns>The variables, named by the project's record and the stage, or why none of them.</returns>
    public EnvResolved Resolve(Vault vault, string stage, TimeProvider clock) => Resolve(vault, ProjectId, Document, stage, clock);

    /// <summary>Resolves the file in one stage leaving out the lines of some names, whose values the person typed for this one command.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="stage">The stage chosen.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <param name="without">The names whose lines are left out.</param>
    /// <returns>The variables, or why none of them.</returns>
    public EnvResolved Resolve(Vault vault, string stage, TimeProvider clock, IReadOnlySet<string> without)
    {
        ArgumentNullException.ThrowIfNull(without);

        return Resolve(vault, ProjectId, new EnvReferenceDocument([.. Document.Lines.Where(line => !without.Contains(line.Name))], []), stage, clock);
    }

    /// <summary>Resolves a header's project and the lines under it in one stage, as <see cref="Resolve(Vault, string, TimeProvider)"/> describes.</summary>
    internal static EnvResolved Resolve(Vault vault, string projectId, EnvReferenceDocument document, string stage, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(clock);

        if (ProjectRecords.FindById(vault, projectId) is not { } record)
        {
            return EnvResolved.Refused(projectId, EnvOutcome.NoProject, profile: stage, refusal: NotInVault(projectId));
        }

        var project = record.Name;
        var names = new HashSet<string>(record.Formerly.Prepend(project), StringComparer.Ordinal);

        if (document.Lines.FirstOrDefault(line => line.Reference is StageFreeReference free && !names.Contains(free.Project)) is { } elsewhere)
        {
            return EnvResolved.Refused(
                project,
                EnvOutcome.Invalid,
                [new EnvProblem(elsewhere.Name, $"({elsewhere.Reference}) names another project than this folder's, {project}")],
                stage);
        }

        var listing = EnvResolution.List(vault, project, stage);

        if (listing.Outcome is EnvOutcome.NoProject or EnvOutcome.NoProfile)
        {
            // A stage with nothing in it yet lacks each variable the file names, which the person may type.
            return EnvResolved.Refused(project, listing.Outcome, profile: stage).WithMissing(
                listing.Outcome == EnvOutcome.NoProfile
                    ? [.. document.Lines.Select(line => line.Reference is StageFreeReference free ? new EnvMissing(line.Name, project, stage, free.Key, free.Id) : null).OfType<EnvMissing>()]
                    : []);
        }

        var named = new HashSet<string>(document.Lines.Select(line => line.Name), StringComparer.Ordinal);
        var lines = listing.Variables.Select(variable => variable.Key).Distinct(StringComparer.Ordinal)
            .Where(key => !named.Contains(key))
            .Select(key => new ReferenceLine(key, new EnvReference(project, stage, key), null, 0))
            .Concat(document.Lines.Select(line => line.Reference is StageFreeReference free ? line with { Reference = free.In(stage) with { Project = project } } : line))
            .ToList();

        // Only the person's own runs and shell hook read a folder's file.
        return EnvReferenceResolution.Resolve(vault, new EnvReferenceDocument(lines, []), clock, toPerson: true).Labelled(project, stage)
            .WithLacks(EnvResolution.LackedOfDefault(vault, project, stage, lines.Select(line => line.Name)));
    }

    /// <summary>Why a file's project cannot be found in a vault.</summary>
    /// <param name="projectId">The ID the file names.</param>
    /// <returns>The sentence.</returns>
    public static string NotInVault(string projectId) => $"this folder's project (id {projectId}) is not in this vault";
}
