using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>An open vault a new item can be saved in, as the Save in pop-up names it.</summary>
internal sealed record SaveInChoice(AppVaultSession Session, string Account, string Vault)
{
    internal string Label => $"{Account} › {Vault}";

    public override string ToString() => Label;
}
