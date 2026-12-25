namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>Where the app's updates stand.</summary>
internal enum UpdateState
{
    /// <summary>This copy cannot update itself.</summary>
    Unavailable,

    /// <summary>Nothing checked yet.</summary>
    Unchecked,

    Checking,

    /// <summary>The last check found this version current.</summary>
    Current,

    /// <summary>The last check reached nothing usable.</summary>
    CheckFailed,

    /// <summary>A later release is offered and not downloaded, since Check for updates automatically is off.</summary>
    Available,

    /// <summary>The offered release is downloading and being checked; the installed app is as it was.</summary>
    Preparing,

    /// <summary>The offered release passed every check and waits for Update now or a quit.</summary>
    Ready,

    /// <summary>The last download or check of the release was refused; the release is still offered and the next check tries again.</summary>
    Refused,

    /// <summary>Copying a Mac copy from its disk image into Applications.</summary>
    Moving,

    /// <summary>Move to Applications did not copy or check the app; nothing in Applications changed.</summary>
    MoveRefused,

    /// <summary>Update now was chosen: the app is quitting into the update.</summary>
    Installing,
}
