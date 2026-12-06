using System.Diagnostics.Tracing;
using System.Globalization;

namespace Keypaste.AppDriver;

/// <summary>
/// Records every outbound connection, name lookup and HTTP request this process starts, from .NET's own events, one line
/// each in the file <c>KEYPASTE_DRIVER_NETWORK_LOG</c> names, so <c>LocalUseTests</c> sees what the app sends even where it
/// bypasses a proxy.
/// </summary>
/// <remarks>
/// <para>
/// Lines are <c>connect &lt;address&gt;</c>, <c>resolve &lt;host&gt;</c> and <c>request &lt;scheme&gt;://&lt;host&gt;:&lt;port&gt;&lt;path&gt;</c>,
/// written as each starts, before anything is sent. A connection to a Unix domain socket, the local IPC keypaste's processes
/// speak on macOS and Linux, is left out, since it never leaves the computer.
/// </para>
/// <para>
/// With <c>KEYPASTE_DRIVER_NETWORK_PROBE</c> set, the watch then sends one GET to that address over .NET's default proxy, so
/// the test sees the watch record a request it knows was made before trusting the silence that follows.
/// </para>
/// </remarks>
internal sealed class NetworkWatch : EventListener
{
    private const string _logVariable = "KEYPASTE_DRIVER_NETWORK_LOG";
    private const string _probeVariable = "KEYPASTE_DRIVER_NETWORK_PROBE";

    // Read from OnEventSourceCreated, which the base constructor calls before this one runs.
    private static readonly string? _log = Environment.GetEnvironmentVariable(_logVariable) is { Length: > 0 } log ? log : null;
    private static readonly Lock _writing = new();

    private static NetworkWatch? _running;

    private NetworkWatch()
    {
    }

    /// <summary>Starts the watch for the rest of the process when <c>KEYPASTE_DRIVER_NETWORK_LOG</c> is set, then sends the probe.</summary>
    internal static void StartFromEnvironment()
    {
        if (_log is null)
        {
            return;
        }

        Write("watching");
        _running = new NetworkWatch();

        if (Environment.GetEnvironmentVariable(_probeVariable) is { Length: > 0 } probe)
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            try
            {
                using var answer = client.GetAsync(new Uri(probe)).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // The test's listener answers the probe with an error or not at all; that it arrived is what counts.
            }

            Write("probed");
        }
    }

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (_log is not null && eventSource.Name is "System.Net.Sockets" or "System.Net.NameResolution" or "System.Net.Http")
        {
            EnableEvents(eventSource, EventLevel.Informational);
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        var line = (eventData.EventSource.Name, eventData.EventName) switch
        {
            ("System.Net.Sockets", "ConnectStart") when Payload(eventData, 0) is { } address && !address.StartsWith("Unix", StringComparison.Ordinal) =>
                $"connect {address}",
            ("System.Net.NameResolution", "ResolutionStart") => $"resolve {Payload(eventData, 0)}",
            ("System.Net.Http", "RequestStart") => string.Create(
                CultureInfo.InvariantCulture,
                $"request {Payload(eventData, 0)}://{Payload(eventData, 1)}:{Payload(eventData, 2)}{Payload(eventData, 3)}"),
            _ => null,
        };

        if (line is not null)
        {
            Write(line);
        }
    }

    private static string? Payload(EventWrittenEventArgs eventData, int index) =>
        eventData.Payload is { } payload && payload.Count > index ? Convert.ToString(payload[index], CultureInfo.InvariantCulture) : null;

    private static void Write(string line)
    {
        lock (_writing)
        {
            File.AppendAllText(_log!, line + "\n");
        }
    }
}
