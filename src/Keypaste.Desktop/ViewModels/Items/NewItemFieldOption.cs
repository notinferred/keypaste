using System.Windows.Input;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One field option as the add button's list shows it, with its icon.</summary>
internal sealed record NewItemFieldOption(NewItemField Field, string Label, string Icon) : IMenuChoice
{
    /// <summary>Adds it, once a form offers it.</summary>
    public ICommand? Command { get; init; }

    public object Parameter => Field;
}
