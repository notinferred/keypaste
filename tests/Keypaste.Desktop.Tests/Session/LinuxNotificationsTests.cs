using System.Diagnostics;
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

    [Theory]
    [InlineData(1u, true)]
    [InlineData(0u, false)]
    [InlineData(7u, false)]
    public async Task A_desktop_asks_for_more_contrast_only_by_its_portal_saying_higher(uint contrast, bool higher)
    {
        using var bus = PrivateBus.Start();
        using var portal = await FakePortal.StartAsync(bus.Address, contrast);
        var told = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var following = await SystemAppearance.FollowContrastAsync(bus.Address, value => told.TrySetResult(value)).WaitAsync(_wait, Token);

        Assert.NotNull(following);
        Assert.Equal(higher, await told.Task.WaitAsync(_wait, Token));
    }

    [Fact]
    public async Task A_change_of_contrast_on_the_desktop_reaches_keypaste_as_it_happens()
    {
        using var bus = PrivateBus.Start();
        using var portal = await FakePortal.StartAsync(bus.Address, 0);
        var told = System.Threading.Channels.Channel.CreateUnbounded<bool>();

        using var following = await SystemAppearance.FollowContrastAsync(bus.Address, value => told.Writer.TryWrite(value)).WaitAsync(_wait, Token);
        Assert.False(await told.Reader.ReadAsync(Token).AsTask().WaitAsync(_wait, Token));

        portal.ChangeContrast(1);
        Assert.True(await told.Reader.ReadAsync(Token).AsTask().WaitAsync(_wait, Token));
    }

    [Fact]
    public async Task A_desktop_with_no_portal_or_no_bus_is_not_followed()
    {
        using var bus = PrivateBus.Start();
        var told = false;

        Assert.Null(await SystemAppearance.FollowContrastAsync(bus.Address, _ => told = true).WaitAsync(_wait, Token));
        Assert.Null(await SystemAppearance.FollowContrastAsync(null, _ => told = true).WaitAsync(_wait, Token));
        Assert.Null(await SystemAppearance.FollowContrastAsync("unix:path=/nonexistent/keypaste-q17-bus", _ => told = true).WaitAsync(_wait, Token));
        Assert.False(told);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GNOMEs_overlay_setting_says_whether_scroll_bars_hide(bool overlay)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux reads the portal for this.");
        using var bus = PrivateBus.Start();
        using var portal = await FakePortal.StartAsync(bus.Address, 0, overlay);

        Assert.Equal(overlay, await SystemScrollBars.AutoHideAsync(bus.Address).WaitAsync(_wait, Token));
    }

    private static Task Until(Func<bool> condition) =>
        Eventually.HoldsAsync(condition, _wait, "the bus never reached that state");

    private sealed class PrivateBus : IDisposable
    {
        private readonly Process _daemon;

        private PrivateBus(Process daemon, string address)
        {
            _daemon = daemon;
            Address = address;
        }

        internal string Address { get; }

        internal static PrivateBus Start()
        {
            var program = new[] { "/usr/bin/dbus-daemon", "/bin/dbus-daemon" }.FirstOrDefault(File.Exists);
            Assert.SkipWhen(program is null, "No dbus-daemon to start a private bus with.");

            var start = new ProcessStartInfo(program!, "--session --nofork --print-address")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            var daemon = Process.Start(start)!;
            var address = daemon.StandardOutput.ReadLine();
            Assert.False(string.IsNullOrEmpty(address), "dbus-daemon printed no address");
            return new PrivateBus(daemon, address!);
        }

        public void Dispose()
        {
            _daemon.Kill();
            _daemon.WaitForExit();
            _daemon.Dispose();
        }
    }

    /// <summary>What a desktop's settings portal answers, each value in the variant within a variant its Read has always given.</summary>
    private sealed class FakePortal : IDisposable, IPathMethodHandler
    {
        private readonly DBusConnection _connection;
        private readonly uint _contrast;
        private readonly bool _overlay;

        private FakePortal(DBusConnection connection, uint contrast, bool overlay)
        {
            _connection = connection;
            _contrast = contrast;
            _overlay = overlay;
        }

        public string Path => "/org/freedesktop/portal/desktop";

        public bool HandlesChildPaths => false;

        internal static async Task<FakePortal> StartAsync(string address, uint contrast, bool overlay = true)
        {
            var connection = new DBusConnection(address);
            await connection.ConnectAsync();
            var portal = new FakePortal(connection, contrast, overlay);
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

            if (space == "org.freedesktop.appearance" && key == "contrast")
            {
                using var reply = context.CreateReplyWriter("v");
                reply.WriteVariant(VariantValue.Variant(VariantValue.UInt32(_contrast)));
                context.Reply(reply.CreateMessage());
            }
            else if (space == "org.gnome.desktop.interface" && key == "overlay-scrolling")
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

        /// <summary>Says the desktop's contrast changed, as the portal's SettingChanged signal does.</summary>
        internal void ChangeContrast(uint contrast)
        {
            using var writer = _connection.GetMessageWriter();
            writer.WriteSignalHeader(null, Path, "org.freedesktop.portal.Settings", "SettingChanged", "ssv");
            writer.WriteString("org.freedesktop.appearance");
            writer.WriteString("contrast");
            writer.WriteVariant(VariantValue.UInt32(contrast));
            Assert.True(_connection.TrySendMessage(writer.CreateMessage()), "the portal's signal was not sent");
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
