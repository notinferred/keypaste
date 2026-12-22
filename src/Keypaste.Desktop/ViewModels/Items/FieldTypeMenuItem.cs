using System.Windows.Input;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One type in a field's menu: its words, whether the field has it, and what chooses it.</summary>
internal sealed record FieldTypeMenuItem(FieldTypeChoice Choice, bool IsChosen, ICommand Command) : IMenuChoice
{
    public string Label => Choice.Label;

    public object Parameter => Choice;
}
