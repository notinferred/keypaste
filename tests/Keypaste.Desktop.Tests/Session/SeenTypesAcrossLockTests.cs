using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A field type the app saw is written under the seal when the vault locks, so a looser type another program or a synced copy writes while
/// keypaste is closed keeps the stricter one at the next unlock.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SeenTypesAcrossLockTests : IDisposable
{
    private const string _master = "seen-types-master";
    private static readonly EntryName _item = new(string.Empty, "deploy");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-seen-types-").FullName;
    private readonly string _home;
    private readonly string _vaultPath;

    public SeenTypesAcrossLockTests()
    {
        _home = Directory.CreateDirectory(Path.Combine(_directory, "home")).FullName;
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using var vault = ClaimedVault.Create(_vaultPath, _master);
        vault.CreateEntry(new VaultEntry { Title = _item.Title }, [new FieldWrite("TOKEN", "SENTINEL-SEEN-TOKEN", Protect: false, FieldType.Secret)], []);
        vault.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_secret_seen_before_a_lock_stays_a_secret_when_another_program_makes_it_text()
    {
        using (var first = new UnlockedScreens(_vaultPath, _master, home: _home))
        {
            Assert.Equal(FieldType.Secret, first.Vault.TypeOfCustom(_item, "TOKEN"));
            first.Session.Lock(VaultLockReason.Manual);
        }

        var rules = Core.Agents.AgentRulesFile.For(_home, Core.Home.VaultIdentity.Of(_home, _vaultPath));
        Assert.True(File.Exists(rules.Path), "the lock wrote no rules file");
        Assert.Contains("[[types]]", File.ReadAllText(rules.Path), StringComparison.Ordinal);

        using (var elsewhere = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.Equal(ItemEditOutcome.Edited, elsewhere.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("TOKEN", "TOKEN", Type: FieldType.Text)] }).Outcome);
            elsewhere.Save();
            Assert.Equal(FieldType.Text, elsewhere.Fields(_item)!.Single().Type);
        }

        using var second = new UnlockedScreens(_vaultPath, _master, home: _home);

        Assert.Equal(FieldType.Secret, second.Vault.TypeOfCustom(_item, "TOKEN"));
    }

    /// <summary>A type set on an item is no change to the agent rules, so rules edited outside keypaste stay ignored and as they are, and the person is told the type was not recorded.</summary>
    [Fact]
    public void A_type_set_while_the_rules_are_ignored_leaves_them()
    {
        using var screens = new UnlockedScreens(_vaultPath, _master, home: _home);
        var rules = Core.Agents.AgentRulesFile.For(_home, Core.Home.VaultIdentity.Of(_home, _vaultPath));
        Assert.Null(screens.Session.ConfirmTypes(_item, [("TOKEN", FieldType.Secret)]));
        Assert.True(rules.TryRead(out var held, out var problem), problem);
        Assert.True(rules.TryWrite(held.Connecting("claude-code"), seal: null, out problem), problem);
        var edited = File.ReadAllText(rules.Path);

        var told = screens.Session.ConfirmTypes(_item, [("TOKEN", FieldType.Text)]);

        Assert.Contains(Core.Agents.SealedAgentRules.IgnoredText, told, StringComparison.Ordinal);
        Assert.Equal(edited, File.ReadAllText(rules.Path));
    }

    /// <summary>What a tool may do until keypaste locks outlasts a type set on a field, and ends at the lock.</summary>
    [Fact]
    public async Task A_type_set_on_a_field_leaves_what_is_allowed_until_lock()
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _home);
        using var authority = new AppAuthority(session, null, () => new UnlockedScreens.NobodyAnswers());
        Unlock();
        var linked = session.ReadAccess(session.Unlocked!)!;
        AccessSentence untilLock = new(AccessStatement.NewId(), Who.Agent(TempVault.Agent), AccessActions.Use, new AccessPlace { Vault = linked.Vault }, null, AccessRule.Allow) { End = AccessEnd.AtLock };
        var said = authority.ChangeRules(TempVault.Agent, rules => rules with { Agents = [TestRules.Theirs(TempVault.Agent)], Sentences = linked.With(untilLock) });
        Assert.True(said.Changed, said.Reason);

        Assert.Null(session.ConfirmTypes(_item, [("TOKEN", FieldType.Secret)]));

        Assert.Equal([TempVault.Agent], Holders());
        Assert.Null(session.ConfirmTypes(_item, [("OTHER", FieldType.Date)]));
        Assert.Equal([TempVault.Agent], Holders());

        session.Lock(VaultLockReason.Manual);
        await session.LockFinished.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Unlock();
        Assert.Empty(Holders());

        void Unlock()
        {
            using var secret = TempVault.Secret(_master);
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(_vaultPath, secret.Value));
        }

        IReadOnlyList<string> Holders() => Core.Agents.AccessUntilLock.Holders(authority.TryRules(out var rules, out _) ? rules : Core.Agents.AgentRules.Defaults);
    }

    /// <summary>A screen that reads the agent rules while the app saves a change to them gets the rules last kept, not the defaults of a file and a count that don't belong together.</summary>
    [Fact]
    public void A_screen_reading_during_a_change_gets_the_rules_last_kept()
    {
        using var screens = new UnlockedScreens(_vaultPath, _master, home: _home);
        Assert.Null(screens.Session.ConfirmTypes(_item, [("TOKEN", FieldType.Secret)]));
        List<(FieldType? Type, bool Full)> during = [];

        // Raised once the vault has counted the change and before the file holds it.
        screens.Vault.Saved += (_, _) =>
        {
            var rules = screens.Session.ReadAgentRules(screens.Vault);
            during.Add((rules.ConfirmedFor(screens.Vault.EntryUuid(_item)!, "OTHER"), rules.RecordsFull));
        };
        Assert.Null(screens.Session.ConfirmTypes(_item, [("OTHER", FieldType.Date)]));

        Assert.Equal([(null, false)], during);
        Assert.Equal(FieldType.Date, screens.Session.ReadAgentRules(screens.Vault).ConfirmedFor(screens.Vault.EntryUuid(_item)!, "OTHER"));
    }
}
