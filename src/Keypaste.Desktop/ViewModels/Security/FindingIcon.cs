using Keypaste.Core;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>The item's own kind and optional vault icon, read with the finding.</summary>
internal readonly record struct FindingIcon(EntryKind ItemKind, StoredIcon? Stored)
{
    internal string Kind => EntryKinds.Icon(ItemKind);
}
