namespace Keypaste.Desktop.Views.Vaults;

/// <summary>A sideways shake as declared: how long it runs, and the offsets it passes through at cues from 0 to 1, moving straight between them.</summary>
internal sealed record Shake(TimeSpan Duration, IReadOnlyList<(double Cue, double Offset)> Stops)
{
    /// <summary>Where the shake has the field at <paramref name="progress"/>, from 0 to 1 of its duration.</summary>
    internal double OffsetAt(double progress)
    {
        for (var i = 1; i < Stops.Count; i++)
        {
            var (fromCue, from) = Stops[i - 1];
            var (toCue, to) = Stops[i];

            if (progress <= toCue)
            {
                return from + ((to - from) * ((progress - fromCue) / (toCue - fromCue)));
            }
        }

        return Stops[^1].Offset;
    }
}
