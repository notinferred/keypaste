using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What a project's table asks of the screen it is on.</summary>
internal sealed record ProjectTableActions
{
    /// <summary>Says a problem, or takes the last one away with null.</summary>
    internal Action<string?> Report { get; init; } = _ => { };

    /// <summary>Says what was done, with a line under it and what undoes it, either of which may be absent.</summary>
    internal Action<string, string?, ToastAction?> Say { get; init; } = (_, _, _) => { };

    /// <summary>Takes back an offer that can no longer do anything.</summary>
    internal Action<ToastAction> Withdraw { get; init; } = _ => { };

    /// <summary>Says what was done and what it left for the person to settle.</summary>
    internal Action<string, string?, ToastAction?> Warn { get; init; } = (_, _, _) => { };

    /// <summary>Copies a value and counts the copy as a use of its item.</summary>
    internal Func<EntryName, Func<Task>, Task> CopyCounted { get; init; } = (_, copy) => copy();

    /// <summary>What a save did to the .env files it reaches, for its notice; null when it reached none.</summary>
    internal Func<IReadOnlyCollection<string>, Task<SaveNote?>> Saved { get; init; } = _ => Task.FromResult<SaveNote?>(null);

    /// <summary>The .env files here that keep an environment.</summary>
    internal Func<string, IReadOnlyList<string>> KeptIn { get; init; } = _ => [];

    /// <summary>Shows the project's folders on this computer.</summary>
    internal Action ShowFolders { get; init; } = () => { };

    /// <summary>Has the list of projects read again, once a save adds or takes away what it counts.</summary>
    internal Action ProjectsChanged { get; init; } = () => { };

    /// <summary>Shows a change made after the project was left on whatever is in view.</summary>
    internal Action ChangedElsewhere { get; init; } = () => { };

    /// <summary>Opens the generator for the field a value is in, or for one no item holds yet, naming its key and every place it changes, and hands over the value chosen.</summary>
    internal Action<ProjectLogin?, string, string, Func<SecretField, bool>> Generate { get; init; } = (_, _, _, _) => { };

    /// <summary>Opens the import check on text that was pasted.</summary>
    internal Action<string> Import { get; init; } = _ => { };
}
