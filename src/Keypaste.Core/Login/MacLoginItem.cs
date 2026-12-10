namespace Keypaste.Core.Login;

/// <summary>
/// Opens at login on macOS as the app's own login item, <c>SMAppService.mainApp</c>, which macOS keeps by the bundle's identity
/// and so follows the bundle when it moves.
/// </summary>
/// <remarks>
/// An agent an earlier keypaste wrote (<see cref="MacLaunchAgent"/>) is moved over once: registered here first, and its file
/// removed only once that succeeded, so an Open at login that was on is never lost.
/// </remarks>
public sealed class MacLoginItem : ILoginItem
{
    /// <summary>Where the person sees and allows the login item.</summary>
    public const string LoginItemsPlace = "System Settings › General › Login Items";

    private readonly IMacAppService _service;
    private readonly MacLaunchAgent _earlier;
    private readonly string _program;

    /// <summary>Initializes the login item for the running app.</summary>
    /// <param name="service">macOS's login item for the running bundle.</param>
    /// <param name="earlier">The agent an earlier keypaste may have written.</param>
    /// <param name="program">The running app's executable.</param>
    public MacLoginItem(IMacAppService service, MacLaunchAgent earlier, string program)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(earlier);
        ArgumentException.ThrowIfNullOrEmpty(program);

        _service = service;
        _earlier = earlier;
        _program = program;
    }

    /// <inheritdoc/>
    public bool RunsFromTemporaryLocation => _earlier.RunsFromTemporaryLocation;

    /// <inheritdoc/>
    public bool IsEnabled => _service.Status == MacLoginStatus.Enabled;

    /// <inheritdoc/>
    public bool AwaitsApproval => _service.Status == MacLoginStatus.RequiresApproval;

    /// <inheritdoc/>
    public LoginEntry Entry => Registered ? LoginEntry.Keypaste : _earlier.Entry;

    /// <inheritdoc/>
    public string Place => !Registered && _earlier.Entry != LoginEntry.None ? _earlier.Place : LoginItemsPlace;

    private bool Registered => _service.Status is MacLoginStatus.Enabled or MacLoginStatus.RequiresApproval;

    /// <inheritdoc/>
    /// <returns><see langword="false"/> when macOS refused, as it does for an unsigned build, or this copy runs from the disk image or a temporary copy.</returns>
    public bool Enable()
    {
        if (RunsFromTemporaryLocation || !_service.Register())
        {
            return false;
        }

        RemoveEarlier();
        return true;
    }

    /// <inheritdoc/>
    /// <remarks>An earlier agent goes too, but only one keypaste wrote.</remarks>
    public bool Disable()
    {
        var unregistered = !Registered || _service.Unregister();

        return RemoveEarlier() && unregistered;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Moves an earlier keypaste's agent over once. One naming another copy that still exists is that copy's to move, and one
    /// launchd holds off is removed without registering, so what the person turned off stays off.
    /// </remarks>
    public bool KeepCurrent()
    {
        if (RunsFromTemporaryLocation
            || _earlier.WrittenProgram is not { } named
            || (!string.Equals(named, _program, StringComparison.Ordinal) && File.Exists(named)))
        {
            return false;
        }

        if (!_earlier.TurnedOff && !_service.Register())
        {
            return false;
        }

        return _earlier.Disable();
    }

    private bool RemoveEarlier() => _earlier.Entry != LoginEntry.Keypaste || _earlier.Disable();
}
