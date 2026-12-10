namespace Keypaste.Desktop.Session;

/// <summary>The one prompt on screen every open vault's requests share, whichever vault asked.</summary>
internal interface IPromptScreen
{
    /// <summary>Whether a prompt waits for the person's answer or is on its way to the screen, which no file dropped on the main window or system dialog goes ahead of.</summary>
    bool IsAsking { get; }

    /// <summary>
    /// Brings the prompt on screen forward with nothing focused and no key pressing its allows, arming them again a second
    /// later. Called on the UI thread, for the person's press of Show the prompt on Agents or in the notification, and nothing else.
    /// </summary>
    /// <returns>False when no prompt is on screen or it is already answered.</returns>
    bool BringForward();
}
