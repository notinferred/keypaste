using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core;
using Keypaste.Core.Import;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>The classes whose tests hook the process's one report of an unexpected conversion error, which run one after another.</summary>
[CollectionDefinition(nameof(UnexpectedErrors))]
public sealed class UnexpectedErrors;

/// <summary>
/// An error nobody expected while keypaste converts what another program saved: the app says so, offers nothing that would overwrite that
/// save, writes nothing over it, and keeps a crash report naming the error's type and place alone.
/// </summary>
[Trait("Level", "Integration")]
[Collection(nameof(UnexpectedErrors))]
public sealed class NotConvertedTests : IDisposable
{
    private const string _said = "keypaste couldn’t take in what another program saved. The file wasn’t changed, and what’s open here stays open.";

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly TempVault _fixture = new();
    private readonly ManualClock _time = new(AppClock.Start);
    private readonly FailingClock _clock;
    private readonly CrashReporting _crashes;

    public NotConvertedTests()
    {
        _clock = new FailingClock(_time) { Within = ["ConvertShapes"] };
        _crashes = new CrashReporting(_fixture.Home, new DesktopPreferences(_fixture.Home), endpoint: null);
        _crashes.HookUpgrades();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _crashes.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task Another_programs_save_is_never_offered_to_be_overwritten_and_no_later_save_replaces_it()
    {
        using var authority = Opened();
        var session = authority.Session;
        using var shell = new ShellViewModel(session, _fixture.Home, authority, clock: _clock);
        var merges = 0;
        session.Merged += (_, _) => Interlocked.Increment(ref merges);
        SaveElsewhere();
        var theirs = File.ReadAllBytes(_fixture.Path_);
        _clock.Fails = true;

        await Until(shell, () => shell.HasVaultChanged);

        Assert.False(shell.OffersSaveOverFile);
        Assert.Equal(_said, shell.VaultChanged);
        Assert.True(session.IsUnlocked);

        // The next ordinary save meets the changed file, tries the merge once more, and is refused with its edit.
        var write = session.Write(Add, added => added);
        await shell.Merging.WaitAsync(_wait, Token);

        Assert.Equal(WriteOutcome.ChangedOnDisk, write.Outcome);
        Assert.Equal(2, merges);
        Assert.StartsWith(_said, shell.VaultChanged, StringComparison.Ordinal);
        Assert.False(shell.OffersSaveOverFile);
        Assert.Equal(theirs, File.ReadAllBytes(_fixture.Path_));

        for (var tick = 0; tick < 5; tick++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
        }

        await shell.Merging.WaitAsync(_wait, Token);
        Assert.Equal(2, merges);

        _clock.Fails = false;
        write = session.Write(Add, added => added);
        await shell.Merging.WaitAsync(_wait, Token);

        Assert.Equal(WriteOutcome.Saved, write.Outcome);
        Assert.False(shell.HasVaultChanged);
        using var file = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        Assert.Equal("secret-mine", file.Find("env/app/MINE")!.Password);
        Assert.Equal("secret-theirs", file.ReadField(new EntryName("env/shop", "FOO"), "FOO"));
    }

    [Fact]
    public void A_lock_writes_nothing_over_it()
    {
        using var authority = Opened();
        var session = authority.Session;
        Assert.True(Add(session.Unlocked!));
        SaveElsewhere();
        var theirs = File.ReadAllBytes(_fixture.Path_);
        _clock.Fails = true;
        Assert.Equal(VaultMergeSaveOutcome.NotConverted, session.Merge()!.Outcome);

        session.Lock(VaultLockReason.Manual);

        Assert.False(session.IsUnlocked);
        Assert.Equal(theirs, File.ReadAllBytes(_fixture.Path_));
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("reload")]
    [InlineData("conflicted copy")]
    [InlineData("import")]
    public void Each_keeps_one_crash_report_of_the_errors_type_and_place(string what)
    {
        using var authority = Opened();
        var session = authority.Session;
        var copy = Path.Combine(_fixture.Home, "copy.kdbx");
        File.Copy(_fixture.Path_, copy);
        SaveElsewhere(what is "conflicted copy" or "import" ? copy : _fixture.Path_);
        _clock.Fails = true;

        switch (what)
        {
            case "merge":
                Assert.Equal(VaultMergeSaveOutcome.NotConverted, session.Merge()!.Outcome);
                break;
            case "reload":
                Assert.Equal(ReloadOutcome.Failed, session.Reload().Outcome);
                Assert.True(session.IsUnlocked);
                break;
            case "conflicted copy":
                Assert.Equal(VaultMergeSaveOutcome.NotConverted, session.Unlocked!.MergeConflictedCopy(copy, save: true).Outcome);
                break;
            default:
                new FailingCulture("ConvertShapes").During(() => Assert.True(Assert.Throws<Core.Upgrades.VaultUpgradeException>(() => KdbxImport.Open(copy, TempVault.Password, null)).IsReported));
                break;
        }

        var report = Assert.Single(_crashes.Waiting()).Text;
        Assert.Contains("\"kind\":\"unexpected\",\"site\":\"VaultUpgrade.Run\"", report, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"System.InvalidOperationException\"", report, StringComparison.Ordinal);
        Assert.Contains("ConvertShapes", report, StringComparison.Ordinal);

        foreach (var hidden in (string[])[FailingClock.Message, FailingCulture.Message, "secret-", "FOO", "shop", Path.GetFileName(_fixture.Path_), "copy.kdbx", _fixture.Home])
        {
            Assert.DoesNotContain(hidden, report, StringComparison.Ordinal);
        }
    }

    private static bool Add(Vault vault)
    {
        vault.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "MINE", Password = "secret-mine" });
        return true;
    }

    private AppAuthority Opened()
    {
#pragma warning disable CA2000 // The authority owns the session it serves and disposes it.
        var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home), null, () => new NobodyToAsk());
#pragma warning restore CA2000
        Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(_fixture.Path_, TempVault.Password));
        return authority;
    }

    /// <summary>A save by an older keypaste's rules: an old <c>.env</c> item, which opening the file converts.</summary>
    private void SaveElsewhere(string? path = null) =>
        ForeignEdit.InFile(path ?? _fixture.Path_, TempVault.Password, database =>
        {
            var old = new PwEntry(true, true) { Tags = ["env:shop"] };
            old.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env"));
            old.Strings.Set("FOO", new ProtectedString(true, "secret-theirs"));
            database.RootGroup.FindCreateGroup("env", true).FindCreateGroup("shop", true).AddEntry(old, true);
        });

    private async Task Until(ShellViewModel shell, Func<bool> done)
    {
        for (var tick = 0; tick < 20 && !done(); tick++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await shell.Merging.WaitAsync(_wait, Token);
        }

        Assert.True(done());
    }
}
