using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>A field button takes one action per press, even if the field changes while it has focus.</summary>
internal class FieldActionButton : Button
{
    private bool _spaceCancelled;
    private bool _cancelledRelease;

    protected override Type StyleKeyOverride => typeof(Button);

    // Space clicks on release. A new command must not inherit an earlier press.
    internal void CancelPress() => _spaceCancelled = true;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (e.Key is Key.Enter or Key.Space && this.FindAncestorOfType<CopyableValue>() is not null)
        {
            RowKeys.WaitForRelease(this, e.Key);
            _spaceCancelled = e.Key != Key.Space;
        }

        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // Button must still receive the release to end its pressed state.
        _cancelledRelease = e.Key == Key.Space && _spaceCancelled;
        try
        {
            base.OnKeyUp(e);
        }
        finally
        {
            _cancelledRelease = false;
        }
    }

    protected sealed override void OnClick()
    {
        if (!_cancelledRelease)
        {
            Activate();
        }
    }

    protected virtual void Activate() => base.OnClick();
}
