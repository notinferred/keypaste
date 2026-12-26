using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using Keypaste.Core;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Home;
using Keypaste.Core.SiteIcons;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Session;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// Websites' icons outlast a lock: each vault saves the answers for its own items, an unlock asks for none it has, and saving them costs
/// a lock no wait and a vault without websites nothing.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SavedSiteIconsTests
{
    private const string _github = "https://github.com/login";
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(20);

    [Fact]
    public Task An_unlock_shows_what_an_earlier_one_was_told_and_asks_for_nothing_even_offline() => HeadlessSession.On(() =>
    {
        using var saved = new Saved(_github, "https://none.example.org");
        saved.Library.Answer = site => site == "github.com" ? $"{site} {FakeIconLibrary.Square}\n" : null;
        saved.UnlockAskAndLock(_github, "https://none.example.org");
        Assert.Equal(2, saved.Library.Asked.Count);

        saved.Preferences.Update(settings => settings with { OfflineMode = true });
        using var session = saved.Unlock();
        using var icons = saved.Library.For(saved.Preferences, session);

        Assert.NotNull(Assert.Single(Shown(icons, _github)));
        Assert.Null(Assert.Single(Shown(icons, "https://none.example.org")));

        saved.Preferences.Update(settings => settings with { OfflineMode = false });
        saved.Library.Clock.Advance(TimeSpan.FromMinutes(1));
        Rendering.RenderedShell.Drain();
        Assert.Equal(2, saved.Library.Asked.Count);
    });

    /// <summary>The old icon shows while the new answer is awaited, stays when the library fails, and gives way when it answers.</summary>
    [Fact]
    public Task After_seven_days_a_website_is_asked_for_again_and_keeps_its_icon_until_an_answer_comes() => HeadlessSession.On(() =>
    {
        using var saved = new Saved(_github);
        saved.UnlockAskAndLock(_github);
        var library = saved.Library;

        using var session = saved.Unlock();
        using var icons = library.For(saved.Preferences, session);
        library.Clock.Advance(SiteIcons.AnswerHolds - TimeSpan.FromHours(1));
        Assert.Single(Shown(icons, _github));
        library.Clock.Advance(SiteIcons.Settled);
        Rendering.RenderedShell.Drain();
        Assert.Single(library.Asked);

        library.Clock.Advance(TimeSpan.FromHours(1));
        library.Answer = _ => string.Empty;
        var shown = Shown(icons, _github);
        Assert.NotNull(Assert.Single(shown));
        library.Clock.Advance(SiteIcons.Settled);
        SiteIconsTests.Until(() => library.Asked.Count == 2 && library.UnderWay == 0);
        var failed = library.LastAsked;
        Assert.Single(shown);
        library.Answer = _ => null;

        SiteIconsTests.Until(() =>
        {
            library.Clock.Advance(TimeSpan.FromSeconds(1));
            return library.Asked.Count == 3;
        });
        Assert.True(library.LastAsked - failed >= SiteIcons.AfterFailure, $"asked again after {library.LastAsked - failed}");
        SiteIconsTests.Until(() => shown.Count == 2);
        Assert.Null(shown[1]);
        Assert.Equal(3, library.Asked.Count);
    });

    /// <summary>A clock set back would otherwise leave an answer from the future to hold for as long as it was ahead.</summary>
    [Fact]
    public Task An_answer_from_the_future_is_asked_for_again() => HeadlessSession.On(() =>
    {
        using var saved = new Saved(_github);
        saved.Library.Clock.Advance(TimeSpan.FromDays(400));
        saved.UnlockAskAndLock(_github);

        using var today = new FakeIconLibrary();
        using var session = saved.Unlock();
        using var icons = today.For(saved.Preferences, session);
        Assert.NotNull(Assert.Single(Shown(icons, _github)));
        today.Clock.Advance(SiteIcons.Settled);
        SiteIconsTests.Until(() => today.Asked.Count == 1);
    });

    /// <summary>The vault's key for its icons goes with what the lock saves anyway, here the types it saw, so it costs no save; the next lock saves the vault not at all.</summary>
    [Fact]
    public Task The_first_lock_makes_no_save_for_the_key_beside_what_it_saves_anyway() => HeadlessSession.On(() =>
    {
        int LockSaves(Saved saved)
        {
            using (var vault = ClaimedVault.Open(saved.Fixture.Path_, TempVault.Password))
            {
                vault.CreateEntry(new VaultEntry { Title = "deploy" }, [new FieldWrite("TOKEN", "SENTINEL-TOKEN", Protect: false, FieldType.Secret)], []);
                vault.Save();
            }

            return saved.UnlockAskAndLock(_github);
        }

        using var without = new Saved();
        using var saved = new Saved(_github);
        var needed = LockSaves(without);
        Assert.True(needed > 0, "the lock had nothing of its own to save");
        Assert.Equal(needed, LockSaves(saved));

        using (var vault = Vault.OpenReadOnly(saved.Fixture.Path_, TempVault.Password))
        {
            Assert.NotNull(SiteIconKey.Of(vault));
        }

        Assert.True(File.Exists(saved.IconsPath));
        File.Delete(saved.IconsPath);
        Assert.Equal(0, saved.UnlockAskAndLock(_github));
        Assert.True(File.Exists(saved.IconsPath));
    });

    /// <summary>Marked read-only while an answer waits for its key, the vault locks as it is and no icons are saved; the key is saved at a lock after the mark is off.</summary>
    [Fact]
    public Task A_lock_of_a_vault_marked_read_only_writes_no_key_and_no_icons() => HeadlessSession.On(() =>
    {
        using var saved = new Saved(_github);
        var before = File.ReadAllBytes(saved.Fixture.Path_);

        using (var session = saved.Unlock())
        using (var icons = saved.Library.For(saved.Preferences, session))
        {
            saved.Ask(icons, _github);
            using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, saved.Fixture.Path_);
            session.Lock(VaultLockReason.Manual);
            Assert.True(session.LockFinished.Wait(_wait));
            Assert.Equal(before, File.ReadAllBytes(saved.Fixture.Path_));
        }

        Assert.False(File.Exists(saved.IconsPath));
        Assert.Equal(1, saved.UnlockAskAndLock(_github));
        Assert.True(File.Exists(saved.IconsPath));
    });

    [Fact]
    public Task With_nothing_else_to_save_the_first_lock_saves_the_key_once() => HeadlessSession.On(() =>
    {
        using var saved = new Saved(_github);
        Assert.Equal(1, saved.UnlockAskAndLock(_github));
        Assert.Equal(0, saved.UnlockAskAndLock(_github));
    });

    /// <summary>A lock would have to ask for a touch to save the key, so it does not; the person's first edit carries it with the one touch it needs.</summary>
    [Fact]
    public Task A_YubiKey_vault_gets_its_key_with_an_edit_and_never_for_a_touch_of_its_own() => HeadlessSession.On(() =>
    {
        using var saved = new Saved();
        var path = Path.Combine(saved.Fixture.Home, "touched.kdbx");
        var device = new SoftwareYubiKey(SoftwareYubiKey.KeePassXcTestSecret);
        var item = new EntryName(string.Empty, "item");

        using (var attached = new HardwareKey(device, 2))
        using (var created = ClaimedVault.CreateWith(path, TempVault.Password, null, attached))
        {
            created.AddEntry(new VaultEntry { Title = item.Title, Password = "example-password", Url = _github });
            created.Save();
        }

        var iconsPath = KeypasteHome.SiteIconsPath(saved.Fixture.Home, VaultIdentity.Of(saved.Fixture.Home, path));

        foreach (var edits in new[] { false, true })
        {
            using var session = new AppVaultSession(CheapKeyDerivation.Policy, saved.Clock, home: saved.Fixture.Home, hardwareKeys: device);
            using var secret = TempVault.Secret(TempVault.Password);
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, secret.Value, null, 2));
            using var icons = saved.Library.For(saved.Preferences, session);
            saved.Ask(icons, _github);

            if (edits)
            {
                Assert.Equal(WriteOutcome.Saved, session.Write(vault => vault.AddTag(item, "edited"), added => added).Outcome);
            }

            var asked = device.Challenges.Count;
            session.Lock(VaultLockReason.Manual);
            Assert.True(session.LockFinished.Wait(_wait));
            Assert.Equal(asked, device.Challenges.Count);
            Assert.Equal(edits, File.Exists(iconsPath));
        }
    });

    [Fact]
    public Task A_vault_nobody_has_websites_in_gets_no_key_and_no_save() => HeadlessSession.On(() =>
    {
        using var saved = new Saved();
        var before = File.ReadAllBytes(saved.Fixture.Path_);

        // Another vault's item has the website, so its answer comes while this one is open.
        Assert.Equal(0, saved.UnlockAskAndLock(_github));

        Assert.Equal(before, File.ReadAllBytes(saved.Fixture.Path_));
        Assert.False(File.Exists(saved.IconsPath));
    });

    /// <summary>The key's save is held to the same limit as any other a lock makes: past it the vault closes and nothing is written.</summary>
    [Fact]
    public Task A_lock_waits_no_longer_for_the_key_than_for_any_save() => HeadlessSession.On(() =>
    {
        using var saved = new Saved(_github);
        var before = File.ReadAllBytes(saved.Fixture.Path_);
        using var release = new ManualResetEventSlim();
        using var reached = new ManualResetEventSlim();
        using var session = saved.Unlock();
        using var icons = saved.Library.For(saved.Preferences, session);
        saved.Ask(icons, _github);
        session.Unlocked!.AddBeforeEachSave(_ =>
        {
            reached.Set();
            release.Wait(_wait);
            return false;
        });

        session.Lock(VaultLockReason.Manual);
        Assert.False(session.IsUnlocked);
        Assert.True(reached.Wait(_wait), "the lock never saved the key");
        saved.Clock.Advance(session.LockSaveWait);
        Assert.True(session.KeyDropped.Wait(_wait), "the lock waited past its limit");
        release.Set();
        Assert.True(session.LockFinished.Wait(_wait));

        Assert.Equal(before, File.ReadAllBytes(saved.Fixture.Path_));
        Assert.False(File.Exists(saved.IconsPath));
    });

    [Fact]
    public Task A_lock_whose_save_fails_locks_and_the_website_is_asked_for_again() => HeadlessSession.On(() =>
    {
        using var saved = new Saved(_github);
        var before = File.ReadAllBytes(saved.Fixture.Path_);

        using (var session = saved.Unlock())
        using (var icons = saved.Library.For(saved.Preferences, session))
        {
            saved.Ask(icons, _github);
            session.Unlocked!.AddBeforeEachSave(_ => throw new VaultException("There is not enough space on the disk."));
            session.Lock(VaultLockReason.Manual);
            Assert.True(session.LockFinished.Wait(_wait));
            Assert.False(session.IsUnlocked);
        }

        Assert.Equal(before, File.ReadAllBytes(saved.Fixture.Path_));
        Assert.False(File.Exists(saved.IconsPath));
        saved.UnlockAskAndLock(_github);
        Assert.Equal(2, saved.Library.Asked.Count);
        Assert.True(File.Exists(saved.IconsPath));
    });

    /// <summary>With a key, the answers are written while the vault stays open, once they stop coming.</summary>
    [Fact]
    public Task Answers_that_come_together_are_written_once() => HeadlessSession.On(() =>
    {
        string[] sites = [_github, .. Enumerable.Range(0, 8).Select(i => $"https://site{i}.com")];
        using var saved = new Saved(sites);
        saved.UnlockAskAndLock(_github);
        var first = File.ReadAllBytes(saved.IconsPath);

        using var session = saved.Unlock();
        using var icons = saved.Library.For(saved.Preferences, session);
        saved.Ask(icons, sites[1..]);
        saved.Library.Clock.Advance(SiteIcons.SavedAfter - TimeSpan.FromSeconds(1));
        Assert.Equal(first, File.ReadAllBytes(saved.IconsPath));

        saved.Library.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.NotEqual(first, File.ReadAllBytes(saved.IconsPath));
        using var file = Vault.OpenReadOnly(saved.Fixture.Path_, TempVault.Password);
        var again = SavedSiteIcons.Open(saved.Fixture.Home, saved.Identity, file);
        Assert.All(sites, site => Assert.NotNull(again.Find(new Uri(site).Host)));
    });

    /// <summary>Of two open vaults each saves its own items' websites alone, and the lock of one leaves the other's known.</summary>
    [Fact]
    public Task Each_vault_saves_its_own_websites_and_a_lock_of_one_keeps_the_others() => HeadlessSession.On(() =>
    {
        const string gitlab = "https://gitlab.com";
        using var library = new FakeIconLibrary();
        using var one = new Saved(_github);
        using var two = new Saved(gitlab);
        using var first = one.Unlock();
        using var second = two.Unlock();
        using var icons = library.For(one.Preferences, first, second);
        Ask(library, icons, _github, gitlab);

        Assert.NotNull(first.FindSiteIcon("github.com"));
        Assert.Null(first.FindSiteIcon("gitlab.com"));
        Assert.NotNull(second.FindSiteIcon("gitlab.com"));
        Assert.Null(second.FindSiteIcon("github.com"));

        first.Lock(VaultLockReason.Manual);
        icons.Forget();
        Assert.True(first.LockFinished.Wait(_wait));
        Assert.Single(Shown(icons, gitlab));
        Assert.Empty(Shown(icons, _github));
    });

    [Fact]
    public Task A_new_password_deletes_the_file_and_the_icons_are_saved_again_under_the_new_key() => HeadlessSession.On(() =>
    {
        const string next = "a different horse entirely";
        using var saved = new Saved(_github);
        saved.UnlockAskAndLock(_github);

        using (var session = saved.Unlock())
        {
            var changed = session.ChangeAccess(TempVault.Password, new VaultAccessChange(true, AccessKeyfileChange.Keep), next, next);
            Assert.Equal(AccessChangeOutcome.Changed, changed.Outcome);
            Assert.False(File.Exists(saved.IconsPath));
            Assert.NotNull(session.FindSiteIcon("github.com"));
            session.Lock(VaultLockReason.Manual);
            Assert.True(session.LockFinished.Wait(_wait));
        }

        using var again = saved.Unlock(next);
        Assert.NotNull(again.FindSiteIcon("github.com"));
    });

    [Fact]
    public Task A_password_change_that_fails_leaves_nothing_counted_as_unsaved() => HeadlessSession.On(() =>
    {
        const string next = "a different horse entirely";
        using var saved = new Saved(_github);
        saved.UnlockAskAndLock(_github);
        using var session = saved.Unlock();
        session.Unlocked!.AddBeforeEachSave(_ => throw new VaultException("There is not enough space on the disk."));

        Assert.Throws<VaultException>(() => session.ChangeAccess(TempVault.Password, new VaultAccessChange(true, AccessKeyfileChange.Keep), next, next));

        Assert.Empty(session.Unsaved);
        Assert.False(session.HasUnsaved);
        Assert.True(File.Exists(saved.IconsPath));
    });

    /// <summary>The session answers with no saved icon from the lock itself on, while the lock still saves; once it has ended nothing keeps the vault or a website.</summary>
    [Fact]
    public Task A_lock_leaves_no_website_and_no_vault_in_memory() => HeadlessSession.On(() =>
    {
        using var saved = new Saved(_github);
        using var release = new ManualResetEventSlim();
        using var session = saved.Unlock();
        using var icons = saved.Library.For(saved.Preferences, session);
        saved.Ask(icons, _github);
        var kept = SavedOf(session);
        var vault = StallNextSave(session, release);
        Assert.NotNull(kept.Find("github.com"));

        session.Lock(VaultLockReason.Manual);
        Assert.Null(session.FindSiteIcon("github.com"));
        Assert.NotNull(kept.Find("github.com"));
        release.Set();
        Assert.True(session.LockFinished.Wait(_wait));

        Assert.Null(kept.Find("github.com"));
        SiteIconsTests.Until(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return !vault.IsAlive;
        });
    });

    /// <summary>The copy a merge puts in the vault's place takes the key to the file as the first one would.</summary>
    [Fact]
    public Task After_another_programs_save_is_merged_the_icons_are_still_saved() => HeadlessSession.On(async () =>
    {
        using var saved = new Saved(_github);
        using var vaults = saved.Serve();
        var session = vaults.InView.Session;
        using var icons = saved.Library.For(saved.Preferences, session);

        using (var other = ClaimedVault.Open(saved.Fixture.Path_, TempVault.Password))
        {
            other.AddEntry(new VaultEntry { Title = "theirs", Password = "example-password" });
            other.Save();
        }

        Assert.True((await Task.Run(() => session.Merge(), TestContext.Current.CancellationToken))?.Merged);
        saved.Ask(icons, _github);
        Assert.Equal(WriteOutcome.Saved, session.Write(vault => vault.AddTag(new EntryName(string.Empty, "item 0"), "edited"), added => added).Outcome);
        session.WriteSiteIcons();

        Assert.True(File.Exists(saved.IconsPath));
    });

    /// <summary>Its lock would otherwise save the icons after the file was deleted.</summary>
    [Fact]
    public Task A_vault_removed_from_the_list_saves_no_icons_as_it_locks() => HeadlessSession.On(() =>
    {
        using var saved = new Saved(_github);
        using var release = new ManualResetEventSlim();
        using var vaults = saved.Serve();
        var session = vaults.InView.Session;
        using var icons = saved.Library.For(saved.Preferences, session);
        saved.Ask(icons, _github);
        _ = StallNextSave(session, release);

        Assert.True(vaults.Remove(vaults.InView));
        release.Set();
        Assert.True(session.LockFinished.Wait(_wait));

        Assert.False(File.Exists(saved.IconsPath));
    });

    [Fact]
    public Task A_vault_forgotten_while_open_leaves_no_file() => HeadlessSession.On(() =>
    {
        using var saved = new Saved(_github);
        saved.UnlockAskAndLock(_github);
        using var session = saved.Unlock();
        using var icons = saved.Library.For(saved.Preferences, session);
        session.KeepSiteIcon("github.com", session.FindSiteIcon("github.com")!);

        session.ForgetSiteIcons();
        session.Lock(VaultLockReason.Manual);
        Assert.True(session.LockFinished.Wait(_wait));

        Assert.False(File.Exists(saved.IconsPath));
    });

    private static SavedSiteIcons SavedOf(AppVaultSession session) =>
        (SavedSiteIcons)typeof(AppVaultSession).GetField("_siteIcons", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(session)!;

    // Not inlined, so no caller's frame keeps the vault.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference StallNextSave(AppVaultSession session, ManualResetEventSlim release)
    {
        session.Unlocked!.AddBeforeEachSave(_ =>
        {
            release.Wait(_wait);
            return false;
        });
        return new WeakReference(session.Unlocked);
    }

    private static List<Geometry?> Shown(SiteIcons icons, string address)
    {
        List<Geometry?> shown = [];
        icons.Show(address, shown.Add);
        return shown;
    }

    private static void Ask(FakeIconLibrary library, SiteIcons icons, params string[] addresses)
    {
        var shown = addresses.Select(address => Shown(icons, address)).ToList();
        library.Clock.Advance(SiteIcons.Settled);
        SiteIconsTests.Until(() => shown.All(calls => calls.Count == 1));
    }

    /// <summary>A vault whose items have some websites, in a home of its own.</summary>
    private sealed class Saved : IDisposable
    {
        internal Saved(params string[] addresses)
        {
            Preferences = new DesktopPreferences(Fixture.Home);
            using var vault = ClaimedVault.Open(Fixture.Path_, TempVault.Password);

            for (var i = 0; i < addresses.Length; i++)
            {
                vault.AddEntry(new VaultEntry { Title = $"item {i}", Password = $"example-password-{i}", Url = addresses[i] });
            }

            vault.Save();
        }

        internal TempVault Fixture { get; } = new();

        internal FakeIconLibrary Library { get; } = new();

        internal DesktopPreferences Preferences { get; }

        internal ManualClock Clock { get; } = new(AppClock.Start);

        internal VaultIdentity Identity => VaultIdentity.Of(Fixture.Home, Fixture.Path_);

        internal string IconsPath => KeypasteHome.SiteIconsPath(Fixture.Home, Identity);

        internal AppVaultSession Unlock(string password = TempVault.Password)
        {
            var session = new AppVaultSession(CheapKeyDerivation.Policy, Clock, home: Fixture.Home);
            using var secret = TempVault.Secret(password);
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(Fixture.Path_, secret.Value));
            return session;
        }

        /// <summary>The vault unlocked as the app holds it, its owner serving it.</summary>
        internal OpenVaults Serve()
        {
            AppVaultSession NewSession() => new(CheapKeyDerivation.Policy, Clock, home: Fixture.Home);
#pragma warning disable CA2000 // The open vaults own the session and the authority.
            var vaults = new OpenVaults(NewSession(), NewSession, (_, opened) => new AppAuthority(opened, approverOverride: null, () => new NobodyToAsk()));
#pragma warning restore CA2000
            using var secret = TempVault.Secret(TempVault.Password);
            Assert.Equal(UnlockOutcome.Opened, vaults.InView.Session.TryUnlock(Fixture.Path_, secret.Value));
            return vaults;
        }

        internal void Ask(SiteIcons icons, params string[] addresses) => SavedSiteIconsTests.Ask(Library, icons, addresses);

        /// <summary>One unlock that shows these websites and locks.</summary>
        /// <returns>How many times the lock saved the vault.</returns>
        internal int UnlockAskAndLock(params string[] addresses)
        {
            using var session = Unlock();
            using var icons = Library.For(Preferences, session);
            Ask(icons, addresses);
            var saves = 0;
            session.Unlocked!.AddBeforeEachSave(_ =>
            {
                saves++;
                return false;
            });
            session.Lock(VaultLockReason.Manual);
            Assert.True(session.LockFinished.Wait(_wait));
            return saves;
        }

        public void Dispose()
        {
            Library.Dispose();
            Fixture.Dispose();
        }
    }
}
