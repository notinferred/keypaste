namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One environment a .env can hold, as a switch or a menu's row.</summary>
internal sealed partial class EnvironmentChoice : ObservableObject
{
    internal EnvironmentChoice(string name, bool isChosen, string? missing, IRelayCommand choose)
    {
        Name = name;
        IsChosen = isChosen;
        Missing = missing;
        Choose = choose;
    }

    /// <summary>Its name, fit to show.</summary>
    internal string Name { get; }

    [ObservableProperty]
    internal partial bool IsChosen { get; set; }

    /// <summary>How many keys it lacks, in words, or null when it lacks none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMissing))]
    internal partial string? Missing { get; private set; }

    internal bool HasMissing => Missing is not null;

    /// <summary>Has the file hold it.</summary>
    internal IRelayCommand Choose { get; }
}
