using Keypaste.Core.Agents;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The sheet that changes what an agent can see.</summary>
internal sealed partial class SeeSheetViewModel : AgentSheetViewModel
{
    private readonly Func<SeenChoice, Task<string?>> _save;
    private readonly Action _close;

    /// <param name="title">Its question.</param>
    /// <param name="holds">What the vault holds.</param>
    /// <param name="start">What is chosen at first.</param>
    /// <param name="save">Saves what was chosen.</param>
    /// <param name="close">Closes it.</param>
    internal SeeSheetViewModel(string title, VaultHoldings holds, SeenChoice start, Func<SeenChoice, Task<string?>> save, Action close)
        : base(title, close)
    {
        (_save, _close) = (save, close);
        Picker = new SeenPickerViewModel(holds, start);
    }

    /// <summary>What it can see.</summary>
    internal SeenPickerViewModel Picker { get; }

    /// <summary>Saves what is chosen.</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (await TryAsync(() => _save(Picker.Choice)))
        {
            _close();
        }
    }
}
