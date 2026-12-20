using Keypaste.Core;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>An item whose open edit a lock dropped: its name as people read it, and where to open it again after the unlock; never a value.</summary>
internal sealed record DroppedEdit(string Item, EntryName Name, AppVaultSession Vault);
