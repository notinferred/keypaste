using Keypaste.Core.Projects;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>One Yes to the person's own runs, as Settings lists it.</summary>
/// <param name="run">What it covers.</param>
/// <param name="project">The project's name now.</param>
/// <param name="folder">The folder as the person writes it.</param>
internal sealed partial class OwnRunItem(RunAllowance run, string project, string folder) : ObservableObject
{
    internal RunAllowance Run { get; } = run;

    /// <summary>The project and stage: acme · dev.</summary>
    internal string Name { get; } = $"{project} \u00b7 {run.Stage}";

    /// <summary>Where the runs come from: from Terminal in ~/code/acme.</summary>
    internal string Summary { get; } = $"from {run.App} in {folder}";

    [ObservableProperty]
    internal partial bool IsConfirmingRemove { get; set; }
}
