using Keypaste.Core.Account;
using Keypaste.Core.Audit;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary><c>account.json</c>: the sign-in the app and the CLI share, owner-only, and signed out whenever it does not read whole.</summary>
[Trait("Level", "Integration")]
public sealed class AccountStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-account-tests-").FullName;

    private string Home => Path.Combine(_directory, "home");

    private AccountStore Store => new(Home);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void ASignIn_ReadsBack_FromTheHomesAccountFile()
    {
        var saved = TestAccount.SignIn(Home);

        Assert.Equal(Path.Combine(Home, "account.json"), Store.Path);
        Assert.Equal(KeypasteHome.AccountPath(Home), Store.Path);
        Assert.Equal(saved, Store.Read());
    }

    [Fact]
    public void NoFile_IsSignedOut() => Assert.Null(Store.Read());

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void TheFile_IsOwnerOnly_AndSoIsAHomeItMakes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes do not exist on Windows.");

        TestAccount.SignIn(Home);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Store.Path));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Home));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"account\":\"c8790893-32a2-41b2-baf5-a860c1bb22a7\",\"email\":\"sam@acme.dev\",\"issued_at\":\"2026-09-01T09:30:00Z\"}")]
    [InlineData("{\"account\":\"c8790893-32a2-41b2-baf5-a860c1bb22a7\",\"email\":\"sam@acme.dev\",\"token\":\"kpa_short\",\"issued_at\":\"2026-09-01T09:30:00Z\"}")]
    [InlineData("{\"account\":\"c8790893-32a2-41b2-baf5-a860c1bb22a7\",\"email\":\"sam@acme.dev\",\"token\":\"AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA\",\"issued_at\":\"2026-09-01T09:30:00Z\"}")]
    [InlineData("{\"account\":\"not-a-uuid\",\"email\":\"sam@acme.dev\",\"token\":\"kpa_AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA\",\"issued_at\":\"2026-09-01T09:30:00Z\"}")]
    [InlineData("{\"account\":\"c8790893-32a2-41b2-baf5-a860c1bb22a7\",\"email\":\"sam\\nacme.dev\",\"token\":\"kpa_AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA\",\"issued_at\":\"2026-09-01T09:30:00Z\"}")]
    [InlineData("{\"account\":\"c8790893-32a2-41b2-baf5-a860c1bb22a7\",\"email\":\"sam@acme.dev\",\"token\":\"kpa_AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA\",\"issued_at\":\"yesterday\"}")]
    [InlineData("{\"account\":\"c8790893-32a2-41b2-baf5-a860c1bb22a7\",\"email\":\"sam@acme.dev\",\"token\":7,\"issued_at\":\"2026-09-01T09:30:00Z\"}")]
    public void ADamagedFile_ReadsAsSignedOut(string text)
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Store.Path, text);

        Assert.Null(Store.Read());
    }

    [Fact]
    public void AnOversizedFile_ReadsAsSignedOut()
    {
        TestAccount.SignIn(Home);
        File.AppendAllText(Store.Path, new string(' ', 8 * 1024));

        Assert.Null(Store.Read());
    }

    [Fact]
    public void AFileThatCannotBeRead_ReadsAsSignedOut()
    {
        Directory.CreateDirectory(Store.Path);

        Assert.Null(Store.Read());
    }

    [Fact]
    public void Save_ReplacesTheSignInBefore()
    {
        TestAccount.SignIn(Home);
        var other = new SignedInAccount(Guid.NewGuid().ToString(), "other@acme.dev", "kpa_ICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA", TestAccount.IssuedAt);

        Store.Save(other);

        Assert.Equal(other, Store.Read());
    }

    [Fact]
    public void Save_RefusesWhatReadWouldNotReadBack()
    {
        Assert.Throws<ArgumentException>(() => Store.Save(new SignedInAccount(TestAccount.Id, TestAccount.Email, "not-a-token", TestAccount.IssuedAt)));
        Assert.Throws<ArgumentException>(() => Store.Save(new SignedInAccount(TestAccount.Id, "no address", TestAccount.Token, TestAccount.IssuedAt)));
        Assert.False(File.Exists(Store.Path));
    }

    [Fact]
    public void Forget_SignsOut_OrOnlyTheTokenNamed()
    {
        TestAccount.SignIn(Home);

        Assert.False(Store.Forget("kpa_ICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA"));
        Assert.NotNull(Store.Read());

        Assert.True(Store.Forget(TestAccount.Token));
        Assert.Null(Store.Read());
        Assert.False(File.Exists(Store.Path));
        Assert.False(Store.Forget());
    }

    private static readonly SignedInAccount _newer = new(TestAccount.Id, TestAccount.Email, "kpa_ICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA", TestAccount.IssuedAt);

    /// <summary>Holds the lock beside the file as another keypaste process would.</summary>
    private FileStream HoldLock() => new(Store.Path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);

    /// <summary>Starts <paramref name="change"/> on a thread of its own and returns once that thread blocks, as waiting for the lock does; nothing marks the wait itself.</summary>
    /// <remarks>A thread of its own, so no timer or pool thread a busy machine delays decides whether it waited.</remarks>
    private static Task<T> StartWaiting<T>(Func<T> change)
    {
        var outcome = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                outcome.SetResult(change());
            }
            catch (Exception ex)
            {
                outcome.SetException(ex);
            }
        })
        { IsBackground = true };

        thread.Start();
        Eventually.Holds(
            () => outcome.Task.IsCompleted || thread.ThreadState.HasFlag(ThreadState.WaitSleepJoin),
            TimeSpan.FromSeconds(30),
            "the change neither waited nor finished");
        Assert.False(outcome.Task.IsCompleted, $"the change did not wait for the lock: {outcome.Task.Exception?.InnerException?.Message ?? "it finished"}");
        return outcome.Task;
    }

    /// <summary>A sign-in saved while a refused token is being forgotten waits for the forget, so it is never deleted unread.</summary>
    [Fact]
    public async Task ASaveWaitsForAForgetThatIsDeciding_AndSurvivesIt()
    {
        TestAccount.SignIn(Home);
        Task? saving = null;
        var savedWhileDeciding = false;
        var store = new AccountStore(Home)
        {
            Deciding = () =>
            {
                saving = Task.Run(() => Store.Save(_newer), TestContext.Current.CancellationToken);
                // Time for a save that skipped the lock to finish; nothing marks a save waiting on it.
                Thread.Sleep(300);
                savedWhileDeciding = saving.IsCompleted;
            },
        };

        Assert.True(await Task.Run(() => store.Forget(TestAccount.Token), TestContext.Current.CancellationToken));
        await saving!;

        Assert.False(savedWhileDeciding);
        Assert.Equal(_newer, Store.Read());
    }

    /// <summary>Forgetting another token never moves the file, so a reader never finds this computer signed out meanwhile.</summary>
    [Fact]
    public async Task ForgettingAnotherToken_WaitsForTheLock_AndNeverMovesTheFile()
    {
        var signedIn = TestAccount.SignIn(Home);
        Task<bool> forgetting;

        using (HoldLock())
        {
            forgetting = StartWaiting(() => Store.Forget(_newer.Token));
            Assert.True(File.Exists(Store.Path));
        }

        Assert.False(await forgetting);
        Assert.Equal(signedIn, Store.Read());
    }

    [Fact]
    public async Task ASaveWaitsForTheLock()
    {
        Task saving;
        Directory.CreateDirectory(Home);

        using (HoldLock())
        {
            saving = StartWaiting(() =>
            {
                Store.Save(_newer);
                return true;
            });
            Assert.Null(Store.Read());
        }

        await saving;
        Assert.Equal(_newer, Store.Read());
    }

    /// <summary>A sign-in an unreleased build moved aside to forget, and left there, is put back.</summary>
    [Fact]
    public void ASignInLeftMovedAside_IsPutBack_ButDoctorsReadChangesNothing()
    {
        var signedIn = TestAccount.SignIn(Home);
        var aside = Store.Path + "." + Guid.NewGuid().ToString("N") + ".forgetting";
        File.Move(Store.Path, aside);

        Assert.Null(Store.ReadAsIs());
        Assert.True(File.Exists(aside));

        Assert.Equal(signedIn, Store.Read());
        Assert.True(File.Exists(Store.Path));
        Assert.Empty(Directory.GetFiles(Home, "*.forgetting"));
    }

    [Fact]
    public void ASignInMovedAside_NeverReplacesANewerOne()
    {
        TestAccount.SignIn(Home);
        File.Move(Store.Path, Store.Path + ".0.forgetting");
        Store.Save(_newer);

        Assert.Equal(_newer, Store.Read());
        Assert.True(File.Exists(Store.Path + ".0.forgetting"));
    }

    [Fact]
    public void Forget_RemovesADamagedFile()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Store.Path, "{");

        Assert.True(Store.Forget());
        Assert.False(File.Exists(Store.Path));
    }

    [Fact]
    public void TheTokenNeverShowsInTheSignInsText() =>
        Assert.DoesNotContain(TestAccount.Token, TestAccount.SignIn(Home).ToString(), StringComparison.Ordinal);

    [Theory]
    [InlineData("sam@acme.dev", true)]
    [InlineData("a@b.co", true)]
    [InlineData("a@b", false)]
    [InlineData("sam@.acme", false)]
    [InlineData("sam@acme.", false)]
    [InlineData("sam", false)]
    [InlineData("@acme.dev", false)]
    [InlineData("sam@", false)]
    [InlineData("sam@@acme.dev", false)]
    [InlineData("sam @acme.dev", false)]
    [InlineData("sam@acme.dev\n", false)]
    public void IsEmail_TakesOneAtBeforeADomainWithADot(string email, bool expected) => Assert.Equal(expected, AccountStore.IsEmail(email));
}
