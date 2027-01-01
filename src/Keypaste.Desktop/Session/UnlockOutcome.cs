namespace Keypaste.Desktop.Session;

/// <summary>What happened when the user tried to open a vault.</summary>
/// <remarks>
/// <para>
/// A closed set rather than an exception, because every one of these is an ordinary thing a person
/// does and none of them is an error the app should present as one. The unlock screen maps each to
/// one calm sentence: a red warning for a normal action is an anti-pattern, and mistyping a password
/// is the most normal action there is.
/// </para>
/// <para>
/// <see cref="NotAKdbx"/> is distinct from <see cref="Failed"/> on purpose. It is answered by
/// <see cref="Core.KdbxHeader.Read"/> before a password is asked for at all, so a person who
/// dropped the wrong file learns that immediately rather than after typing.
/// </para>
/// </remarks>
internal enum UnlockOutcome
{
    /// <summary>The vault is open.</summary>
    Opened = 0,

    /// <summary>The master password was wrong.</summary>
    WrongPassword = 1,

    /// <summary>There is no file at that path.</summary>
    NotFound = 2,

    /// <summary>There is a file, and it is not a KDBX vault.</summary>
    NotAKdbx = 3,

    /// <summary>The file is a vault and something else went wrong reading it.</summary>
    Failed = 4,

    /// <summary>The keyfile is missing, unreadable, empty, a vault, or one this build cannot read.</summary>
    KeyfileUnusable = 5,

    /// <summary>Another keypaste process holds this vault, so it was not opened.</summary>
    HeldElsewhere = 6,

    /// <summary>The hardware key gave no response; <see cref="AppVaultSession.LastHardwareKeyFailure"/> says why.</summary>
    HardwareKeyFailed = 7,

    /// <summary>A quick unlock gave no key back; <see cref="AppVaultSession.LastQuickUnlock"/> says why.</summary>
    QuickUnlockRefused = 8,

    /// <summary>The key a quick unlock kept no longer opens the vault, whose key was changed, so the copy was dropped.</summary>
    KeyChanged = 9,

    /// <summary>A newer keypaste wrote the vault in a format this build can't read, so it was not opened.</summary>
    NewerFormat = 10,

    /// <summary>The vault needed its one-time upgrade to the current format and the upgrade couldn't be saved, so it was not opened.</summary>
    UpgradeFailed = 11,

    /// <summary>The vault needs its one-time upgrade, which the person was not yet asked about, so it was not opened.</summary>
    NeedsUpgrade = 12,

    /// <summary>Another program saved the vault while keypaste was upgrading it, so nothing was changed and it was not opened.</summary>
    UpgradeFileChanged = 13,

    /// <summary>A lock arrived while the vault was being opened, such as the computer going to sleep, so it was not opened.</summary>
    LockedMeanwhile = 14,

    /// <summary>An unexpected error stopped the vault's upgrade, so it was not opened; <see cref="AppVaultSession.IsUpgradeFileUnchanged"/> and <see cref="AppVaultSession.IsUpgradeReported"/> say what is known of it.</summary>
    UpgradeStopped = 15,

    /// <summary>The vault's format mark is a value no keypaste writes, so it was not opened.</summary>
    DamagedFormat = 16,
}
