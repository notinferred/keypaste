namespace Keypaste.Desktop.Presentation;

/// <summary>A view model's request that a control take the keyboard, answered once however often the control is drawn again. Asking anew takes a new one.</summary>
internal sealed class FocusRequest
{
    /// <summary>Whether a control took the keyboard for it.</summary>
    internal bool IsAnswered { get; set; }
}
