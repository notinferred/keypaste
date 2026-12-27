using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>Hides values that show beside one another, rather than one at a time, once <see cref="Mask.HideRevealedAfter"/> passes.</summary>
/// <param name="clock">What times them.</param>
/// <param name="hide">Hides them.</param>
internal sealed class RevealTime(TimeProvider clock, Action hide)
{
    private ITimer? _hides;

    /// <summary>Starts their time as they show, and ends it as they hide.</summary>
    internal void Run(bool shows)
    {
        _hides?.Dispose();
        _hides = null;

        if (shows)
        {
            ITimer? started = null;
            _hides = started = clock.CreateTimer(_ => UiThread.Post(() => End(started)), null, Mask.HideRevealedAfter, Timeout.InfiniteTimeSpan);
        }
    }

    // One already on its way as the values hid or showed again hides nothing.
    private void End(ITimer? passed)
    {
        if (_hides is not null && ReferenceEquals(_hides, passed))
        {
            hide();
        }
    }
}
