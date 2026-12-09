#if WINDOWS
using Windows.Security.Credentials;
#endif
using Keypaste.Core.Removal;

namespace Keypaste.Desktop.Session;

/// <summary>keypaste's Windows Hello key on this machine.</summary>
internal static class WindowsHelloKeys
{
    /// <summary>The key in the app's Windows build on Windows 10 2004 or later, where <see cref="MachineQuickUnlock"/> makes it, and null elsewhere.</summary>
    /// <returns>The key, or null.</returns>
    internal static IWindowsHelloKey? ForThisProcess()
    {
#if WINDOWS
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            return new WindowsHelloKey();
        }
#endif
        return null;
    }
}

#if WINDOWS
/// <summary>
/// keypaste's one Windows Hello key, named <see cref="WindowsHello.KeyName"/>, asked after and deleted through WinRT's
/// <c>KeyCredentialManager</c>, neither of which shows Windows Hello's prompt.
/// </summary>
internal sealed class WindowsHelloKey : IWindowsHelloKey
{
    /// <inheritdoc/>
    public WindowsHelloKeyReading Read()
    {
        try
        {
            // Without Windows Hello set up no key of keypaste's can be used, and a hosted runner, which has none, has nothing to remove.
            if (!KeyCredentialManager.IsSupportedAsync().AsTask().GetAwaiter().GetResult())
            {
                return new(WindowsHelloKeyPresence.Absent);
            }

            return Reading(KeyCredentialManager.OpenAsync(WindowsHello.KeyName).AsTask().GetAwaiter().GetResult().Status);
        }
        catch (Exception ex)
        {
            return new(WindowsHelloKeyPresence.Unknown, $"Windows Hello did not answer: {ex.Message}");
        }
    }

    /// <inheritdoc/>
    public string? Delete()
    {
        if (Read().Presence == WindowsHelloKeyPresence.Absent)
        {
            return null;
        }

        try
        {
            KeyCredentialManager.DeleteAsync(WindowsHello.KeyName).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            return $"Windows Hello did not delete it: {ex.Message}";
        }

        return Read().Presence == WindowsHelloKeyPresence.Absent ? null : "Windows Hello still holds it";
    }

    /// <summary>What opening the key answered, as whether it is there.</summary>
    /// <param name="status">The status <c>OpenAsync</c> gave.</param>
    /// <returns>Present on success, absent when Windows found none, and otherwise unknown with the status.</returns>
    internal static WindowsHelloKeyReading Reading(KeyCredentialStatus status) => status switch
    {
        KeyCredentialStatus.Success => new(WindowsHelloKeyPresence.Present),
        KeyCredentialStatus.NotFound => new(WindowsHelloKeyPresence.Absent),
        _ => new(WindowsHelloKeyPresence.Unknown, $"Windows Hello answered {status}"),
    };
}
#endif
