namespace Keypaste.Desktop.Presentation;

/// <summary>What a stored value shows in place of its characters, wherever it is drawn: a fixed number of dots, so the mask tells nothing of the value (DESIGN, mask).</summary>
internal static class Mask
{
    /// <summary>How many dots every stored value's mask draws, whatever its length.</summary>
    internal const int StoredDots = 12;

    /// <summary>A stored value's mask as text, for a line drawn as text.</summary>
    internal static string Stored { get; } = new('•', StoredDots);
}
