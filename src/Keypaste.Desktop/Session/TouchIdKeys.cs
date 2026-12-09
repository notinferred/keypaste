using System.Globalization;
using System.Runtime.Versioning;
using Keypaste.Core.Removal;

namespace Keypaste.Desktop.Session;

/// <summary>What <see cref="TouchIdKeys"/> asks of the keychain, so a test answers in its place.</summary>
internal interface ITouchIdKeychain
{
    /// <summary>The services this app's items are under.</summary>
    /// <param name="services">Each service once.</param>
    /// <returns>The keychain's status.</returns>
    int ListServices(out IReadOnlyList<string> services);

    /// <summary>Deletes every item under <paramref name="service"/>.</summary>
    /// <returns>The keychain's status.</returns>
    int DeleteService(string service);
}

/// <summary>
/// Touch ID's keys under every keypaste home, as Help › Uninstall keypaste…, and <c>keypaste uninstall</c> through the app, find and delete them: only items whose service
/// is a home's <see cref="TouchId.ServicePrefix"/> one, so anything else the app keeps in the keychain stays.
/// </summary>
/// <param name="keychain">The keychain.</param>
/// <param name="unexpected">Keeps a report of a failure to reach the system, at <see cref="CrashReporting.TouchIdSite"/>.</param>
/// <param name="unadmittedHoldsNone">Whether a keychain that refuses this program's entitlement reads as holding no key, as for the app's own window, or as one keypaste could not check, as for <c>keypaste uninstall</c> asking through the app.</param>
[SupportedOSPlatform("macos")]
internal sealed class TouchIdKeys(ITouchIdKeychain keychain, Action<Exception, string>? unexpected = null, bool unadmittedHoldsNone = true) : ITouchIdKeys
{
    /// <summary>Touch ID's keys in this Mac's keychain.</summary>
    /// <param name="unexpected">Keeps a report of a failure to reach the system.</param>
    /// <param name="unadmittedHoldsNone">Whether a keychain that refuses this program's entitlement reads as holding no key.</param>
    internal static TouchIdKeys ForThisMac(Action<Exception, string>? unexpected, bool unadmittedHoldsNone = true) => new(new SystemKeychain(), unexpected, unadmittedHoldsNone);

    public bool Any(out string? reason)
    {
        var status = Services(out var services);
        reason = Unread(status);
        return reason is null && services.Count > 0;
    }

    public string? DeleteAll()
    {
        var status = Services(out var services);

        if (Unread(status) is { } reason)
        {
            return reason;
        }

        var left = services.Select(service => Call(() => keychain.DeleteService(service))).Where(deleted => deleted is not (TouchId.Succeeded or TouchId.ItemNotFound)).ToList();

        return left.Count == 0 ? null : Refused(left[0]);
    }

    // A refused entitlement means this run made no key, though the same app opened another way may have, so keypaste uninstall hears it as unchecked.
    private string? Unread(int status) => status switch
    {
        TouchId.Succeeded or TouchId.ItemNotFound => null,
        TouchId.MissingEntitlement when unadmittedHoldsNone => null,
        TouchId.MissingEntitlement => string.Create(CultureInfo.InvariantCulture, $"the keychain did not admit this copy of keypaste-app, status {status}"),
        _ => Refused(status),
    };

    private static string Refused(int status) => string.Create(CultureInfo.InvariantCulture, $"the keychain refused, status {status}");

    private int Services(out IReadOnlyList<string> services)
    {
        IReadOnlyList<string> listed = [];
        var status = Call(() => keychain.ListServices(out listed));
        services = status == TouchId.Succeeded ? [.. listed.Where(service => service.StartsWith(TouchId.ServicePrefix, StringComparison.Ordinal))] : [];
        return status;
    }

    // Any failure to reach the system's frameworks is a keychain that is not there.
    private int Call(Func<int> call)
    {
        try
        {
            return call();
        }
        catch (Exception ex)
        {
            unexpected?.Invoke(ex, CrashReporting.TouchIdSite);
            return TouchId.NotAvailable;
        }
    }

    private sealed class SystemKeychain : ITouchIdKeychain
    {
        public int ListServices(out IReadOnlyList<string> services) => TouchId.ListServices(out services);

        public int DeleteService(string service) => TouchId.DeleteService(service);
    }
}
