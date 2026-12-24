using Keypaste.Core.Approval;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The only code in keypaste that turns an entry into a secret on the agent path, so CONTRIBUTING.md
///  applies with full force. What it refuses matters at least as much as what it releases.
/// </summary>
/// <remarks>
/// One vault, created once: each creation derives a key, and a fixture per test would add that time for
/// no extra coverage.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class VaultCredentialSourceTests : IDisposable
{
    internal const string MasterPassword = "correct horse battery staple";

    /// <summary>
    /// Four different sentinels in one entry. Distinct on purpose: "the password came back" would
    /// pass for a selector that returns whichever field it likes, so each field has to be
    /// identifiable on its own.
    /// </summary>
    internal const string SentinelPassword = "SENTINEL-PASSWORD-4a91";

    internal const string SentinelUsername = "SENTINEL-USERNAME-b3d7";
    internal const string SentinelUrl = "https://sentinel-url-c8e2.example";
    internal const string SentinelNotes = "SENTINEL-NOTES-d5f0";

    private const string _databaseUser = "SENTINEL-DB-USER-61c3";
    private const string _databasePassword = "SENTINEL-DB-PASSWORD-7e21";
    private const string _databaseRecovery = "SENTINEL-DB-RECOVERY-9a40";
    private const string _filled = "postgres://" + _databaseUser + ":" + _databasePassword + "@db";

    private static readonly EntryName _database = new("env/dev", "DATABASE");

    private readonly string _directory;
    private const string _handleShaped = "k2_0123456789abcdef";
    private const string _earlierShaped = "k1_0123456789abcdef";

    private readonly Vault _vault;

    public VaultCredentialSourceTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-credential-tests-").FullName;
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), MasterPassword);

        _vault.AddEntry(new VaultEntry
        {
            GroupPath = "env/dev",
            Title = "STRIPE_KEY",
            Password = SentinelPassword,
            Username = SentinelUsername,
            Url = SentinelUrl,
            Notes = SentinelNotes,
        });

        _vault.AddEntry(new VaultEntry { GroupPath = "env/dev", Title = "BLANK", Password = "" });

        // The collision EntryHandle exists for: group "a" + title "b/c" and group "a/b" + title
        // "c" produce the identical VaultEntry.Path "a/b/c".
        _vault.AddEntry(new VaultEntry { GroupPath = "a", Title = "b/c", Password = "slash-in-title" });
        _vault.AddEntry(new VaultEntry { GroupPath = "a/b", Title = "c", Password = "slash-in-group" });

        // Entries titled exactly like a handle, in the root group so that their whole path is one.
        _vault.AddEntry(new VaultEntry { GroupPath = "", Title = _handleShaped, Password = "titled-like-a-handle" });
        _vault.AddEntry(new VaultEntry { GroupPath = "", Title = _earlierShaped, Password = "titled-like-an-earlier-handle" });
        _vault.AddEntry(new VaultEntry { GroupPath = "env/dev", Title = _handleShaped, Password = "in-a-folder" });

        // What an agent is answered from is the vault as saved.
        _vault.Save();
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private VaultCredentialSource Source() => new(() => _vault);

    private static VaultCredentialSource Locked() => new(() => null);

    private EntryName Resolve(string entryArgument)
    {
        Assert.True(Source().TryResolve(entryArgument, out var name, out var failure), failure.ToString());
        Assert.NotNull(name);
        Assert.Equal(CredentialFailure.None, failure);
        return name;
    }

    private string Read(string entryArgument, string field)
    {
        using var released = ReadField(entryArgument, field);
        return released.Value.ToString();
    }

    private ReleasedField ReadField(string entryArgument, string field)
    {
        Assert.True(Source().TryRead(Resolve(entryArgument), field, ReleaseForm.Value, out var value, out var failure, out _), failure.ToString());
        Assert.NotNull(value);
        return value;
    }

    /// <summary>An item whose notes and <c>DB_URL</c> name its password, which names its username and a custom field.</summary>
    private void PlantDatabase(string password)
    {
        _vault.AddEntry(new VaultEntry
        {
            GroupPath = _database.GroupPath,
            Title = _database.Title,
            Username = _databaseUser,
            Password = password,
            Notes = "{Password}",
        });

        Assert.True(_vault.SetFields(
            _database,
            [
                new FieldWrite("DB_PASSWORD", _databasePassword),
                new FieldWrite("DB_URL", "{PASSWORD}"),
                new FieldWrite("Recovery codes", _databaseRecovery),
            ]));

        _vault.Save();
    }

    /// <summary>
    /// The whole point of <see cref="ReleasedField"/>, asserted against a vault where all four
    /// fields are populated and distinguishable. A selector that returned the wrong field, or a
    /// type that carried more than one, fails here.
    /// </summary>
    [Theory]
    [InlineData("password", SentinelPassword)]
    [InlineData("username", SentinelUsername)]
    [InlineData("url", SentinelUrl)]
    [InlineData("notes", SentinelNotes)]
    public void EachFieldReleases_ExactlyItself(string field, string expected)
    {
        using var released = ReadField("env/dev/STRIPE_KEY", field);

        Assert.Equal(field, released.Field, StringComparer.Ordinal);
        Assert.Equal(expected, released.Value.ToString(), StringComparer.Ordinal);
    }

    /// <summary>
    /// Stated as an invariant rather than as four equality checks, because it is the claim
    /// THREATS.md T-8 makes: the other three fields are not merely unselected, they are not
    /// present in the released object at all, when the value names none of them.
    /// </summary>
    [Fact]
    public void TheOtherThreeFields_AreNowhereInAValueThatNamesNone()
    {
        using var released = ReadField("env/dev/STRIPE_KEY", "password");

        var text = released.Value.ToString();

        Assert.DoesNotContain(SentinelUsername, text, StringComparison.Ordinal);
        Assert.DoesNotContain(SentinelUrl, text, StringComparison.Ordinal);
        Assert.DoesNotContain(SentinelNotes, text, StringComparison.Ordinal);
    }

    [Fact]
    public void APathResolvesToTheEntryItNames()
    {
        var name = Resolve("env/dev/STRIPE_KEY");

        Assert.Equal("env/dev", name.GroupPath, StringComparer.Ordinal);
        Assert.Equal("STRIPE_KEY", name.Title, StringComparer.Ordinal);
    }

    [Fact]
    public void AHandleResolvesToTheEntryItBelongsTo()
    {
        var handle = TestItems.HandleIn(_vault, new EntryName("env/dev", "STRIPE_KEY"));

        Assert.Equal(SentinelPassword, Read(handle, "password"), StringComparer.Ordinal);
    }

    /// <summary>
    /// A title is text anyone who can edit the vault writes, so one that copies a handle must not answer to it: the
    /// handle may have named an item that is gone, and the agent would be given the other's secret in its place.
    /// </summary>
    [Theory]
    [InlineData(_handleShaped)]
    [InlineData(_earlierShaped)]
    public void AnEntryTitledLikeAHandle_IsNeverReachedByThatTitle_ButStillByItsOwnHandle(string title)
    {
        Assert.False(Source().TryResolve(title, out var name, out var failure));
        Assert.Null(name);
        Assert.Equal(CredentialFailure.NotFound, failure);
        Assert.False(Source().TryChoose(title, out var items, out _));
        Assert.Empty(items);

        Assert.StartsWith("titled-like-a", Read(TestItems.HandleIn(_vault, new EntryName(string.Empty, title)), "password"), StringComparison.Ordinal);
        Assert.Equal("in-a-folder", Read($"env/dev/{_handleShaped}", "password"), StringComparer.Ordinal);
    }

    /// <summary>
    /// Both halves in one test, because either alone would be misleading. Refusing the ambiguous
    /// path is the fail-closed half; still reaching each entry by handle is what stops that
    /// refusal from being a permanent lockout.
    /// </summary>
    [Fact]
    public void ACollidingPath_IsRefused_ButEachEntryIsStillReachableByItsHandle()
    {
        Assert.False(Source().TryResolve("a/b/c", out var name, out var failure));
        Assert.Null(name);
        Assert.Equal(CredentialFailure.Ambiguous, failure);

        Assert.Equal("slash-in-title", Read(TestItems.HandleIn(_vault, new EntryName("a", "b/c")), "password"), StringComparer.Ordinal);
        Assert.Equal("slash-in-group", Read(TestItems.HandleIn(_vault, new EntryName("a/b", "c")), "password"), StringComparer.Ordinal);
    }

    [Fact]
    public void ALockedVault_ResolvesNothingAndReadsNothing()
    {
        Assert.False(Locked().TryResolve("env/dev/STRIPE_KEY", out var name, out var resolveFailure));
        Assert.Null(name);
        Assert.Equal(CredentialFailure.VaultLocked, resolveFailure);

        var released = Locked().TryReadTyped(new EntryName("env/dev", "STRIPE_KEY"), "password", out var value, out var readFailure, out _);

        // The using is what satisfies CA2000. It is also the honest shape: the assertion is that
        // nothing came back, and if that ever fails, whatever did come back still has to be zeroed.
        using (value)
        {
            Assert.False(released);
            Assert.Null(value);
            Assert.Equal(CredentialFailure.VaultLocked, readFailure);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("env/dev/NOT_THERE")]
    [InlineData("k1_ffffffffffffffff")]
    [InlineData("env/dev")]
    [InlineData("/env/dev/STRIPE_KEY")]
    public void ANameNothingAnswersTo_IsNotFound(string entryArgument)
    {
        Assert.False(Source().TryResolve(entryArgument, out var name, out var failure));
        Assert.Null(name);
        Assert.Equal(CredentialFailure.NotFound, failure);
    }

    /// <summary>
    /// Case-sensitive, ordinal, and deliberately so: a looser match is a wider match, and widening
    /// what an agent can name is not something this type may do by accident.
    /// </summary>
    [Fact]
    public void ResolutionIsCaseSensitive()
    {
        Assert.False(Source().TryResolve("ENV/DEV/STRIPE_KEY", out _, out var failure));
        Assert.Equal(CredentialFailure.NotFound, failure);
    }

    [Theory]
    [InlineData("Password")]
    [InlineData("")]
    [InlineData("otp")]
    public void AFieldKeypasteDoesNotRelease_IsRefused(string field)
    {
        var released = Source().TryReadTyped(new EntryName("env/dev", "STRIPE_KEY"), field, out var value, out var failure, out _);

        using (value)
        {
            Assert.False(released);
            Assert.Null(value);
            Assert.Equal(CredentialFailure.NoSuchField, failure);
        }
    }

    /// <summary>
    /// An empty field is a misconfigured vault, and handing an agent <c>""</c> as though it were a
    /// credential would hide that behind a call that looks like it worked.
    /// </summary>
    [Fact]
    public void AnEmptyField_IsRefusedRatherThanReleased()
    {
        var released = Source().TryReadTyped(new EntryName("env/dev", "BLANK"), "password", out var value, out var failure, out _);

        using (value)
        {
            Assert.False(released);
            Assert.Null(value);
            Assert.Equal(CredentialFailure.Empty, failure);
        }
    }

    /// <summary>
    /// The other half of the rule above: an entry whose <em>other</em> fields are empty still
    /// releases the one that is not, so "refuse empty" cannot quietly become "refuse".
    /// </summary>
    [Fact]
    public void AnEntryWithOnlyOnePopulatedField_StillReleasesThatOne()
    {
        _vault.AddEntry(new VaultEntry { GroupPath = "env/dev", Title = "ONLY_URL", Url = "https://only.example" });
        _vault.Save();

        Assert.Equal("https://only.example", Read("env/dev/ONLY_URL", "url"), StringComparer.Ordinal);
        Assert.False(Source().TryReadTyped(new EntryName("env/dev", "ONLY_URL"), "password", out _, out var failure, out _));
        Assert.Equal(CredentialFailure.Empty, failure);
    }

    /// <summary>
    /// A value naming its own item's fields leaves with them filled in, from a standard field, through
    /// one that names another, and from a custom field, in any case; a field it does not name stays out.
    /// </summary>
    [Theory]
    [InlineData("password")]
    [InlineData("notes")]
    [InlineData("DB_URL")]
    public void AValueNamingItsOwnItemsFields_IsReleasedFilledIn(string field)
    {
        PlantDatabase("postgres://{username}:{s:DB_PASSWORD}@db");

        Assert.True(Source().TryRead(_database, field, ReleaseForm.Value, out var released, out var failure, out var unfilled), failure.ToString());

        using (released)
        {
            Assert.Equal(_filled, released.Value.ToString(), StringComparer.Ordinal);
            Assert.Equal(field, released.Field, StringComparer.Ordinal);
            Assert.Empty(unfilled);
        }
    }

    /// <summary>
    /// Anything keypaste cannot fill in refuses the value whole, after whatever filled in before it, and
    /// the refusal names the placeholder and never a value.
    /// </summary>
    [Theory]
    [InlineData("{USERNAME}:{REF:P@I:0123}", "holds the KeePass placeholder {REF:…}, which keypaste does not fill in")]
    [InlineData("{S:DB_PASSWORD}{totp}", "holds the KeePass placeholder {TOTP}, which keypaste does not fill in")]
    [InlineData("{S:Recovery codes}", "holds the KeePass placeholder {S:Recovery codes}, which names a field keypaste never releases")]
    [InlineData("{S:DB_HOST}", "holds the KeePass placeholder {S:…}, which names no field of its item")]
    [InlineData("x{PASSWORD}", "holds the KeePass placeholder {PASSWORD}, which leads back to itself")]
    public void AValueKeypasteCannotFillIn_IsUnfilled_NamingThePlaceholderAndNoValue(string password, string expected)
    {
        PlantDatabase(password);

        var released = Source().TryRead(_database, "password", ReleaseForm.Value, out var value, out var failure, out var unfilled);

        using (value)
        {
            Assert.False(released);
            Assert.Null(value);
            Assert.Equal(CredentialFailure.Unfilled, failure);
            Assert.Equal(expected, unfilled, StringComparer.Ordinal);
        }

        foreach (var sentinel in new[] { _databaseUser, _databasePassword, _databaseRecovery })
        {
            Assert.DoesNotContain(sentinel, unfilled, StringComparison.Ordinal);
        }
    }

    /// <summary>A field that is empty fills in as empty, and a value that fills in as empty is refused like any empty field.</summary>
    [Fact]
    public void AValueThatFillsInAsEmpty_IsRefusedAsEmpty()
    {
        PlantDatabase("{URL}");

        var released = Source().TryRead(_database, "password", ReleaseForm.Value, out var value, out var failure, out var unfilled);

        using (value)
        {
            Assert.False(released);
            Assert.Equal(CredentialFailure.Empty, failure);
            Assert.Empty(unfilled);
        }
    }

    /// <summary>The saved file is read again only for a value holding a placeholder, and nothing is read with no vault unlocked.</summary>
    [Fact]
    public void AVaultLockedBeforeTheFillIsRead_ReleasesNothing()
    {
        PlantDatabase("{S:DB_PASSWORD}");
        var calls = 0;
        var source = new VaultCredentialSource(() => ++calls == 1 ? _vault : null);

        var released = source.TryRead(_database, "password", ReleaseForm.Value, out var value, out var failure, out _);

        using (value)
        {
            Assert.False(released);
            Assert.Null(value);
            Assert.Equal(CredentialFailure.VaultLocked, failure);
            Assert.Equal(2, calls);
        }

        calls = 0;
        Assert.True(source.TryRead(new EntryName("env/dev", "STRIPE_KEY"), "password", ReleaseForm.Value, out value, out failure, out _), failure.ToString());

        using (value)
        {
            Assert.Equal(SentinelPassword, value.Value.ToString(), StringComparer.Ordinal);
            Assert.Equal(1, calls);
        }
    }

    [Fact]
    public void ReadingAnEntryThatIsNoLongerThere_IsNotFound()
    {
        var released = Source().TryReadTyped(new EntryName("env/dev", "VANISHED"), "password", out var value, out var failure, out _);

        using (value)
        {
            Assert.False(released);
            Assert.Null(value);
            Assert.Equal(CredentialFailure.NotFound, failure);
        }
    }

    /// <summary>
    /// A vault disposed under the source is an error path, and SECURITY.md law 7 says an error path
    /// denies. It must not surface as an exception out of a tool call.
    /// </summary>
    [Fact]
    public void ADisposedVault_FailsClosedRatherThanThrowing()
    {
        var vault = ClaimedVault.Create(Path.Combine(_directory, "disposed.kdbx"), MasterPassword);
        vault.Dispose();

        var source = new VaultCredentialSource(() => vault);

        Assert.False(source.TryResolve("env/dev/STRIPE_KEY", out _, out var failure));
        Assert.Equal(CredentialFailure.Failed, failure);
    }
}
