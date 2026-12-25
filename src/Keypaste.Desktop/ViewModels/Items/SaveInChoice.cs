using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>The open vault a shared link's item is saved in, and its name.</summary>
internal sealed record SaveInChoice(AppVaultSession Session, string Vault);
