using Keypaste.Desktop.ViewModels.Shell;
namespace Keypaste.Desktop.ViewModels;

/// <summary>What a folder dialog asks for.</summary>
internal enum FolderAsk
{
    /// <summary>A new folder's name.</summary>
    New = 0,

    /// <summary>A folder's new name.</summary>
    Rename = 1,

    /// <summary>Whether to delete a folder with what it holds.</summary>
    Delete = 2,
}

/// <summary>The dialog over the window that names a new folder, renames one, or asks before deleting one with what it holds.</summary>
internal sealed partial class FolderPrompt : ObservableObject
{
    private readonly Func<FolderPrompt, Task> _confirm;
    private readonly Action _cancel;

    internal FolderPrompt(FolderAsk ask, VaultSection vault, string groupPath, Func<FolderPrompt, Task> confirm, Action cancel)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(groupPath);
        ArgumentNullException.ThrowIfNull(confirm);
        ArgumentNullException.ThrowIfNull(cancel);

        Ask = ask;
        Vault = vault;
        GroupPath = groupPath;
        _confirm = confirm;
        _cancel = cancel;
    }

    internal FolderAsk Ask { get; }

    /// <summary>The vault whose folder it is.</summary>
    internal VaultSection Vault { get; }

    /// <summary>The folder renamed or deleted; empty for a new one.</summary>
    internal string GroupPath { get; }

    /// <summary>What the dialog asks, in its title.</summary>
    internal required string Heading { get; init; }

    /// <summary>What it says under the title, or empty.</summary>
    internal string Detail { get; init; } = string.Empty;

    internal bool HasDetail => Detail.Length > 0;

    /// <summary>The action's button, named by its result.</summary>
    internal required string ConfirmLabel { get; init; }

    /// <summary>Whether the dialog asks for a name: a new folder's or a renamed one's.</summary>
    internal bool AsksName => Ask != FolderAsk.Delete;

    /// <summary>Whether the action is drawn as danger and never answers Return: a deletion.</summary>
    internal bool IsDanger => Ask == FolderAsk.Delete;

    /// <summary>Whether the chosen items move into the folder once it is made, as New folder… in Move to folder does.</summary>
    internal bool ThenMovesChosen { get; init; }

    /// <summary>The name typed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    internal partial string Name { get; set; } = string.Empty;

    /// <summary>Why the name was refused, under the field, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    internal partial string? Problem { get; set; }

    internal bool HasProblem => Problem is not null;

    partial void OnNameChanged(string value) => Problem = null;

    [RelayCommand]
    private Task ConfirmAsync() => _confirm(this);

    [RelayCommand]
    private void Cancel() => _cancel();
}
