using Keypaste.Core.Settings;

namespace Keypaste.Desktop.Presentation;

/// <summary>What a stored value shows in place of its characters, wherever it is drawn: a fixed number of dots, so the mask tells nothing of the value (DESIGN, mask).</summary>
internal static class Mask
{
    /// <summary>How many dots every stored value's mask draws, whatever its length.</summary>
    public const int StoredDots = 12;

    /// <summary>A stored value's mask as text, for a line drawn as text.</summary>
    public static string Stored { get; } = new('•', StoredDots);

    /// <summary>
    /// How long a value shown in the clear stays shown without the person acting on it: Settings' Hide a revealed value after, which the app
    /// sets here as it starts and at each change, so every place that shows one reads the same time.
    /// </summary>
    public static TimeSpan HideRevealedAfter { get; set; } = TimeSpan.FromSeconds(AppSettings.DefaultHideRevealedSeconds);
}
