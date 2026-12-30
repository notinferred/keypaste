using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One of an older item's connections: where it is kept, and the actions that take it.</summary>
internal sealed record DatabaseVersionColumn(DatabaseSource Source, string Name, string Where, RelayCommand UseCommand, AsyncRelayCommand CopyCommand)
{
    internal string UseSpoken => $"{Strings.UseThisOne}: {Name}";

    internal string CopySpoken => $"{Strings.Copy}: {Name}";
}
