using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>A field button takes one action per press, even if the field changes while it has focus.</summary>
internal class FieldActionButton : Button
{
    private bool _pressCancelled;
    private bool _cancelledRelease;

    protected override Type StyleKeyOverride => typeof(Button);

    // Space and a pointer both click on release. A new command must not inherit an earlier press.
    internal void CancelPress() => _pressCancelled = true;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (IsPressed)
        {
            CancelPress();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
        {
            _pressCancelled = false;
        }

        base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        _cancelledRelease = _pressCancelled;
        try
        {
            base.OnPointerReleased(e);
        }
        finally
        {
            _cancelledRelease = false;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (e.Key is Key.Enter or Key.Space && (this.FindAncestorOfType<CopyableValue>() is not null || this.FindAncestorOfType<FieldRow>() is not null))
        {
            RowKeys.WaitForRelease(this, e.Key);
        }

        if (e.Key == Key.Space && !IsPressed)
        {
            _pressCancelled = false;
        }

        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // Button must still receive the release to end its pressed state.
        _cancelledRelease = e.Key == Key.Space && _pressCancelled;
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
