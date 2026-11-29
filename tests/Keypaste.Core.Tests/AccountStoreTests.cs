using Keypaste.Core.Account;
using Keypaste.Core.Audit;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary><c>account.json</c>: the sign-in the app and the CLI share, owner-only, and signed out whenever it does not read whole.</summary>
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
    public void TheFile_IsOwnerOnly_AndSoIsAHomeItMakes()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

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

    /// <summary>Forgetting a refused token while a newer sign-in is saved never deletes the newer one.</summary>
    [Fact]
    public void ForgettingAnOldToken_NeverDeletesANewerSignInSavedAtTheSameTime()
    {
        var newer = new SignedInAccount(TestAccount.Id, TestAccount.Email, "kpa_ICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA", TestAccount.IssuedAt);
        TestAccount.SignIn(Home);
        var store = new AccountStore(Home) { Deciding = () => Store.Save(newer) };

        Assert.True(store.Forget(TestAccount.Token));

        Assert.Equal(newer, Store.Read());
        Assert.Empty(Directory.GetFiles(Home, "*.forgetting"));
    }

    [Fact]
    public void ForgettingAnotherToken_PutsTheSignInBack_UnlessANewerOneTookItsPlace()
    {
        var newer = new SignedInAccount(TestAccount.Id, TestAccount.Email, "kpa_ICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA", TestAccount.IssuedAt);
        var signedIn = TestAccount.SignIn(Home);

        Assert.False(Store.Forget(newer.Token));
        Assert.Equal(signedIn, Store.Read());

        var store = new AccountStore(Home) { Deciding = () => Store.Save(newer) };
        Assert.False(store.Forget("kpa_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"));
        Assert.Equal(newer, Store.Read());
        Assert.Empty(Directory.GetFiles(Home, "*.forgetting"));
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
