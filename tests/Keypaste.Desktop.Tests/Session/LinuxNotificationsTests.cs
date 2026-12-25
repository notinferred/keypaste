using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Notifications;
using Tmds.DBus.Protocol;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// keypaste's notifications over a real message bus, a private <c>dbus-daemon</c> with a stand-in for the desktop's
/// notification server on it, reading what actually crosses the bus.
/// </summary>
[Trait("Level", "Process")]
public sealed class LinuxNotificationsTests
{
    private const string _service = "org.freedesktop.Notifications";
    private const string _path = "/org/freedesktop/Notifications";

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_address_nothing_listens_on_posts_nothing()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no Unix socket path to name.");

        using var notifications = new LinuxNotifications("unix:path=/nonexistent/keypaste-q14-bus");

        Assert.Null(await notifications.PostAsync(SystemNotice.BrowserTaken, () => { }).WaitAsync(_wait, Token));
    }

    [Fact]
    public async Task A_bus_with_no_notification_server_posts_nothing()
    {
        using var bus = PrivateBus.Start();
        using var notifications = new LinuxNotifications(bus.Address);

        Assert.Null(await notifications.PostAsync(SystemNotice.BrowserTaken, () => { }).WaitAsync(_wait, Token));
    }

    [Fact]
    public async Task A_server_that_shows_no_actions_posts_nothing()
    {
        using var bus = PrivateBus.Start();
        using var server = await FakeServer.StartAsync(bus.Address, ["body"]);
        using var notifications = new LinuxNotifications(bus.Address);

        Assert.Null(await notifications.PostAsync(SystemNotice.BrowserTaken, () => { }).WaitAsync(_wait, Token));
        Assert.Empty(server.Notified);
    }

    [Fact]
    public async Task What_crosses_the_bus_is_the_fixed_words_and_a_press_of_that_notice_alone_reaches_keypaste()
    {
        using var bus = PrivateBus.Start();
        using var server = await FakeServer.StartAsync(bus.Address, ["actions", "body"]);
        using var notifications = new LinuxNotifications(bus.Address);
        using var pressed = new SemaphoreSlim(0);

        var posted = await notifications.PostAsync(SystemNotice.RequestWaiting, () => pressed.Release()).WaitAsync(_wait, Token);

        Assert.NotNull(posted);
        var notified = Assert.Single(server.Notified);
        Assert.Equal("keypaste", notified.App);
        Assert.Equal(string.Empty, notified.Icon);
        Assert.Equal(SystemNotice.RequestWaiting.Title, notified.Title);
        Assert.Equal(SystemNotice.RequestWaiting.Body, notified.Body);
        Assert.Equal(["default", SystemNotice.RequestWaiting.Action, "press", SystemNotice.RequestWaiting.Action], notified.Actions);
        Assert.Equal(2, notified.Urgency);
        Assert.Equal(ApprovalLimits.Default.Window.TotalMilliseconds, notified.Expiry);

        // The bus delivers presses in order, so once a press of this second notice arrives every press sent before it has been heard.
        using var laterPressed = new SemaphoreSlim(0);
        var later = await notifications.PostAsync(SystemNotice.BrowserTaken, () => laterPressed.Release()).WaitAsync(_wait, Token);
        Assert.NotNull(later);
        var laterId = server.Notified[^1].Id;

        server.Invoke(laterId + 1);
        server.Invoke(laterId);
        Assert.True(await laterPressed.WaitAsync(_wait, Token), "a press of the second notice never reached keypaste");
        Assert.Equal(0, pressed.CurrentCount);

        server.Invoke(notified.Id);
        Assert.True(await pressed.WaitAsync(_wait, Token), "a press of the notice never reached keypaste");

        server.Invoke(notified.Id, "press");
        Assert.True(await pressed.WaitAsync(_wait, Token), "a press of its button never reached keypaste");

        posted.Remove();
        await Until(() => server.Closed.Contains(notified.Id));

        server.Invoke(notified.Id);
        server.Invoke(laterId);
        Assert.True(await laterPressed.WaitAsync(_wait, Token), "a press of the second notice never reached keypaste");
        Assert.Equal(0, pressed.CurrentCount);
        later.Remove();
    }

    [Fact]
    public async Task A_notice_that_comes_with_no_prompt_is_ordinary_where_a_request_is_urgent()
    {
        using var bus = PrivateBus.Start();
        using var server = await FakeServer.StartAsync(bus.Address, ["actions"]);
        using var notifications = new LinuxNotifications(bus.Address);

        Assert.NotNull(await notifications.PostAsync(SystemNotice.BrowserTaken, () => { }).WaitAsync(_wait, Token));

        var notified = Assert.Single(server.Notified);
        Assert.Equal(1, notified.Urgency);
        Assert.Equal(-1, notified.Expiry);
        Assert.Equal(["default", "Open Settings", "press", "Open Settings"], notified.Actions);
    }

    /// <summary>A drop fails the post that waits for an answer before the watcher is told, so a post made right then must not take the same connection.</summary>
    [Fact]
    public async Task A_post_made_as_the_drop_fails_another_connects_again()
    {
        var socket = Path.Combine(Path.GetTempPath(), $"kp-bus-{Guid.NewGuid():N}");
        var bus = PrivateBus.Start(socket);
        var server = await FakeServer.StartAsync(bus.Address, ["actions"]);
        using var handling = new SemaphoreSlim(0);
        using var done = new ManualResetEventSlim();
        // Outside the try, so the press is let go before this is disposed, which waits for it.
        using var notifications = new LinuxNotifications($"unix:path={socket}");

        try
        {
            Assert.NotNull(await notifications.PostAsync(SystemNotice.BrowserTaken, () =>
            {
                handling.Release();
                done.Wait(Token);
            }).WaitAsync(_wait, Token));
            server.Invoke(server.Notified[^1].Id);
            Assert.True(await handling.WaitAsync(_wait, Token), "the press never reached keypaste");

            server.Dispose();
            bus.Dispose();
            bus = PrivateBus.Start(socket);
            server = await FakeServer.StartAsync(bus.Address, ["actions"]);

            // The press holds the thread that reads the bus, so the first post still waits as the second is made to follow it on that thread.
            var first = notifications.PostAsync(SystemNotice.BrowserTaken, () => { });
            var second = first.ContinueWith(
                _ => notifications.PostAsync(SystemNotice.BrowserTaken, () => { }),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default).Unwrap();
            Assert.False(first.IsCompleted);
            done.Set();

            Assert.Null(await first.WaitAsync(_wait, Token));
            Assert.NotNull(await second.WaitAsync(_wait, Token));
            Assert.Single(server.Notified);
        }
        finally
        {
            done.Set();
            server.Dispose();
            bus.Dispose();
            File.Delete(socket);
        }
    }

    /// <summary>A session bus that drops takes one post with it at most: the next connects to the one that came back, and its press is heard.</summary>
    [Fact]
    public async Task A_bus_that_came_back_takes_the_next_notice_and_its_press()
    {
        var socket = Path.Combine(Path.GetTempPath(), $"kp-bus-{Guid.NewGuid():N}");
        var bus = PrivateBus.Start(socket);
        var server = await FakeServer.StartAsync(bus.Address, ["actions"]);

        try
        {
            using var notifications = new LinuxNotifications($"unix:path={socket}");
            using var pressed = new SemaphoreSlim(0);
            Assert.NotNull(await notifications.PostAsync(SystemNotice.BrowserTaken, () => { }).WaitAsync(_wait, Token));

            server.Dispose();
            bus.Dispose();
            bus = PrivateBus.Start(socket);
            server = await FakeServer.StartAsync(bus.Address, ["actions"]);

            if (await notifications.PostAsync(SystemNotice.BrowserTaken, () => pressed.Release()).WaitAsync(_wait, Token) is null)
            {
                Assert.NotNull(await notifications.PostAsync(SystemNotice.BrowserTaken, () => pressed.Release()).WaitAsync(_wait, Token));
            }

            server.Invoke(server.Notified[^1].Id);
            Assert.True(await pressed.WaitAsync(_wait, Token), "a press on the bus that came back never reached keypaste");
        }
        finally
        {
            server.Dispose();
            bus.Dispose();
            File.Delete(socket);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GNOMEs_overlay_setting_says_whether_scroll_bars_hide(bool overlay)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux reads the portal for this.");
        using var bus = PrivateBus.Start();
        using var portal = await FakePortal.StartAsync(bus.Address, overlay);

        Assert.Equal(overlay, await SystemScrollBars.AutoHideAsync(bus.Address).WaitAsync(_wait, Token));
    }

    private static Task Until(Func<bool> condition) =>
        Eventually.HoldsAsync(condition, _wait, "the bus never reached that state");

    /// <summary>What a desktop's settings portal answers, each value in the variant within a variant its Read has always given.</summary>
    private sealed class FakePortal : IDisposable, IPathMethodHandler
    {
        private readonly DBusConnection _connection;
        private readonly bool _overlay;

        private FakePortal(DBusConnection connection, bool overlay)
        {
            _connection = connection;
            _overlay = overlay;
        }

        public string Path => "/org/freedesktop/portal/desktop";

        public bool HandlesChildPaths => false;

        internal static async Task<FakePortal> StartAsync(string address, bool overlay)
        {
            var connection = new DBusConnection(address);
            await connection.ConnectAsync();
            var portal = new FakePortal(connection, overlay);
            connection.AddMethodHandler(portal);
            await RequestNameAsync(connection);
            return portal;
        }

        private static Task RequestNameAsync(DBusConnection connection)
        {
            using var writer = connection.GetMessageWriter();
            writer.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "RequestName", "su");
            writer.WriteString("org.freedesktop.portal.Desktop");
            writer.WriteUInt32(0);
            return connection.CallMethodAsync(writer.CreateMessage());
        }

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var reader = context.Request.GetBodyReader();
            var space = reader.ReadString();
            var key = reader.ReadString();

            if (space == "org.gnome.desktop.interface" && key == "overlay-scrolling")
            {
                using var reply = context.CreateReplyWriter("v");
                reply.WriteVariant(VariantValue.Variant(VariantValue.Bool(_overlay)));
                context.Reply(reply.CreateMessage());
            }
            else
            {
                context.ReplyError("org.freedesktop.portal.Error.NotFound", "no such setting");
            }

            return ValueTask.CompletedTask;
        }

        public void Dispose() => _connection.Dispose();
    }

    private sealed record Notification(uint Id, string App, string Icon, string Title, string Body, string[] Actions, byte Urgency, int Expiry);

    /// <summary>What the desktop's notification server does on the bus, without a screen.</summary>
    private sealed class FakeServer : IDisposable, IPathMethodHandler
    {
        private readonly DBusConnection _connection;
        private readonly string[] _capabilities;
        private uint _lastId;

        private FakeServer(DBusConnection connection, string[] capabilities)
        {
            _connection = connection;
            _capabilities = capabilities;
        }

        public string Path => _path;

        public bool HandlesChildPaths => false;

        internal List<Notification> Notified { get; } = [];

        internal List<uint> Closed { get; } = [];

        internal static async Task<FakeServer> StartAsync(string address, string[] capabilities)
        {
            var connection = new DBusConnection(address);
            await connection.ConnectAsync();
            var server = new FakeServer(connection, capabilities);
            connection.AddMethodHandler(server);

            await RequestNameAsync(connection);
            return server;
        }

        private static Task RequestNameAsync(DBusConnection connection)
        {
            using var writer = connection.GetMessageWriter();
            writer.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "RequestName", "su");
            writer.WriteString(_service);
            writer.WriteUInt32(0);
            return connection.CallMethodAsync(writer.CreateMessage());
        }

        internal void Invoke(uint id, string key = "default")
        {
            using var writer = _connection.GetMessageWriter();
            writer.WriteSignalHeader(null, _path, _service, "ActionInvoked", "us");
            writer.WriteUInt32(id);
            writer.WriteString(key);
            _ = _connection.TrySendMessage(writer.CreateMessage());
        }

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            switch (context.Request.MemberAsString)
            {
                case "GetCapabilities":
                    {
                        using var reply = context.CreateReplyWriter("as");
                        reply.WriteArray(_capabilities);
                        context.Reply(reply.CreateMessage());
                        break;
                    }

                case "Notify":
                    {
                        var reader = context.Request.GetBodyReader();
                        var app = reader.ReadString();
                        _ = reader.ReadUInt32();
                        var icon = reader.ReadString();
                        var title = reader.ReadString();
                        var body = reader.ReadString();
                        var actions = reader.ReadArrayOfString();
                        var hints = reader.ReadDictionaryOfStringToVariantValue();
                        var expiry = reader.ReadInt32();
                        var id = ++_lastId;
                        Notified.Add(new Notification(id, app, icon, title, body, actions, hints["urgency"].GetByte(), expiry));

                        using var reply = context.CreateReplyWriter("u");
                        reply.WriteUInt32(id);
                        context.Reply(reply.CreateMessage());
                        break;
                    }

                case "CloseNotification":
                    {
                        var reader = context.Request.GetBodyReader();
                        Closed.Add(reader.ReadUInt32());
                        break;
                    }

                default:
                    context.ReplyUnknownMethodError();
                    break;
            }

            return ValueTask.CompletedTask;
        }

        public void Dispose() => _connection.Dispose();
    }
}
