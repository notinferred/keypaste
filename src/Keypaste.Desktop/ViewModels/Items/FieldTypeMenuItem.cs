using System.Windows.Input;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One type in a field's menu: its words, whether the field has it, and what chooses it.</summary>
internal sealed record FieldTypeMenuItem(FieldTypeChoice Choice, bool IsChosen, ICommand Command)
{
    internal string Label => Choice.Label;

    internal string Mark => IsChosen ? "check" : string.Empty;
}
