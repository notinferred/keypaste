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

    /// <summary>A signal that carries something else costs nothing but itself: the sleep right after it is still heard.</summary>
    [Theory]
    [InlineData("unreadable sleep")]
    [InlineData("unreadable lock")]
    [InlineData("unreadable hint")]
    public async Task A_signal_nobody_can_read_leaves_the_next_one_heard(string way)
    {
        using var bus = PrivateBus.Start();
        using var login = await FakeLogin.StartAsync(bus.Address);
        var slept = 0;
        using var away = new LinuxSystemAway(bus.Address, bus.Address, act => act());
        var locked = 0;
        away.ScreenLocked += () => Interlocked.Increment(ref locked);
        away.Sleeping += () =>
        {
            Interlocked.Increment(ref slept);
            return Task.CompletedTask;
        };
        away.Start();
        await away.Listening.WaitAsync(_wait, Token);

        login.Say(way);
        login.PrepareForSleep(true);

        await Eventually.HoldsAsync(() => Volatile.Read(ref slept) == 1, _wait, "nothing was heard after it");
        Assert.Equal(0, locked);
    }

    /// <summary>The library closes a connection whose handler throws, which must not leave the app deaf: the bus is listened to again.</summary>
    [Fact]
    public async Task A_handler_that_throws_leaves_later_signals_heard()
    {
        using var bus = PrivateBus.Start();
        using var login = await FakeLogin.StartAsync(bus.Address);
        var slept = 0;
        using var away = new LinuxSystemAway(bus.Address, null, act => act());
        away.ScreenLocked += () => throw new InvalidOperationException("a lock that fails");
        away.Sleeping += () =>
        {
            Interlocked.Increment(ref slept);
            return Task.CompletedTask;
        };
        away.Start();
        await away.Listening.WaitAsync(_wait, Token);

        login.Say("lock");
        await Eventually.HoldsAsync(
            () =>
            {
                login.PrepareForSleep(true);
                return Volatile.Read(ref slept) > 0;
            },
            _wait,
            "nothing was heard after it");
    }

    /// <summary>A bus that drops, or a login manager or locker that starts again, is heard as before once it is back, and until then the app says it hears nothing.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task What_went_away_is_heard_again_once_it_is_back(bool wholeBus, bool oneListener)
    {
        var socket = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kp-bus-{Guid.NewGuid():N}");
        var bus = PrivateBus.Start(socket);
        var login = await FakeLogin.StartAsync(bus.Address);

        try
        {
            var locks = 0;
            var sleeps = 0;
            // A locker that is heard makes TellsScreenLock true by itself, so it has a listener of its own, or comes back only after the login manager's lock.
            using var away = new LinuxSystemAway($"unix:path={socket}", oneListener ? $"unix:path={socket}" : null, act => act());
            using var besideIt = new LinuxSystemAway(null, oneListener ? null : $"unix:path={socket}", act => act());
            away.ScreenLocked += () => Interlocked.Increment(ref locks);
            besideIt.ScreenLocked += () => Interlocked.Increment(ref locks);
            away.Sleeping += () =>
            {
                Interlocked.Increment(ref sleeps);
                return Task.CompletedTask;
            };
            away.Start();
            besideIt.Start();
            await Task.WhenAll(away.Listening, besideIt.Listening).WaitAsync(_wait, Token);
            Assert.Equal((true, true), (away.TellsSleep, away.TellsScreenLock));
            Assert.Equal(!oneListener, besideIt.TellsScreenLock);

            login.Dispose();
            if (wholeBus)
            {
                bus.Dispose();
            }

            await Eventually.HoldsAsync(() => !away.TellsSleep && !away.TellsScreenLock, _wait, "a login manager that went away still counted as heard");

            if (wholeBus)
            {
                bus = PrivateBus.Start(socket);
            }

            login = await FakeLogin.StartAsync(bus.Address, withLocker: !oneListener);
            await Eventually.HoldsAsync(() => away.TellsSleep && away.TellsScreenLock && login.Holds == 1, _wait, "the login manager was not listened to again");

            login.Say("lock");
            await Eventually.HoldsAsync(() => Volatile.Read(ref locks) == 1, _wait, "a screen lock was not heard again");
            if (oneListener)
            {
                await login.StartLockerAsync();
            }

            await Eventually.HoldsAsync(
                () =>
                {
                    // The session bus is listened to again on its own time, so the locker says it until it is heard.
                    login.Say("cinnamon");
                    return Volatile.Read(ref locks) > 1;
                },
                _wait,
                "the desktop's locker was not heard again");
            login.PrepareForSleep(true);
            await Eventually.HoldsAsync(() => Volatile.Read(ref sleeps) == 1, _wait, "a sleep was not heard again");
        }
        finally
        {
            login.Dispose();
            bus.Dispose();
            File.Delete(socket);
        }
    }

    /// <summary>A connection that ends while it is being set up is made again, like one that ends later.</summary>
    [Fact]
    public async Task A_connection_that_ends_as_it_starts_to_listen_is_made_again()
    {
        using var bus = PrivateBus.Start();
        var listened = 0;
        var silent = 0;
        using var line = new BusLine(
            bus.Address,
            connection =>
            {
                if (Interlocked.Increment(ref listened) == 1)
                {
                    connection.Dispose();
                }

                return Task.FromResult(true);
            },
            () => Interlocked.Increment(ref silent));

        await line.StartAsync().WaitAsync(_wait, Token);

        await Eventually.HoldsAsync(() => Volatile.Read(ref listened) == 2, _wait, () => $"listened {listened} times, said silent {silent} times");
    }

    /// <summary>The bus starts a login manager when it is first asked for something, so its name appears while keypaste waits for that answer.</summary>
    [Fact]
    public async Task A_login_manager_that_starts_when_it_is_asked_is_heard()
    {
        using var bus = PrivateBus.Start();
        using var login = await FakeLogin.StartAsync(bus.Address);
        login.StartsAnewWhenAsked = true;
        using var away = new LinuxSystemAway(bus.Address, null, act => act());
        away.Start();
        await away.Listening.WaitAsync(_wait, Token);

        await Eventually.HoldsAsync(() => away.TellsSleep && login.Holds > 0, _wait, () => $"tells sleep {away.TellsSleep}, tells the lock {away.TellsScreenLock}, holds given {login.Holds}");
    }

    /// <summary>The app can quit while the bus is still being asked, which ends the listening quietly.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Quitting_while_the_bus_is_asked_ends_quietly(bool answered)
    {
        using var bus = PrivateBus.Start();
        Action? quit = null;
        using var line = new BusLine(
            bus.Address,
            _ =>
            {
                quit!();
                return Task.FromResult(answered);
            },
            () => { });
        quit = line.Dispose;

        await line.StartAsync().WaitAsync(_wait, Token);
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

        /// <summary>Whether its name goes and comes back before it answers the next hold, as a login manager the bus starts for that question appears before it answers.</summary>
        internal bool StartsAnewWhenAsked { get; set; }

        private int _count;

        internal static async Task<FakeLogin> StartAsync(string address, bool withLocker = true)
        {
            var connection = new DBusConnection(address);
            await connection.ConnectAsync();
            var login = new FakeLogin(connection);
            connection.AddMethodHandler(login);

            await RequestNameAsync(connection, "org.freedesktop.login1");
            if (withLocker)
            {
                await login.StartLockerAsync();
            }

            return login;
        }

        internal Task StartLockerAsync() => RequestNameAsync(_connection, "org.cinnamon.ScreenSaver");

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
                case "unreadable sleep":
                    Signal(Path, "org.freedesktop.login1.Manager", "PrepareForSleep", null, (ref MessageWriter _) => { });
                    break;
                case "unreadable lock":
                    Signal("/org/cinnamon/ScreenSaver", "org.cinnamon.ScreenSaver", "ActiveChanged", null, (ref MessageWriter _) => { });
                    break;
                case "cinnamon":
                    Signal("/org/cinnamon/ScreenSaver", "org.cinnamon.ScreenSaver", "ActiveChanged", "b", (ref MessageWriter writer) => writer.WriteBool(true));
                    break;
                default:
                    Signal(_sessionPath, "org.freedesktop.DBus.Properties", "PropertiesChanged", "sa{sv}as", (ref MessageWriter writer) =>
                    {
                        writer.WriteString("org.freedesktop.login1.Session");
                        writer.WriteDictionary(new Dictionary<string, VariantValue> { [way == "other hint" ? "IdleHint" : "LockedHint"] = way == "unreadable hint" ? VariantValue.String("yes") : VariantValue.Bool(way != "hint off") });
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
            if (StartsAnewWhenAsked && context.Request.MemberAsString == "Inhibit")
            {
                StartsAnewWhenAsked = false;
                context.DisposesAsynchronously = true;
                _ = AnswerAnewAsync(context);
                return ValueTask.CompletedTask;
            }

            return Answer(context);
        }

        private async Task AnswerAnewAsync(MethodContext context)
        {
            using (context)
            {
                await ReleaseNameAsync(_connection, "org.freedesktop.login1");
                await RequestNameAsync(_connection, "org.freedesktop.login1");
                await Answer(context);
            }
        }

        private static Task ReleaseNameAsync(DBusConnection connection, string name)
        {
            using var writer = connection.GetMessageWriter();
            writer.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "ReleaseName", "s");
            writer.WriteString(name);
            return connection.CallMethodAsync(writer.CreateMessage());
        }

        private ValueTask Answer(MethodContext context)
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
