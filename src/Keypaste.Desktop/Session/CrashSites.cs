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

    /// <summary>Converting a vault failed in a way nobody expected, as it was unlocked, reloaded, merged or imported.</summary>
    internal const string UpgradeSite = "VaultUpgrade.Run";

    /// <summary>What a screen reads once a save ended could not be read, so the window read it itself.</summary>
    internal const string ReadingSite = "AppVaultSession.ReadAfterWrite";

    /// <summary>The owner refused a request as one that could not be completed.</summary>
    internal const string OwnerSite = "SessionAuthority.Decided";
}
