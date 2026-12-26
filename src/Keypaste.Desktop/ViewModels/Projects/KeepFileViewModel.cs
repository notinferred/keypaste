using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>Whether to keep a .env in a folder, and which environment it holds.</summary>
internal sealed partial class KeepFileViewModel : ObservableObject
{
    internal KeepFileViewModel(string folder, IReadOnlyList<string> environments, string environment, EnvFileFacts facts, IAsyncRelayCommand keep, Action without)
    {
        Folder = folder;
        Environments = environments;
        Environment = environment;
        Choices = [.. environments.Select(each => new EnvironmentChoice(ProjectFilesViewModel.Shown(each), each == environment, null, new RelayCommand(() => Hold(each))))];
        OffersIgnore = facts.WouldBeSaved;
        IgnoresFirst = facts.WouldBeSaved;
        GitLine = facts.Git switch
        {
            KeptEnvGit.Tracked => Strings.GitAlreadySavesIt,
            KeptEnvGit.Unknown => Strings.GitCouldntSay,
            _ => null,
        };
        CopiedLine = facts.SyncedBy is { } service ? UseText.FolderIsCopiedBy(service) : null;
        Keep = keep;
        Without = SheetCancel.Of(without, keep);
    }

    internal string Folder { get; }

    internal IReadOnlyList<string> Environments { get; }

    internal string Question => UseText.KeepEnvIn(ProjectFilesViewModel.NameOf(Folder));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OnDisk))]
    internal partial string Environment { get; private set; }

    internal IReadOnlyList<EnvironmentChoice> Choices { get; }

    private void Hold(string environment)
    {
        Environment = environment;

        foreach (var (choice, each) in Choices.Zip(Environments))
        {
            choice.IsChosen = each == environment;
        }
    }

    internal string OnDisk => UseText.SecretsStayInFile(ProjectFilesViewModel.Shown(Environment));

    internal string MachineWords => ProjectFilesViewModel.WordsWith([.. Environments, ProjectFilesViewModel.NameOf(Folder), "git rm --cached .env"]);

    /// <summary>That Git saves the file whatever .gitignore says, or couldn't say, or null.</summary>
    internal string? GitLine { get; }

    internal bool HasGitLine => GitLine is not null;

    /// <summary>That a cloud service copies the folder, or null.</summary>
    internal string? CopiedLine { get; }

    internal bool HasCopiedLine => CopiedLine is not null;

    /// <summary>Whether Git would save the file, so adding it to .gitignore first is offered.</summary>
    internal bool OffersIgnore { get; }

    [ObservableProperty]
    internal partial bool IgnoresFirst { get; set; }

    internal IRelayCommand Keep { get; }

    /// <summary>Leaves the folder linked with no .env.</summary>
    internal IRelayCommand Without { get; }
}
