namespace Keypaste.Desktop.Session;

/// <summary>Why a vault stopped being unlocked.</summary>
/// <remarks>
/// The reason reaches the user interface, because "you were away" and "you pressed Ctrl+L" deserve
/// different words on the unlock screen, and neither should look like a failure.
/// </remarks>
internal enum VaultLockReason
{
    /// <summary>Nobody touched the app for <see cref="AppVaultSession.IdleTimeout"/>.</summary>
    Idle = 0,

    /// <summary>The user asked for it.</summary>
    Manual = 1,

    /// <summary>The app is closing.</summary>
    Shutdown = 2,

    /// <summary>A different vault was opened, so this one was closed first.</summary>
    Replaced = 3,

    /// <summary>The window was minimized and the user asked for that to lock.</summary>
    Minimized = 4,

    /// <summary>The vault's access changed and it did not open again under the new factors.</summary>
    AccessChanged = 5,

    /// <summary><c>keypaste lock</c> asked, over the vault's endpoint.</summary>
    Requested = 6,

    /// <summary>The window was closed into the menu bar or tray.</summary>
    Closed = 7,

    /// <summary>A reload found that another program changed what unlocks the vault.</summary>
    ReloadRefused = 8,

    /// <summary>The computer went to sleep, with Lock on sleep on.</summary>
    Slept = 9,

    /// <summary>The computer's screen locked, with Lock when the screen locks on.</summary>
    ScreenLocked = 10,
}
