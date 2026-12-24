using System.IO.Pipes;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Tmds.DBus.Protocol;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>Linux's sleep and screen lock over a real message bus, with a stand-in for the login manager and for a desktop's screen locker on it.</summary>
[Trait("Level", "Process")]
public sealed class LinuxSystemAwayTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sleep_is_held_until_the_lock_returns_and_held_again_after_waking()
    {
        using var bus = PrivateBus.Start();
        using var login = await FakeLogin.StartAsync(bus.Address);
        var locking = new TaskCompletionSource();
        using var away = new LinuxSystemAway(bus.Address, null, act => Task.Run(act));
        var entered = new TaskCompletionSource();
        away.Sleeping += () =>
        {
            entered.SetResult();
            return locking.Task;
        };
        away.Start();
        await away.Listening.WaitAsync(_wait, Token);
        Assert.Equal((true, true), (away.TellsSleep, away.TellsScreenLock));
        Assert.Equal(["sleep", "keypaste", "Locking the open vaults", "delay"], login.Asked);

        var released = login.Released(0);
        login.PrepareForSleep(true);
        await entered.Task.WaitAsync(_wait, Token);
        Assert.False(released.IsCompleted, "the computer could sleep before the lock returned");

        locking.SetResult();
        await released.WaitAsync(_wait, Token);

        login.PrepareForSleep(false);
        await Eventually.HoldsAsync(() => login.Holds == 2, _wait, "a wake took no new hold");
    }

    [Theory]
    [InlineData("hint", true)]
    [InlineData("hint off", false)]
    [InlineData("other hint", false)]
    [InlineData("lock", true)]
    [InlineData("cinnamon", true)]
    public async Task The_screens_lock_is_heard_from_the_login_manager_or_the_desktops_locker(string way, bool expected)
    {
        using var bus = PrivateBus.Start();
        using var login = await FakeLogin.StartAsync(bus.Address);
        var heard = 0;
        var slept = 0;
        using var away = new LinuxSystemAway(bus.Address, bus.Address, act => act());
        away.ScreenLocked += () => Interlocked.Increment(ref heard);
        away.Sleeping += () =>
        {
            Interlocked.Increment(ref slept);
            return Task.CompletedTask;
        };
        away.Start();
        await away.Listening.WaitAsync(_wait, Token);

        login.Say(way);

        // The bus delivers in order, so once the sleep after it is heard, whatever was going to come of it has.
        login.PrepareForSleep(true);
        await Eventually.HoldsAsync(() => slept == 1, _wait, "the bus never delivered");
        if (way == "cinnamon")
        {
            await Eventually.HoldsAsync(() => heard == 1, _wait, "the locker's own word was not heard");
        }

        Assert.Equal(expected ? 1 : 0, heard);
    }

    [Fact]
    public async Task A_computer_with_neither_says_so()
    {
        using var bus = PrivateBus.Start();
        using var away = new LinuxSystemAway(bus.Address, bus.Address, act => act());

        away.Start();
        await away.Listening.WaitAsync(_wait, Token);

        Assert.Equal((false, false), (away.TellsSleep, away.TellsScreenLock));
    }

    /// <summary>What the login manager does on the system bus: gives a hold on sleep, names the session, and says what happens.</summary>
    private sealed class FakeLogin : IDisposable, IPathMethodHandler
    {
        private const string _sessionPath = "/org/freedesktop/login1/session/c1";
        private readonly DBusConnection _connection;
        private readonly List<AnonymousPipeServerStream> _holds = [];

        private FakeLogin(DBusConnection connection) => _connection = connection;

        public string Path => "/org/freedesktop/login1";

        public bool HandlesChildPaths => false;

        internal List<string> Asked { get; } = [];

        internal int Holds => Volatile.Read(ref _count);

        private int _count;

        internal static async Task<FakeLogin> StartAsync(string address)
        {
            var connection = new DBusConnection(address);
            await connection.ConnectAsync();
            var login = new FakeLogin(connection);
            connection.AddMethodHandler(login);

            foreach (var name in new[] { "org.freedesktop.login1", "org.cinnamon.ScreenSaver" })
            {
                await RequestNameAsync(connection, name);
            }

            return login;
        }

        /// <summary>Completes once keypaste has closed the hold it was given, which is when the read end finds no writer left.</summary>
        internal Task<int> Released(int hold) => Task.Run(() => _holds[hold].ReadByte());

        internal void PrepareForSleep(bool starting) => Signal(Path, "org.freedesktop.login1.Manager", "PrepareForSleep", "b", (ref MessageWriter writer) => writer.WriteBool(starting));

        internal void Say(string way)
        {
            switch (way)
            {
                case "lock":
                    Signal(_sessionPath, "org.freedesktop.login1.Session", "Lock", null, (ref MessageWriter _) => { });
                    break;
                case "cinnamon":
                    Signal("/org/cinnamon/ScreenSaver", "org.cinnamon.ScreenSaver", "ActiveChanged", "b", (ref MessageWriter writer) => writer.WriteBool(true));
                    break;
                default:
                    Signal(_sessionPath, "org.freedesktop.DBus.Properties", "PropertiesChanged", "sa{sv}as", (ref MessageWriter writer) =>
                    {
                        writer.WriteString("org.freedesktop.login1.Session");
                        writer.WriteDictionary(new Dictionary<string, VariantValue> { [way == "other hint" ? "IdleHint" : "LockedHint"] = VariantValue.Bool(way != "hint off") });
                        writer.WriteArray(Array.Empty<string>());
                    });
                    break;
            }
        }

        // By reference: the writer is a struct, so a copy would leave the message without its body.
        private delegate void Body(ref MessageWriter writer);

        private void Signal(string path, string face, string member, string? signature, Body body)
        {
            var writer = _connection.GetMessageWriter();

            try
            {
                writer.WriteSignalHeader(null, path, face, member, signature);
                body(ref writer);
                Assert.True(_connection.TrySendMessage(writer.CreateMessage()));
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static Task RequestNameAsync(DBusConnection connection, string name)
        {
            using var writer = connection.GetMessageWriter();
            writer.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "RequestName", "su");
            writer.WriteString(name);
            writer.WriteUInt32(0);
            return connection.CallMethodAsync(writer.CreateMessage());
        }

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var reader = context.Request.GetBodyReader();

            if (context.Request.MemberAsString == "Inhibit")
            {
                if (Asked.Count == 0)
                {
                    Asked.AddRange([reader.ReadString(), reader.ReadString(), reader.ReadString(), reader.ReadString()]);
                }

                var pipe = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.None);
                _holds.Add(pipe);
                using var reply = context.CreateReplyWriter("h");
                reply.WriteHandle(pipe.ClientSafePipeHandle);
                context.Reply(reply.CreateMessage());
                pipe.DisposeLocalCopyOfClientHandle();
                Interlocked.Increment(ref _count);
            }
            else
            {
                using var reply = context.CreateReplyWriter("o");
                reply.WriteObjectPath(_sessionPath);
                context.Reply(reply.CreateMessage());
            }

            return ValueTask.CompletedTask;
        }

        public void Dispose()
        {
            _connection.Dispose();
            _holds.ForEach(hold => hold.Dispose());
        }
    }
}
