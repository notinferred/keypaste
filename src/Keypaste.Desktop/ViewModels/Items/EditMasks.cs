namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>Why an item's open Edit is masked; each clears its own way.</summary>
[Flags]
internal enum EditMasks
{
    None = 0,

    /// <summary>The window lost focus, minimized or hid; it clears when the window is in front again.</summary>
    Window = 1,

    /// <summary>A menu opened; it clears at the person's next key or click in the edit.</summary>
    Menu = 2,

    /// <summary>Hide a revealed value after passed; it clears at the person's next key or click in the edit.</summary>
    Timer = 4,
}
