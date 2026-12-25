namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What one environment gets from an import.</summary>
internal enum ImportChoice
{
    /// <summary>The names and their values.</summary>
    Values = 0,

    /// <summary>The names alone, which show as missing until someone fills them in.</summary>
    Names = 1,

    /// <summary>Nothing.</summary>
    Skip = 2,
}
