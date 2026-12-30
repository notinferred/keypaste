using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Generator;

/// <summary>The app's one generator window, for whatever asked last: every place that needs a new value opens it here and says where the value goes.</summary>
/// <param name="preferences">Remembers the person's last settings on this device, or null to remember none.</param>
/// <param name="clock">What times the pause after a request takes another's place.</param>
internal sealed partial class Generators(DesktopPreferences? preferences = null, TimeProvider? clock = null) : ObservableObject
{
    /// <summary>How long Apply waits after a request takes another's place, so a press meant for the first never fills the second.</summary>
    internal static readonly TimeSpan Settles = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private long? _tookPlaceAt;

    internal DesktopPreferences? Preferences => preferences;

    /// <summary>What the window shows, or null while it is closed.</summary>
    [ObservableProperty]
    internal partial GeneratorWindowViewModel? Shown { get; private set; }

    /// <summary>The name of the vault a session keeps its values in while several are open, else null.</summary>
    internal Func<AppVaultSession, string?> VaultName { get; init; } = _ => null;

    /// <summary>Brings the app's own window forward, for what the generator opens in it.</summary>
    internal Action? ShowApp { get; init; }

    /// <summary>Asks the open window to come forward as it is.</summary>
    internal event Action? CameForward;

    /// <summary>Whether Apply still waits because another request had the window a moment ago.</summary>
    internal bool IsSettling => _tookPlaceAt is { } at && _clock.GetElapsedTime(at) < Settles;

    internal void Open(GeneratorWindowViewModel opened)
    {
        var previous = Shown;
        _tookPlaceAt = previous is null ? null : _clock.GetTimestamp();
        Shown = opened;
        previous?.Dispose();
    }

    /// <summary>Brings the window forward unchanged where it is already open for this field, or for null where it is open with no place to fill.</summary>
    /// <returns>Whether it was.</returns>
    internal bool IsOpenFor(SecretField? target)
    {
        if (Shown is not { } shown || !(target is null ? shown.IsAlone : ReferenceEquals(shown.Target, target)))
        {
            return false;
        }

        CameForward?.Invoke();
        return true;
    }

    /// <summary>Closes the window if it still shows <paramref name="opened"/>, and forgets the value either way.</summary>
    internal void Close(GeneratorWindowViewModel? opened)
    {
        if (opened is not null && ReferenceEquals(Shown, opened))
        {
            Shown = null;
        }

        opened?.Dispose();
    }

    internal void Close() => Close(Shown);
}
