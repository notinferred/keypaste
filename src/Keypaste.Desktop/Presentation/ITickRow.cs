namespace Keypaste.Desktop.Presentation;

/// <summary>A row of a list whose rows are ticked, as <c>TickList</c> reads it.</summary>
internal interface ITickRow
{
    /// <summary>Whether it is a heading, which nothing chooses.</summary>
    bool IsHeading { get; }

    /// <summary>Ticks it, or takes its tick away.</summary>
    void Toggle();
}
