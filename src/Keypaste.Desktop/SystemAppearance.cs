using Tmds.DBus.Protocol;

namespace Keypaste.Desktop;

/// <summary>Whether a Linux desktop asks for higher contrast, which Avalonia's own reading of the desktop does not report.</summary>
/// <remarks>The settings portal holds it as <c>org.freedesktop.appearance</c>'s <c>contrast</c>: 0 for no preference, 1 for higher contrast.</remarks>
internal static class SystemAppearance
{
    private const string _service = "org.freedesktop.portal.Desktop";
    private const string _path = "/org/freedesktop/portal/desktop";
    private const string _interface = "org.freedesktop.portal.Settings";
    private const string _namespace = "org.freedesktop.appearance";
    private const string _key = "contrast";
    private const uint _higher = 1;

    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(2);

    /// <summary>Tells <paramref name="changed"/> whether the desktop asks for higher contrast, then again each time that changes.</summary>
    /// <param name="address">The session bus, or null where there is none.</param>
    /// <param name="changed">Called with true for higher contrast; never called where there is no bus or portal, which means no preference.</param>
    /// <returns>What stops the following when disposed, or null where nothing could be followed.</returns>
    internal static async Task<IDisposable?> FollowContrastAsync(string? address, Action<bool> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);

        if (address is null)
        {
            return null;
        }

        var connection = new DBusConnection(address);

        try
        {
            await connection.ConnectAsync().ConfigureAwait(false);
            var rule = new MatchRule { Type = MessageType.Signal, Interface = _interface, Member = "SettingChanged", Path = _path, Arg0 = _namespace };
            await connection.AddMatchAsync(
                rule,
                static (Message message, object? _) =>
                {
                    var reader = message.GetBodyReader();
                    var space = reader.ReadString();
                    var key = reader.ReadString();
                    return space == _namespace && key == _key ? ReadUInt32(reader.ReadVariantValue()) : (uint?)null;
                },
                notification =>
                {
                    if (notification.HasValue && notification.Value is { } contrast)
                    {
                        changed(contrast == _higher);
                    }
                },
                emitOnCapturedContext: false).ConfigureAwait(false);
            changed(await ContrastAsync(connection).WaitAsync(_bound).ConfigureAwait(false) == _higher);
            return connection;
        }
        catch (Exception ex) when (ex is DBusExceptionBase or ObjectDisposedException or IOException or TimeoutException or InvalidOperationException or ArgumentException)
        {
            connection.Dispose();
            return null;
        }
    }

    private static Task<uint> ContrastAsync(DBusConnection connection)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(_service, _path, _interface, "Read", "ss");
        writer.WriteString(_namespace);
        writer.WriteString(_key);

        return connection.CallMethodAsync(
            writer.CreateMessage(),
            static (Message message, object? _) =>
            {
                var reader = message.GetBodyReader();
                return ReadUInt32(reader.ReadVariantValue());
            },
            null);
    }

    // Read wraps the value in a variant of its own on portals that predate ReadOne, and some answer with it bare.
    private static uint ReadUInt32(VariantValue value) =>
        value.Type == VariantValueType.Variant ? ReadUInt32(value.GetVariantValue()) : value.GetUInt32();
}
