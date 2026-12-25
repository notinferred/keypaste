using Keypaste.Core.Requests;

namespace Keypaste.Core.Projects;

/// <summary>Reads the names a <see cref="ProjectQuestion"/> asks for, the same way for a vault the command opened and for one the keypaste app has open.</summary>
public static class ProjectReader
{
    /// <summary>Reads the answer from an open vault.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="question">What is asked.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <returns>The answer.</returns>
    public static ProjectReading Read(Vault vault, ProjectQuestion question, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(clock);

        var catalog = ProjectCatalog.Read(vault);

        if (question.Project is not { } project)
        {
            return new ProjectReading(catalog.Projects) { Warnings = [.. catalog.Problems.Select(Sentence)] };
        }

        if (catalog.Find(project) is not { } listing)
        {
            return new ProjectReading([]);
        }

        if (question.Compares)
        {
            return new ProjectReading([listing]) { Comparisons = Compared(EnvMatrix.Build(vault, project, clock), question.Stages) };
        }

        return new ProjectReading([listing])
        {
            // What the project's record could not match back after an edit in another app, so a reference refused by its ID is explained.
            Warnings = [.. ProjectRecords.Findings(vault).Where(finding => string.Equals(finding.Project, project, StringComparison.Ordinal)).Select(finding => Shown(finding.Text))],
            Keys = [.. listing.Environments.SelectMany(stage => EnvResolution.List(vault, project, stage.Name).Sources
                .Select(source => new ProjectKey(stage.Name, source.Entry with { Uuid = null }, source.Key)))],
        };
    }

    private static IReadOnlyList<StageComparison> Compared(EnvMatrix matrix, (string A, string B)? stages)
    {
        var names = matrix.Profiles.Select(profile => profile.Name).ToList();

        (string A, string B)[] pairs = stages is not { } asked ? [.. names.Skip(1).Select(other => (names[0], other))]
            : names.Contains(asked.A, StringComparer.Ordinal) && names.Contains(asked.B, StringComparer.Ordinal) ? [asked]
            : [];

        return [.. pairs.Select(pair => new StageComparison(pair.A, pair.B, EnvDiff.Compare(matrix, pair.A, pair.B)))];
    }

    /// <summary>A tag that starts like a project tag and is ignored, and whether it still protects its item.</summary>
    private static string Sentence(ProjectTagProblem problem) =>
        Shown($"'{(problem.Entry.GroupPath.Length == 0 ? problem.Entry.Title : $"{problem.Entry.GroupPath}/{problem.Entry.Title}")}' has the tag '{problem.Tag}', which puts it in no project: {problem.Problem}"
            + (problem.Protects ? "; every release of the item is still asked about live" : string.Empty));

    private static string Shown(string text) => EntryNameSanitizer.SanitizeProse(text, 512).Text;
}
