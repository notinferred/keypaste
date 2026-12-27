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
    public bool IsEnabled => _service.Status == MacLoginStatus.Enabled || _earlier.IsEnabled;

    /// <inheritdoc/>
    public bool AwaitsApproval => _service.Status == MacLoginStatus.RequiresApproval;

    /// <inheritdoc/>
    public LoginEntry Entry => Registered ? LoginEntry.Keypaste : _earlier.Entry;

    /// <inheritdoc/>
    public string Place => !Registered && _earlier.Entry != LoginEntry.None ? _earlier.Place : LoginItemsPlace;

    private bool Registered => _service.Status is MacLoginStatus.Enabled or MacLoginStatus.RequiresApproval;

    /// <inheritdoc/>
    public LoginChange AddByDefault()
    {
        if (RunsFromTemporaryLocation)
        {
            return LoginChange.Unchanged;
        }

        if (_earlier.Entry != LoginEntry.None)
        {
            MoveEarlier(out var refused);
            return refused ? LoginChange.Refused : LoginChange.Unchanged;
        }

        var status = _service.Status;
        if (status is MacLoginStatus.Enabled or MacLoginStatus.RequiresApproval || _earlier.TurnedOff != false)
        {
            return LoginChange.Unchanged;
        }

        return Unregistered(status) && _service.Register() ? LoginChange.Added : LoginChange.Refused;
    }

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
    public bool KeepCurrent() => MoveEarlier(out _);

    private bool MoveEarlier(out bool refused)
    {
        refused = false;
        if (RunsFromTemporaryLocation
            || _earlier.WrittenProgram is not { } named
            || (!string.Equals(named, _program, StringComparison.Ordinal) && !LoginItems.Absent(named)))
        {
            return false;
        }

        if (_earlier.TurnedOff is not { } disabled)
        {
            return false;
        }

        if (!disabled)
        {
            var status = _service.Status;
            if (status is not (MacLoginStatus.Enabled or MacLoginStatus.RequiresApproval)
                && (!Unregistered(status) || !_service.Register()))
            {
                refused = true;
                return false;
            }
        }

        return _earlier.Disable();
    }

    // macOS answers NotFound, not NotRegistered, for an app that has never been registered.
    private static bool Unregistered(MacLoginStatus status) => status is MacLoginStatus.NotRegistered or MacLoginStatus.NotFound;

    private bool RemoveEarlier() => _earlier.Entry != LoginEntry.Keypaste || _earlier.Disable();
}
