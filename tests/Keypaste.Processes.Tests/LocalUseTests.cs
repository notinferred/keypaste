using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>
/// Local use sends nothing unasked (THREATS T-9, docs/network.md): with Check for updates automatically and Send crash reports
/// off, no keypaste account and no item with a website, the app, the CLI and the bridge on a vault file make no request until the person asks for one.
/// </summary>
/// <remarks>
/// <para>
/// Every process gets <c>HTTP_PROXY</c>, <c>HTTPS_PROXY</c> and <c>ALL_PROXY</c> naming a loopback listener of the test's own, so an
/// HTTP request any of them makes over .NET's client reaches it instead of the internet; the app's process, which the driver
/// runs, also records every connection, name lookup and HTTP request .NET starts in it (the driver's <c>NetworkWatch</c>), so
/// one that bypasses the proxy is seen there.
/// </para>
/// <para>
/// The app runs with Core's own updater and the icon library, which it otherwise lacks outside the shipped program, and with a crash report waiting for the listener
/// as its crash endpoint, so both switches have something real to stop. Neither watch may pass by seeing nothing: the app's
/// record must hold its probe's lookup, the app's Check now, pressed last, must reach the listener and the record, and
/// <see cref="The_watch_sees_a_request_the_CLI_makes"/> has the built <c>keypaste</c> ask for a share link the same way.
/// </para>
/// </remarks>
[Trait("Level", "Process")]
public sealed class LocalUseTests
{
    private const string _entry = "local-check";
    private const string _secret = "local-check-value-5d2e81";
    private const string _probe = "keypaste-probe.invalid";

    [Fact]
    public void With_every_online_switch_off_the_app_the_CLI_and_the_bridge_send_nothing_until_asked()
    {
        using var trap = new Trap();
        using var workspace = new Workspace();
        foreach (var (name, value) in trap.Proxies)
        {
            workspace.Also[name] = value;
        }

        File.WriteAllText(Path.Combine(workspace.Home, "app.toml"), "[[settings]]\nsend_crash_reports = 0\n\n[[updates]]\ncheck_automatically = 0\n");
        var outbox = Path.Combine(workspace.Home, "crash-reports");
        Directory.CreateDirectory(outbox);
        File.WriteAllText(Path.Combine(outbox, "waiting.json"), """{"kind":"crash"}""");

        // The CLI alone, opening the vault itself.
        workspace.Add(_entry, _secret);
        Assert.Contains(_secret, Keypaste(workspace, [0], "get", _entry, "--reveal", "--vault", workspace.Vault), StringComparison.Ordinal);
        Assert.Contains(_entry, Keypaste(workspace, [0], "ls", "--vault", workspace.Vault), StringComparison.Ordinal);
        Keypaste(workspace, [0], "generate");

        // The app, through its own start, holding the vault, and the CLI and the bridge asking it.
        workspace.ConnectHere(workspace.Vault);
        var log = Path.Combine(workspace.Home, "network.log");
        var environment = workspace.Environment;
        environment["KEYPASTE_DRIVER_PASSWORD"] = Workspace.Master;
        environment["KEYPASTE_DRIVER_NETWORK_LOG"] = log;
        environment["KEYPASTE_DRIVER_NETWORK_PROBE"] = _probe;
        environment["KEYPASTE_CRASH_URL"] = trap.Address;
        using var app = RunningProcess.Start(Built.AppDriver, environment, "launch", "--online");
        app.WaitForOutput("^running as process");
        app.WaitForOutput("^screen unlock");
        app.Send("online");
        Assert.Equal("online crash-sender=stopped update-schedule=off updater=yes", app.WaitForOutput("^online "));
        Eventually.Holds(() => !Directory.Exists(outbox), RunningProcess.Wait, "switched off, the start kept the waiting report");

        app.Send($"unlock {workspace.Vault}");
        app.WaitForOutput("^screen shell");
        app.Send($"copy {_entry}");
        app.WaitForOutput("^clipboard set");

        using (var bridge = McpBridge.Start(workspace))
        {
            Assert.False(McpBridge.IsError(bridge.Call("find")));
            Assert.Equal(0, bridge.Close());
        }

        Keypaste(workspace, [0, 7], "doctor", "--vault", workspace.Vault);
        Keypaste(workspace, [0], "log");

        Assert.Empty(trap.Settled());
        Assert.Equal(["watching", $"resolve {_probe}", "probed"], File.ReadAllLines(log));

        // Asked, the app's update check reaches the listener through the proxy and its own record names it.
        app.Send("check now");
        app.WaitForOutput("^checked");
        Assert.Contains(trap.Settled(), line => line.StartsWith("CONNECT dl.keypaste.com:443 ", StringComparison.Ordinal));
        var asked = File.ReadAllLines(log)[3..];
        Assert.Contains("request https://dl.keypaste.com:443/latest.json", asked);
        var unexpected = asked.Where(line => !line.StartsWith("request https://dl.keypaste.com:443/", StringComparison.Ordinal) && !trap.IsConnectionTo(line)).ToList();
        Assert.True(unexpected.Count == 0, $"Check now reached more than the update feed:\n{string.Join('\n', unexpected)}");

        app.Send("lock");
        app.WaitForOutput("^screen unlock", 2);
        app.CloseInput();
        app.WaitForOutput("^shut down with exit code 0");
    }

