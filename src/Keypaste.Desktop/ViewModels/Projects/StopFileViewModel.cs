namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What happens to a .env keypaste stops updating.</summary>
/// <param name="question">The question, naming the folder.</param>
/// <param name="line">What stays in the file if it is left.</param>
/// <param name="machineWords">What is set in monospace.</param>
/// <param name="leave">Leaves the file as it is.</param>
/// <param name="remove">Removes it.</param>
/// <param name="close">Closes the question.</param>
internal sealed class StopFileViewModel(string question, string line, string machineWords, IAsyncRelayCommand leave, IAsyncRelayCommand remove, Action close)
{
    internal string Question { get; } = question;

    internal string Line { get; } = line;

    internal string MachineWords { get; } = machineWords;

    internal IAsyncRelayCommand Leave { get; } = leave;

    internal IAsyncRelayCommand Remove { get; } = remove;

    /// <summary>Goes on updating it.</summary>
    internal IRelayCommand Cancel { get; } = SheetCancel.Of(close, leave, remove);
}
