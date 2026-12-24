namespace Keypaste.Desktop.Clipboard;

/// <summary>The clipboard held open by keypaste, so no other program can change it until this is disposed.</summary>
internal interface IClipboardHold : IDisposable
{
    /// <summary>Empties the clipboard.</summary>
    void Empty();
}
