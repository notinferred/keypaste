namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A project's pages.</summary>
internal enum ProjectPage
{
    /// <summary>The table of its keys.</summary>
    Values = 0,

    /// <summary>Its folders and their .env files.</summary>
    Here = 1,

    /// <summary>What agents can read.</summary>
    Agents = 2,
}
