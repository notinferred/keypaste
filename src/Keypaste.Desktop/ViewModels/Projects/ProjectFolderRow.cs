namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A linked folder's line: its .env or that it has none, what the file holds and how it is.</summary>
internal sealed class ProjectFolderRow
{
    internal required string Path { get; init; }

    internal required string Icon { get; init; }

    /// <summary>The environment its file holds.</summary>
    internal required string Environment { get; init; }

    /// <summary>The keys other environments have and the file lacks, or null.</summary>
    internal string? Lacks { get; init; }

    internal bool HasLacks => Lacks is not null;

    /// <summary>That production's secrets are in a file, or null.</summary>
    internal string? OnDisk { get; init; }

    internal bool IsOnDisk => OnDisk is not null;

    /// <summary>What else there is to know of its file, a line each.</summary>
    internal IReadOnlyList<ProjectFolderNote> Notes { get; init; } = [];

    /// <summary>What <see cref="MachineWords"/> sets in monospace in its lines.</summary>
    internal required string MachineWords { get; init; }

    /// <summary>How the file is, in a few words.</summary>
    internal required string State { get; init; }

    internal bool IsUpToDate { get; init; }

    /// <summary>Whether something stops the file.</summary>
    internal bool NeedsYou { get; init; }

    /// <summary>What its button does: settles what stops the file, or keeps one. Null while there is nothing to do.</summary>
    internal string? ActionWords { get; init; }

    internal bool HasAction => ActionWords is not null;

    internal IRelayCommand? Act { get; init; }

    /// <summary>The environments it can hold, or none while no file is kept or its folder isn't there.</summary>
    internal required IReadOnlyList<EnvironmentChoice> Choices { get; init; }

    internal bool OffersChoices => Choices.Count > 0;

    internal required string ChoicesLabel { get; init; }

    /// <summary>Why it can't be given another environment, or null while the vault can be changed.</summary>
    internal string? ReadOnlyReason { get; init; }

    internal bool KeepsFile { get; init; }

    internal required string MoreLabel { get; init; }

    internal required IRelayCommand Stop { get; init; }

    internal required IAsyncRelayCommand Unlink { get; init; }

    /// <summary>"Unlink folder", with dots when it asks first.</summary>
    internal required string UnlinkWords { get; init; }
}
