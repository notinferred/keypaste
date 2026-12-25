namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>A sheet over the Agents page: what it is called, and saving what it changes or saying why it can't.</summary>
/// <param name="title">Its title.</param>
/// <param name="close">Closes it.</param>
internal abstract partial class AgentSheetViewModel(string title, Action close) : ObservableObject
{
    /// <summary>What it is called.</summary>
    [ObservableProperty]
    internal partial string Title { get; private protected set; } = title;

    /// <summary>The tool's mark in its tile, or null for <see cref="Icon"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTile))]
    internal partial string? Mark { get; set; }

    /// <summary>The icon in its tile, or null for no tile.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTile))]
    internal partial string? Icon { get; set; }

    /// <summary>Whether it has a tile before its title.</summary>
    internal bool HasTile => Mark is not null || Icon is not null;

    /// <summary>Why nothing was changed, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    internal partial string Problem { get; private protected set; } = string.Empty;

    /// <summary>Whether it says why nothing was changed.</summary>
    internal bool HasProblem => Problem.Length > 0;

    /// <summary>Whether it is saving.</summary>
    [ObservableProperty]
    internal partial bool IsBusy { get; private set; }

    /// <summary>Closes it and changes nothing.</summary>
    [RelayCommand]
    private void Close() => close();

    /// <summary>Saves, and closes once it is saved. What fails stays open and says why.</summary>
    /// <param name="save">Saves, and gives null or why it couldn't.</param>
    /// <returns>Whether it saved.</returns>
    protected async Task<bool> TryAsync(Func<Task<string?>> save)
    {
        if (IsBusy)
        {
            return false;
        }

        IsBusy = true;

        try
        {
            Problem = await save() ?? string.Empty;
        }
        finally
        {
            IsBusy = false;
        }

        return !HasProblem;
    }
}