    /// <summary>Offline mode alone, every other setting at its default, holds what would go by itself and what is asked for.</summary>
    [Fact]
    public void In_offline_mode_the_app_and_the_CLI_send_nothing_even_when_asked()
    {
        using var trap = new Trap();
        using var workspace = new Workspace();
        foreach (var (name, value) in trap.Proxies)
        {
            workspace.Also[name] = value;
        }

        File.WriteAllText(Path.Combine(workspace.Home, "app.toml"), "[[internet]]\noffline_mode = 1\n");
        workspace.AddLogin(_entry, _secret, "sam", "https://github.com/login");

        var log = Path.Combine(workspace.Home, "network.log");
        var environment = workspace.Environment;
        environment["KEYPASTE_DRIVER_PASSWORD"] = Workspace.Master;
        environment["KEYPASTE_DRIVER_NETWORK_LOG"] = log;
        environment["KEYPASTE_DRIVER_NETWORK_PROBE"] = _probe;
        environment["KEYPASTE_CRASH_URL"] = trap.Address;
        using var app = RunningProcess.Start(Built.AppDriver, environment, "launch", "--online");
        app.WaitForOutput("^running as process");
        app.WaitForOutput("^screen unlock");
        app.Send("online");
        Assert.Equal("online crash-sender=stopped update-schedule=off updater=yes", app.WaitForOutput("^online "));

        app.Send($"unlock {workspace.Vault}");
        app.WaitForOutput("^screen shell");
        app.Send("check now");
        app.WaitForOutput("^checked");
        Keypaste(workspace, [8], "update");
        Keypaste(workspace, [8], "share", "open", "https://share.keypaste.com/#AAAAAAAAAAAAAAAAAAAAAA.AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA", "--reveal", "--yes");

        Assert.Empty(trap.Settled());
        Assert.Equal(["watching", $"resolve {_probe}", "probed"], File.ReadAllLines(log));

        app.CloseInput();
        app.WaitForOutput("^shut down with exit code 0");
    }

    /// <summary>An item's website is asked for by its registered name alone, once, and only by the app; the CLI and the bridge ask for none.</summary>
    [Fact]
    public void An_items_website_sends_one_request_that_names_the_site_and_nothing_else()
    {
        using var trap = new Trap();
        using var workspace = new Workspace();
        foreach (var (name, value) in trap.Proxies)
        {
            workspace.Also[name] = value;
        }

        File.WriteAllText(Path.Combine(workspace.Home, "app.toml"), "[[settings]]\nsend_crash_reports = 0\n\n[[updates]]\ncheck_automatically = 0\n");
        workspace.AddLogin(_entry, _secret, "sam", "https://gist.github.com:8443/private-path?token=local");
        Keypaste(workspace, [0], "get", _entry, "--reveal", "--vault", workspace.Vault);

        workspace.ConnectHere(workspace.Vault);
        var log = Path.Combine(workspace.Home, "network.log");
        var environment = workspace.Environment;
        environment["KEYPASTE_DRIVER_PASSWORD"] = Workspace.Master;
        environment["KEYPASTE_DRIVER_NETWORK_LOG"] = log;
        environment["KEYPASTE_DRIVER_NETWORK_PROBE"] = _probe;
        using var app = RunningProcess.Start(Built.AppDriver, environment, "launch", "--online");
        app.WaitForOutput("^running as process");
        app.WaitForOutput("^screen unlock");
        Assert.Empty(trap.Settled());

        app.Send($"unlock {workspace.Vault}");
        app.WaitForOutput("^screen shell");
        app.Send($"copy {_entry}");
        app.WaitForOutput("^clipboard set");
        trap.WaitForConnection("the item's website was never asked for");

        using (var bridge = McpBridge.Start(workspace))
        {
            Assert.False(McpBridge.IsError(bridge.Call("find")));
            Assert.Equal(0, bridge.Close());
        }

        Assert.Equal(["CONNECT icons.notinferred.com:443 HTTP/1.1"], trap.Settled());
        Assert.Equal("request https://icons.notinferred.com:443/v1/github.com", Assert.Single(File.ReadAllLines(log)[3..], line => !trap.IsConnectionTo(line)));

        app.CloseInput();
        app.WaitForOutput("^shut down with exit code 0");
    }

