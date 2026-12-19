namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>How a share's status dot is drawn.</summary>
internal enum ShareStatusTone
{
    /// <summary>Gone, expired or not known.</summary>
    Muted = 0,

    /// <summary>Opened at least once and still opening: blue, since several links can be partly used and amber is one per view.</summary>
    Info = 1,

    /// <summary>Still opening and not opened yet.</summary>
    Ok = 2,
}
