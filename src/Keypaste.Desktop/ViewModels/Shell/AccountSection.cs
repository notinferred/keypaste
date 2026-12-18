using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>The local account and the vaults it holds: before accounts that sync, the one on this computer.</summary>
/// <param name="Title">On this Mac, or On this PC.</param>
/// <param name="Vaults">The vaults open in the app, the one in view first.</param>
internal sealed record AccountSection(string Title, IReadOnlyList<VaultSection> Vaults)
{
    /// <summary>What the local account is called on this platform.</summary>
    internal static string LocalTitle => OperatingSystem.IsMacOS() ? Strings.OnThisMac : Strings.OnThisPc;
}
