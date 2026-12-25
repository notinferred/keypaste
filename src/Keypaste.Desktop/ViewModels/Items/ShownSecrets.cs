using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// Whether the secrets a form draws in the clear are masked for now: its window lost focus, minimized or hid, a menu opened, or they sat
/// untouched for <see cref="Mask.HideRevealedAfter"/>. The form stays open and unsaved.
/// </summary>
/// <param name="clock">What times the last of them.</param>
/// <param name="post">Runs work on the window's thread.</param>
/// <param name="passed">Run as that time passes, before the mask.</param>
internal sealed class ShownSecrets(TimeProvider clock, Action<Action> post, Action? passed = null) : ObservableObject, IDisposable
{
    // Each way back clears only its own reason, so the window coming back doesn't show what the minute hid.
    private EditMasks _maskedBy;
    private ITimer? _shows;

    internal bool IsMasked => _maskedBy != EditMasks.None;

    private bool IsOpen => _shows is not null;

    /// <summary>The form draws its secrets from now, for <see cref="Mask.HideRevealedAfter"/>.</summary>
    internal void Start()
    {
        _shows?.Dispose();
        _shows = clock.CreateTimer(_ => post(() => MaskFor(EditMasks.Timer)), null, Mask.HideRevealedAfter, Timeout.InfiniteTimeSpan);
    }

    /// <summary>The form draws none any more.</summary>
    internal void Stop()
    {
        _shows?.Dispose();
        _shows = null;
        Set(EditMasks.None);
    }

    internal void MaskFor(EditMasks why)
    {
        if (!IsOpen)
        {
            return;
        }

        if (why == EditMasks.Timer)
        {
            passed?.Invoke();
        }

        Set(_maskedBy | why);
    }

    /// <summary>The window is in front again: what its leaving masked shows again; a menu's or the minute's mask waits for the person's next key or click.</summary>
    internal void WindowBack()
    {
        if (IsOpen)
        {
            Set(_maskedBy & ~EditMasks.Window);
        }
    }

    /// <summary>The person's key or click in the form: its secrets show again, for another <see cref="Mask.HideRevealedAfter"/>.</summary>
    internal void Touched()
    {
        if (IsOpen)
        {
            Set(EditMasks.None);
            _shows?.Change(Mask.HideRevealedAfter, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>The person's paste came in: it shows as a key typed does, or once the window is in front again.</summary>
    internal void Pasted()
    {
        if (IsOpen)
        {
            Set(_maskedBy & EditMasks.Window);
            _shows?.Change(Mask.HideRevealedAfter, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose() => Stop();

    private void Set(EditMasks masks)
    {
        if (masks != _maskedBy)
        {
            _maskedBy = masks;
            OnPropertyChanged(nameof(IsMasked));
        }
    }
}
