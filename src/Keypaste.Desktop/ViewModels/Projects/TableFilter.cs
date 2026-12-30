namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>Which of a project's keys its table shows.</summary>
internal enum TableFilter
{
    /// <summary>Every key.</summary>
    None = 0,

    /// <summary>The keys an environment in view has no value for.</summary>
    Missing = 1,

    /// <summary>The keys whose secret is the same in two environments.</summary>
    SameSecret = 2,
}
