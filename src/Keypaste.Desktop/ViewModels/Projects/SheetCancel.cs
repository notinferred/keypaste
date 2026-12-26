namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A sheet's Cancel, which is off while anything the sheet does runs, so no sheet closes over a write that still happens.</summary>
internal static class SheetCancel
{
    /// <param name="close">Closes the sheet.</param>
    /// <param name="acts">What the sheet's other buttons do.</param>
    /// <returns>The command for Cancel and Esc.</returns>
    internal static RelayCommand Of(Action close, params IReadOnlyList<IAsyncRelayCommand> acts)
    {
        var cancel = new RelayCommand(close, () => !acts.Any(act => act.IsRunning));

        foreach (var act in acts)
        {
            act.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName is nameof(IAsyncRelayCommand.IsRunning))
                {
                    cancel.NotifyCanExecuteChanged();
                }
            };
        }

        return cancel;
    }
}
