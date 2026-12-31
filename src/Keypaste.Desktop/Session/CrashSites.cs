namespace Keypaste.Desktop.Session;

/// <summary>Where in a session an unexpected failure happened, as a crash report names it.</summary>
internal static class CrashSites
{
    /// <summary>A prompt window could not be shown, so the request was refused.</summary>
    internal const string PromptSite = "WindowApprovalChannel.Show";

    /// <summary>Windows Hello failed in a way it does not report as an outcome.</summary>
    internal const string WindowsHelloSite = "WindowsHello.Sign";

    /// <summary>Touch ID failed in a way it does not report as an outcome.</summary>
    internal const string TouchIdSite = "TouchId.Keychain";

    /// <summary>A vault's upgrade failed in a way it does not raise as a refusal, so the vault was not opened.</summary>
    internal const string UpgradeSite = "VaultUpgrade.Run";

    /// <summary>The owner refused a request as one that could not be completed.</summary>
    internal const string OwnerSite = "SessionAuthority.Decided";
}
