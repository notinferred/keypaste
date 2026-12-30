using Keypaste.Core.Home;

namespace Keypaste.Core.Projects;

/// <summary>Which environment of each project was last in view on this computer, by the random IDs of the project and the environment, so no name is on the disk and a rename keeps it.</summary>
public static class ProjectsInView
{
    /// <summary>The largest file read, in bytes. A larger one says nothing, and the next choice replaces it.</summary>
    public const int MaximumBytes = 256 * 1024;

    /// <summary>The most projects kept, the latest first.</summary>
    public const int MaximumProjects = 1000;

    /// <summary>The environment last in view.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="home"><c>KEYPASTE_HOME</c>, or null for the default home.</param>
    /// <returns>Its name now, or null where every environment was in view or none was kept.</returns>
    public static string? Read(Vault vault, string project, string? home) =>
        PlaceOf(vault, project, out var places) is { } place && Lines(home)?.Find(line => IsOf(line, place)) is { } line
            ? place.Stages.FirstOrDefault(stage => stage.IsLive && stage.Key == places.KeyOf(line[(line.IndexOf(' ', StringComparison.Ordinal) + 1)..]))?.Names[0]
            : null;

    /// <summary>Keeps the environment in view.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project; one the vault gave no ID yet is not kept.</param>
    /// <param name="environment">The environment, or null for every one.</param>
    /// <param name="home"><c>KEYPASTE_HOME</c>, or null for the default home.</param>
    public static void Keep(Vault vault, string project, string? environment, string? home)
    {
        if (PlaceOf(vault, project, out _) is not { } place || Lines(home) is not { } lines)
        {
            return;
        }

        List<string> kept = [.. lines.Where(line => !IsOf(line, place))];

        if (environment is not null && place.LiveStages(environment) is [var stage, ..])
        {
            kept.Insert(0, $"{place.Id} {stage.Id}");
        }
        else if (kept.Count == lines.Count)
        {
            return;
        }

        try
        {
            HomeFiles.Replace(KeypasteHome.ProjectsInViewPath(home), Encoding.ASCII.GetBytes(string.Concat(kept.Take(MaximumProjects).Select(line => line + "\n"))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The project opens on every environment next time.
        }
    }

    // The project by any ID a copy of the vault gave it, and no environment that was deleted, though its record keeps the ID.
    private static ProjectPlace? PlaceOf(Vault vault, string project, out ProjectPlaces places)
    {
        places = new(ProjectRecords.Read(vault));
        return places.LiveNamed(project) is [var place, ..] ? place : null;
    }

    private static bool IsOf(string line, ProjectPlace place) => place.Records.Any(record => line.StartsWith(record.Id + " ", StringComparison.Ordinal));

    private static List<string>? Lines(string? home)
    {
        var path = KeypasteHome.ProjectsInViewPath(home);

        try
        {
            return new FileInfo(path) is { Exists: true, Length: <= MaximumBytes } ? [.. File.ReadAllLines(path)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