    [Fact]
    public void The_watch_sees_a_request_the_CLI_makes()
    {
        using var trap = new Trap();
        using var workspace = new Workspace();
        foreach (var (name, value) in trap.Proxies)
        {
            workspace.Also[name] = value;
        }

        Keypaste(workspace, [2], "share", "open", "https://share.keypaste.com/#AAAAAAAAAAAAAAAAAAAAAA.AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA", "--reveal", "--yes");

        Assert.Contains(trap.Settled(), line => line.StartsWith("CONNECT api.keypaste.com:443 ", StringComparison.Ordinal));
    }

    [Fact]
    public void Asked_keypaste_update_reaches_the_update_feed_and_nothing_else()
    {
        using var trap = new Trap();
        using var workspace = new Workspace();
        foreach (var (name, value) in trap.Proxies)
        {
            workspace.Also[name] = value;
        }

        // The listener answers 502, so the feed is unreachable and the command says so with exit 2.
        Keypaste(workspace, [2], "update");

        var settled = trap.Settled();
        Assert.NotEmpty(settled);
        Assert.All(settled, line => Assert.StartsWith("CONNECT dl.keypaste.com:443 ", line, StringComparison.Ordinal));
    }

    /// <summary>Runs the built keypaste with the master password as its one line of input, and returns its standard output.</summary>
    private static string Keypaste(Workspace workspace, int[] exits, params string[] arguments)
    {
        using var run = RunningProcess.Start(Built.Keypaste, workspace.Environment, arguments);
        run.Send(Workspace.Master);
        run.CloseInput();
        var exit = run.WaitForExit();
        Assert.True(exits.Contains(exit), $"keypaste {string.Join(' ', arguments)} exited {exit}:\n{string.Join('\n', run.Error)}");
        return string.Join('\n', run.Output);
    }

    /// <summary>The loopback listener the proxy variables name: it keeps the first line each connection sends and answers 502.</summary>
    private sealed class Trap : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentQueue<string> _seen = new();
        private readonly Task _accepting;
        private int _accepted;

        internal Trap()
        {
            _listener.Start();
            _accepting = Task.Run(AcceptAsync);
        }

        private int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        /// <summary>The listener as an http origin, which the proxy variables and a crash endpoint name.</summary>
        internal string Address => $"http://127.0.0.1:{Port}";

        internal IEnumerable<(string Name, string Value)> Proxies
        {
            get
            {
                foreach (var name in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" })
                {
                    yield return (name, Address);
                }

                yield return ("NO_PROXY", string.Empty);
                yield return ("no_proxy", string.Empty);
            }
        }

        /// <summary>Whether a recorded line is a connection to this listener, as .NET writes its socket address: the port's two bytes, then an IPv4 address, or an IPv6 one after four bytes of flow label.</summary>
        internal bool IsConnectionTo(string line)
        {
            var match = Regex.Match(line, @"^connect InterNetwork(V6)?:[0-9]+:\{([0-9,]+)\}$");
            if (!match.Success)
            {
                return false;
            }

            var bytes = match.Groups[2].Value.Split(',').Select(value => byte.Parse(value, CultureInfo.InvariantCulture)).ToArray();
            var (start, length) = match.Groups[1].Success ? (6, 16) : (2, 4);
            if (bytes.Length < start + length)
            {
                return false;
            }

            var address = new IPAddress(bytes.AsSpan(start, length));
            return (bytes[0] << 8 | bytes[1]) == Port && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
        }

        /// <summary>Waits until a connection has been accepted and read; a request is in the app's record before its connection is here.</summary>
        internal void WaitForConnection(string never) => Eventually.Holds(() => !_seen.IsEmpty, RunningProcess.Wait, never);

        /// <summary>The first line of every connection made so far, once each has been read.</summary>
        internal IReadOnlyList<string> Settled()
        {
            Eventually.Holds(() => _seen.Count >= Volatile.Read(ref _accepted), RunningProcess.Wait, "a connection to the proxy was never read");

            return [.. _seen];
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            try
            {
                _accepting.Wait(RunningProcess.Wait);
            }
            catch (AggregateException)
            {
                // The accept loop ends by the listener's stop.
            }

            _stop.Dispose();
        }

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    return;
                }

                Interlocked.Increment(ref _accepted);
                _ = Task.Run(() => AnswerAsync(client));
            }
        }

        private async Task AnswerAsync(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var line = new StringBuilder();
                using var time = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var buffer = new byte[1];
                try
                {
                    while (line.Length < 4096 && await stream.ReadAsync(buffer, time.Token).ConfigureAwait(false) == 1 && buffer[0] != '\n')
                    {
                        line.Append((char)buffer[0]);
                    }

                    await stream.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), time.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
                {
                    // What was read is the record; the client's own failure is no concern here.
                }

                _seen.Enqueue(line.Length > 0 ? line.ToString().TrimEnd('\r') : "(connected, sent nothing)");
            }
        }
    }
}
