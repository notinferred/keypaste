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

    internal string MachineWords => ProjectFilesViewModel.WordsWith([.. Environments, ProjectFilesViewModel.NameOf(Folder)]);

    /// <summary>Whether Git would save the file, so adding it to .gitignore first is offered.</summary>
    internal bool OffersIgnore { get; }

    [ObservableProperty]
    internal partial bool IgnoresFirst { get; set; }

    internal IRelayCommand Keep { get; }

    /// <summary>Leaves the folder linked with no .env.</summary>
    internal IRelayCommand Without { get; }
}
