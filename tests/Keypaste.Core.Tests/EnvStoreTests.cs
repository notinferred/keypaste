using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Where a project's keys are written and removed: on the entries tagged into the
/// environment, never on an untagged entry under <c>env/&lt;project&gt;</c>.
/// </summary>
/// <remarks>
/// The tests that matter most here are the ones covering input keypaste would never produce
/// itself. Every one of them describes something a user can do in KeePassXC — an untagged entry
/// titled like a key, two entries holding one key, an untagged home entry — and keypaste has to
/// have an answer for each that does not involve pretending the file says something other than
/// what it says (SECURITY.md law 14).
/// </remarks>
[Trait("Level", "Integration")]
public sealed class EnvStoreTests : IDisposable
{
    internal const string MasterPassword = "correct horse battery staple";

    private static readonly EntryName _home = new("env/billing", ".env");
    private static readonly EntryName _stripe = new("services", "Stripe");

    private readonly string _directory;

    public EnvStoreTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-env-tests-").FullName;
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void HomeEntry_IsDotEnvForDev_AndDotEnvDotNameForAnother()
    {
        Assert.Equal(new EntryName("env/billing", ".env"), EnvStore.HomeEntry("billing", "dev"));
        Assert.Equal(new EntryName("env/billing", ".env.staging"), EnvStore.HomeEntry("billing", "staging"));
    }

    [Fact]
    public void Set_ANewKey_CreatesTheHomeEntryTagged_HoldingItProtected_WithNoRevision_AndSurvivesAReopen()
    {
        var path = NewVaultPath();

        using (var vault = ClaimedVault.Create(path, MasterPassword))
        {
            var plan = new EnvStore(vault).Set("billing", "dev", "DATABASE_URL", "postgres://x");

            Assert.Null(plan.Refusal);
            Assert.True(plan.CreatesHome);
            Assert.Equal(new EnvKeyWrite("DATABASE_URL", EnvWriteChange.New, _home, "DATABASE_URL"), Assert.Single(plan.Keys));
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);

        Assert.Equal(["env:billing"], reopened.Tags(_home));
        Assert.Equal([new EntryField("DATABASE_URL", IsProtected: true, IsReadOnly: false)], reopened.Fields(_home));
        Assert.Equal("postgres://x", reopened.ReadField(_home, "DATABASE_URL"), StringComparer.Ordinal);
        Assert.Equal(0, HistoryCount(reopened, _home));
        Assert.Null(reopened.Find(new EntryName("env/billing", "DATABASE_URL")));

        var resolved = EnvResolution.Resolve(reopened, "billing", TimeProvider.System);
        Assert.Equal([new EnvVariable("DATABASE_URL", "postgres://x")], resolved.Variables);
        Assert.Equal([new EnvSource("DATABASE_URL", _home, "DATABASE_URL")], resolved.Sources);
    }

    [Fact]
    public void Set_ANewKeyInAnotherEnvironment_GoesOnThatEnvironmentsOwnHomeEntry()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var plan = new EnvStore(vault).Set("billing", "staging", "DATABASE_URL", "staging-db");

        var home = new EntryName("env/billing", ".env.staging");
        Assert.Equal(home, Assert.Single(plan.Keys).Entry);
        Assert.Equal(["env:billing:staging"], vault.Tags(home));
        Assert.DoesNotContain("env/billing/staging", vault.ReadGroupPaths());
        Assert.Empty(EnvResolution.List(vault, "billing", "dev").Variables);
        Assert.Equal([new EnvVariable("DATABASE_URL", "staging-db")], EnvResolution.List(vault, "billing", "staging").Variables);
    }

    [Fact]
    public void Set_ASecondNewKey_GoesOnTheExistingHomeEntry_AsOneRevision()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var store = new EnvStore(vault);
        store.Set("billing", "dev", "FIRST", "1");

        var plan = store.Set("billing", "dev", "SECOND", "2");

        Assert.False(plan.CreatesHome);
        Assert.Equal(["FIRST", "SECOND"], vault.Fields(_home)!.Select(field => field.Name));
        Assert.Equal(1, HistoryCount(vault, _home));
    }

    [Fact]
    public void Set_AKeyATaggedEntryHolds_UpdatesItThere_Protected_AsOneRevision()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        Tagged(vault, _stripe, ["env:billing"], ("STRIPE_KEY", "first", false));
        var before = HistoryCount(vault, _stripe);

        var plan = new EnvStore(vault).Set("billing", "dev", "STRIPE_KEY", "second");

        Assert.Equal(new EnvKeyWrite("STRIPE_KEY", EnvWriteChange.Replaces, _stripe, "STRIPE_KEY"), Assert.Single(plan.Keys));
        Assert.Equal("second", vault.ReadField(_stripe, "STRIPE_KEY"), StringComparer.Ordinal);
        Assert.True(vault.Fields(_stripe)!.Single().IsProtected);
        Assert.Equal(before + 1, HistoryCount(vault, _stripe));
        Assert.Null(vault.Find(_home));
    }

    /// <summary>
    /// An untagged entry under <c>env/&lt;project&gt;</c> titled like the key is no variable,
    /// so the key is new to the environment and the entry is left as it was.
    /// </summary>
    [Fact]
    public void Set_AKeyAnUntaggedEntryUnderEnvIsTitled_GoesOnTheHomeEntry_AndLeavesThatEntryAlone()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var token = new EntryName("env/billing", "TOKEN");
        vault.AddEntry(new VaultEntry { GroupPath = token.GroupPath, Title = token.Title, Password = "first" });

        var plan = new EnvStore(vault).Set("billing", "dev", "TOKEN", "second");

        Assert.Equal(new EnvKeyWrite("TOKEN", EnvWriteChange.New, _home, "TOKEN"), Assert.Single(plan.Keys));
        Assert.Equal("second", vault.ReadField(_home, "TOKEN"), StringComparer.Ordinal);
        Assert.Equal("first", vault.Find(token)?.Password, StringComparer.Ordinal);
        Assert.Equal(0, HistoryCount(vault, token));
    }

    /// <summary>
    /// A value identical to the one stored is not written, so a set or an import re-run after one
    /// edit does not burn through the ten history items the format keeps.
    /// </summary>
    [Fact]
    public void Set_WithTheValueItAlreadyHas_WritesNothing()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var store = new EnvStore(vault);
        store.Set("billing", "dev", "TOKEN", "same");
        vault.Save();

        var plan = store.Set("billing", "dev", "TOKEN", "same");

        Assert.Equal(EnvWriteChange.Unchanged, Assert.Single(plan.Keys).Change);
        Assert.False(plan.WritesAnything);
        Assert.Equal(0, HistoryCount(vault, _home));
        Assert.Equal(SavedRead.Current, vault.ReadSaved(out _));
    }

    [Fact]
    public void Set_WithAnEntry_PutsANewKeyOnThatTaggedEntry()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        Tagged(vault, _stripe, ["env:billing"]);

        var plan = new EnvStore(vault).Set("billing", "dev", "WEBHOOK_SECRET", "whsec", _stripe);

        Assert.Equal(new EnvKeyWrite("WEBHOOK_SECRET", EnvWriteChange.New, _stripe, "WEBHOOK_SECRET"), Assert.Single(plan.Keys));
        Assert.Equal("whsec", vault.ReadField(_stripe, "WEBHOOK_SECRET"), StringComparer.Ordinal);
        Assert.Null(vault.Find(_home));
    }

    [Fact]
    public void Set_WithAnEntryNotInTheEnvironment_IsRefused_AndWritesNothing()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        Tagged(vault, _stripe, ["env:billing:prod"]);
        vault.Save();

        var untagged = new EnvStore(vault).Set("billing", "dev", "WEBHOOK_SECRET", "whsec", _stripe);
        var missing = new EnvStore(vault).Set("billing", "dev", "WEBHOOK_SECRET", "whsec", new EntryName("services", "Absent"));

        Assert.Equal("services/Stripe is not in 'billing/dev'; tag it into the stage first", untagged.Refusal);
        Assert.Equal("there is no item services/Absent", missing.Refusal);
        Assert.Equal(SavedRead.Current, vault.ReadSaved(out _));
    }

    [Fact]
    public void Set_AKeyOnTwoEntries_IsRefusedNamingBoth_UnlessTheEntryIsNamed()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var twin = new EntryName("services", "Twin");
        Tagged(vault, _stripe, ["env:billing"], ("STRIPE_KEY", "one", true));
        Tagged(vault, twin, ["env:billing"], ("STRIPE_KEY", "two", true));
        var store = new EnvStore(vault);

        Assert.Equal(
            "STRIPE_KEY is on more than one item (services/Stripe, services/Twin); name the one to write",
            store.Set("billing", "dev", "STRIPE_KEY", "three").Refusal);

        Assert.Null(store.Set("billing", "dev", "STRIPE_KEY", "three", twin).Refusal);
        Assert.Equal("one", vault.ReadField(_stripe, "STRIPE_KEY"), StringComparer.Ordinal);
        Assert.Equal("three", vault.ReadField(twin, "STRIPE_KEY"), StringComparer.Ordinal);
    }

    [Fact]
    public void Set_WithAnEntry_StillUpdatesAKeyOneOtherEntryHoldsWhereItLives()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var other = new EntryName("services", "Other");
        Tagged(vault, _stripe, ["env:billing"], ("STRIPE_KEY", "one", true));
        Tagged(vault, other, ["env:billing"]);

        var plan = new EnvStore(vault).Set("billing", "dev", "STRIPE_KEY", "two", other);

        Assert.Equal(new EnvKeyWrite("STRIPE_KEY", EnvWriteChange.Replaces, _stripe, "STRIPE_KEY"), Assert.Single(plan.Keys));
        Assert.Equal("two", vault.ReadField(_stripe, "STRIPE_KEY"), StringComparer.Ordinal);
        Assert.Null(vault.ReadField(other, "STRIPE_KEY"));
    }

    /// <summary>
    /// A new key must be a field a project releases, and the project and environment
    /// names a tag can hold. Each of these would otherwise be written and then never reach a child.
    /// </summary>
    [Theory]
    [InlineData("billing", "dev", "kpxc_x")]
    [InlineData("billing", "dev", "password")]
    [InlineData("billing", "dev", "KPXC_X")]
    [InlineData("billing", "dev", "URL")]
    [InlineData("billing", "dev", "PASSWORD")]
    [InlineData("billing", "dev", "WITH-DASH")]
    [InlineData("billing", "dev", "2LEADING_DIGIT")]
    [InlineData("billing", "dev", "")]
    [InlineData("", "dev", "TOKEN")]
    [InlineData("a/b", "dev", "TOKEN")]
    [InlineData("bill:ing", "dev", "TOKEN")]
    [InlineData(" billing", "dev", "TOKEN")]
    [InlineData("billing", "Staging", "TOKEN")]
    public void Set_RefusesWhatNoProjectCouldRelease(string project, string environment, string key)
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);

        var plan = new EnvStore(vault).Set(project, environment, key, "value");

        Assert.False(string.IsNullOrEmpty(plan.Refusal));
        Assert.Empty(vault.ReadEntries());
    }

    /// <summary>
    /// <c>PATH</c> and <c>Path</c> are two variables on Linux and one on Windows. Allowing both
    /// into an environment would make the injected set depend on which machine ran the command.
    /// </summary>
    [Fact]
    public void Set_RefusesAKeyDifferingOnlyInCaseFromOneTheEnvironmentHas()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        ProjectVariables.Set(vault, "billing", "TOKEN", "first");

        var plan = new EnvStore(vault).Set("billing", "dev", "Token", "second");

        Assert.Equal("'billing/dev' already has 'TOKEN', which differs from 'Token' only in case (env/billing/.env)", plan.Refusal);
        Assert.Equal(["TOKEN"], vault.Fields(_home)!.Select(field => field.Name));
    }

    [Fact]
    public void CaseCollision_IsCheckedWithinTheEnvironment()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var store = new EnvStore(vault);
        store.Set("acme-api", "dev", "TOKEN", "dev");

        Assert.Null(store.Set("acme-api", "staging", "TOKEN_TWO", "staging").Refusal);
        Assert.Contains("only in case", store.Set("acme-api", "staging", "Token_Two", "x").Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void Set_AHomeEntryNotTaggedIntoTheEnvironment_IsRefusedNamingIt()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        vault.AddEntry(new VaultEntry { GroupPath = "env/billing", Title = ".env", Password = "kept" });
        vault.AddEntry(new VaultEntry { GroupPath = "env/billing", Title = ".env.staging" });
        Assert.True(vault.AddTag(new EntryName("env/billing", ".env.staging"), "env:other:staging"));
        vault.Save();
        var store = new EnvStore(vault);

        Assert.Equal("env/billing/.env is not tagged env:billing; tag it into 'billing/dev' or rename it", store.Set("billing", "dev", "NEW_KEY", "v").Refusal);
        Assert.Equal(
            "env/billing/.env.staging is not tagged env:billing:staging; tag it into 'billing/staging' or rename it",
            store.Set("billing", "staging", "NEW_KEY", "v").Refusal);
        Assert.Equal(SavedRead.Current, vault.ReadSaved(out _));
    }

    /// <summary>
    /// An entry titled <c>billing/.env</c> sitting directly in <c>env</c> shares the path of the home
    /// entry <c>env/billing/.env</c>, so a set could write the project's secret into an entry outside
    /// the project and report success.
    /// </summary>
    [Fact]
    public void Set_UpdatesTheProjectsOwnEntry_NotAnEntryWhosePathCollidesWithIt()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        ProjectVariables.Set(vault, "billing", "TOKEN", "mine");
        vault.AddEntry(new VaultEntry { Title = "billing/.env", Password = "foreign", GroupPath = "env" });

        var plan = new EnvStore(vault).Set("billing", "dev", "TOKEN", "rotated");

        Assert.Equal(EnvWriteChange.Replaces, Assert.Single(plan.Keys).Change);
        Assert.Equal("rotated", vault.ReadField(_home, "TOKEN"), StringComparer.Ordinal);
        Assert.Null(vault.ReadField(new EntryName("env", "billing/.env"), "TOKEN"));
        Assert.Equal("foreign", vault.Find(new EntryName("env", "billing/.env"))?.Password, StringComparer.Ordinal);
    }

    [Fact]
    public void Set_AllowsAnEmptyValue()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);

        Assert.Null(new EnvStore(vault).Set("billing", "dev", "OPTIONAL", string.Empty).Refusal);
        Assert.Equal(string.Empty, vault.ReadField(_home, "OPTIONAL"), StringComparer.Ordinal);
    }

    /// <summary>One plan touching three entries costs each one revision, and a created home entry none.</summary>
    [Fact]
    public void TryApply_WritesEachEntryOnce()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var database = new EntryName("services", "Database");
        Tagged(vault, _stripe, ["env:billing"], ("STRIPE_KEY", "s1", true), ("STRIPE_WEBHOOK", "w1", true));
        Tagged(vault, database, ["env:billing"], ("DATABASE_URL", "d1", true));
        var stripeBefore = HistoryCount(vault, _stripe);
        var databaseBefore = HistoryCount(vault, database);
        var store = new EnvStore(vault);

        var plan = store.Plan(
            "billing",
            "dev",
            [new("STRIPE_KEY", "s2"), new("STRIPE_WEBHOOK", "w2"), new("DATABASE_URL", "d1"), new("NEW_ONE", "n"), new("NEW_TWO", "m")]);

        Assert.Equal(["NEW_ONE", "NEW_TWO"], plan.Created);
        Assert.Equal(["STRIPE_KEY", "STRIPE_WEBHOOK"], plan.Updated);
        Assert.Equal(1, plan.Unchanged);
        Assert.True(store.TryApply(plan, out var rejection), rejection);

        Assert.Equal(stripeBefore + 1, HistoryCount(vault, _stripe));
        Assert.Equal(databaseBefore, HistoryCount(vault, database));
        Assert.Equal(0, HistoryCount(vault, _home));
        Assert.Equal(["NEW_ONE", "NEW_TWO"], vault.Fields(_home)!.Select(field => field.Name));
    }

    [Fact]
    public void Remove_AField_TakesItOffItsEntry_AndHistoryKeepsIt()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var store = new EnvStore(vault);
        store.Set("billing", "dev", "TOKEN", "first");
        store.Set("billing", "dev", "OTHER", "kept");

        var removal = store.Remove("billing", "dev", "TOKEN");

        Assert.Equal(new EnvRemoval(EnvRemoveOutcome.FieldRemoved, new EnvSource("TOKEN", _home, "TOKEN"), string.Empty), removal);
        Assert.Equal(["OTHER"], vault.Fields(_home)!.Select(field => field.Name));
        Assert.Empty(vault.ReadRecycled());

        Assert.True(vault.RestoreRevision(_home, 0));
        Assert.Equal("first", vault.ReadField(_home, "TOKEN"), StringComparer.Ordinal);
    }

    [Fact]
    public void Remove_AKeyOnlyAnUntaggedEntryUnderEnvIsTitled_MatchesNothing_AndLeavesThatEntry()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var token = new EntryName("env/billing", "TOKEN");
        ProjectVariables.Set(vault, "billing", "OTHER", "kept");
        vault.AddEntry(new VaultEntry { GroupPath = token.GroupPath, Title = token.Title, Password = "untouched" });

        var removal = new EnvStore(vault).Remove("billing", "dev", "TOKEN");

        Assert.Equal(EnvRemoveOutcome.NothingMatched, removal.Outcome);
        Assert.Equal("untouched", vault.Find(token)?.Password, StringComparer.Ordinal);
        Assert.Empty(vault.ReadRecycled());
    }

    [Fact]
    public void Remove_AKeyOnTwoEntries_TakesItOnlyFromTheEntryNamed()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var twin = new EntryName("services", "Twin");
        Tagged(vault, _stripe, ["env:billing"], ("STRIPE_KEY", "one", true));
        Tagged(vault, twin, ["env:billing"], ("STRIPE_KEY", "two", true));
        var store = new EnvStore(vault);

        Assert.Equal(EnvRemoveOutcome.Ambiguous, store.Remove("billing", "dev", "STRIPE_KEY").Outcome);
        Assert.Equal(EnvRemoveOutcome.FieldRemoved, store.Remove("billing", "dev", "STRIPE_KEY", twin).Outcome);
        Assert.Equal("one", vault.ReadField(_stripe, "STRIPE_KEY"), StringComparer.Ordinal);
        Assert.Null(vault.ReadField(twin, "STRIPE_KEY"));
    }

    [Fact]
    public void Remove_MatchesNothing_WhenTheKeyProjectOrEnvironmentIsAbsent()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var store = new EnvStore(vault);
        store.Set("billing", "dev", "TOKEN", "first");

        Assert.Equal(EnvRemoveOutcome.NothingMatched, store.Remove("billing", "dev", "NOT_THERE").Outcome);
        Assert.Equal(EnvRemoveOutcome.NothingMatched, store.Remove("no-such-project", "dev", "TOKEN").Outcome);
        Assert.Equal(EnvRemoveOutcome.NothingMatched, store.Remove("billing", "qa", "TOKEN").Outcome);
        Assert.Equal(EnvRemoveOutcome.NothingMatched, store.Remove("billing", "Prod", "TOKEN").Outcome);
        Assert.Equal(["TOKEN"], vault.Fields(_home)!.Select(field => field.Name));
    }

    /// <summary>
    /// The home entry keeps its tag when its last key is removed, so the project still exists, and
    /// saying so is what lets <c>env ls</c> tell "no variables yet" apart from "no such project".
    /// </summary>
    [Fact]
    public void Remove_TheLastKey_LeavesTheProjectWithAnEmptyEnvironment()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var store = new EnvStore(vault);
        store.Set("billing", "dev", "TOKEN", "v");

        Assert.Equal(EnvRemoveOutcome.FieldRemoved, store.Remove("billing", "dev", "TOKEN").Outcome);

        var listing = EnvResolution.List(vault, "billing", "dev");
        Assert.Equal(EnvOutcome.Resolved, listing.Outcome);
        Assert.Empty(listing.Variables);
        Assert.Equal(["billing"], ProjectCatalog.Read(vault).Projects.Select(project => project.Name));
    }

    [Fact]
    public void HomeFor_AnEmptyVault_CreatesTheConventionalHome()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);

        Assert.Equal(new EnvHome(_home, Creates: true), new EnvStore(vault).HomeFor("billing", "dev"));
        Assert.Equal(new EnvHome(new EntryName("env/billing", ".env.staging"), Creates: true), new EnvStore(vault).HomeFor("billing", "staging"));
    }

    [Fact]
    public void HomeFor_UsesTheTaggedHome()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        ProjectVariables.Set(vault, "billing", "TOKEN", "t");

        Assert.Equal(new EnvHome(_home, Creates: false), new EnvStore(vault).HomeFor("billing", "dev"));
    }

    [Fact]
    public void HomeFor_AnUntaggedHome_FallsBackToAnItemInTheProjectsGroupTaggedIntoTheStage()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        vault.AddEntry(new VaultEntry { GroupPath = "env/billing", Title = ".env", Password = "kept" });
        var shared = new EntryName("env/billing", "shared");
        Tagged(vault, shared, ["env:billing", "env:billing:staging"]);
        Tagged(vault, _stripe, ["env:billing"]);

        Assert.Equal(new EnvHome(shared, Creates: false), new EnvStore(vault).HomeFor("billing", "dev"));
    }

    [Fact]
    public void HomeFor_AnUntaggedHomeAndNoTaggedItemInTheGroup_CreatesTheFirstFreeTitle()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        vault.AddEntry(new VaultEntry { GroupPath = "env/billing", Title = ".env", Password = "kept" });
        vault.AddEntry(new VaultEntry { GroupPath = "env/billing", Title = ".env (2)", Password = "kept too" });
        Tagged(vault, _stripe, ["env:billing"]);

        Assert.Equal(new EnvHome(new EntryName("env/billing", ".env (3)"), Creates: true), new EnvStore(vault).HomeFor("billing", "dev"));
    }

    [Fact]
    public void HomeFor_ATaggedHomeSharingItsNameWithAnotherItem_IsNotWrittenByName()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        Tagged(vault, _home, ["env:billing"]);
        vault.AddEntry(new VaultEntry { GroupPath = _home.GroupPath, Title = _home.Title, Password = "someone else's" });

        Assert.Equal(new EnvHome(new EntryName("env/billing", ".env (2)"), Creates: true), new EnvStore(vault).HomeFor("billing", "dev"));
    }

    /// <summary>Where <see cref="Set_AHomeEntryNotTaggedIntoTheEnvironment_IsRefusedNamingIt"/> refuses, a write at home goes on a new tagged item and leaves the untagged one alone.</summary>
    [Fact]
    public void PlanAtHome_AnUntaggedHome_WritesANewTaggedItem_AndLeavesTheUntaggedOneAlone()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        vault.AddEntry(new VaultEntry { GroupPath = "env/billing", Title = ".env", Password = "kept" });
        var store = new EnvStore(vault);
        var created = new EntryName("env/billing", ".env (2)");

        var plan = store.PlanAtHome("billing", "dev", [new("NEW_KEY", "v")]);

        Assert.Null(plan.Refusal);
        Assert.True(plan.CreatesHome);
        Assert.Equal(created, plan.Home);
        Assert.Equal(new EnvKeyWrite("NEW_KEY", EnvWriteChange.New, created, "NEW_KEY"), Assert.Single(plan.Keys));
        Assert.True(store.TryApply(plan, out var rejection), rejection);

        Assert.Equal(["env:billing"], vault.Tags(created));
        Assert.Equal("v", vault.ReadField(created, "NEW_KEY"), StringComparer.Ordinal);
        Assert.Null(vault.ReadField(_home, "NEW_KEY"));
        Assert.Equal("kept", vault.Find(_home)?.Password, StringComparer.Ordinal);
    }

    [Fact]
    public void PlanAtHome_SaysWhichOtherStagesAKeyChanges()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        Tagged(vault, _stripe, ["env:billing", "env:billing:staging", "env:shop:dev"], ("STRIPE_KEY", "s1", true));
        var shared = new EntryName("env/billing", "shared");
        Tagged(vault, shared, ["env:billing:staging", "env:billing"]);

        var plan = new EnvStore(vault).PlanAtHome("billing", "dev", [new("STRIPE_KEY", "s2"), new("FRESH", "f")]);

        Assert.Null(plan.Refusal);
        Assert.False(plan.CreatesHome);
        Assert.Equal(
            [
                new EnvKeyWrite("FRESH", EnvWriteChange.New, shared, "FRESH") { AlsoIn = [new("billing", "staging")] },
                new EnvKeyWrite("STRIPE_KEY", EnvWriteChange.Replaces, _stripe, "STRIPE_KEY") { AlsoIn = [new("billing", "staging"), new("shop", "dev")] },
            ],
            plan.Keys);
    }

    [Fact]
    public void Plan_AKeyOnASharedItem_SaysWhichOtherStagesItChanges()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        Tagged(vault, _stripe, ["env:billing:staging", "env:billing"], ("STRIPE_KEY", "s1", true));

        var key = Assert.Single(new EnvStore(vault).Plan("billing", "staging", [new("STRIPE_KEY", "s2")]).Keys);

        Assert.Equal([new ProjectMembership("billing", "dev")], key.AlsoIn);
    }

    /// <summary>
    /// A project's own item, which keypaste creates under env/&lt;project&gt;, holds only variables, so a lower-case name there is
    /// one; a login tagged into the stage keeps its ordinary fields out of the environment, so only its capitals count.
    /// </summary>
    [Fact]
    public void A_lower_case_name_is_a_variable_on_the_stages_home_and_not_on_a_tagged_login()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = "login" });
        Assert.True(vault.SetFields(_stripe, [new FieldWrite("STRIPE_KEY", "sk"), new FieldWrite("region", "eu", Protect: false)]));
        Assert.True(vault.AddTag(_stripe, "env:billing"));
        var store = new EnvStore(vault);

        var home = store.PlanAtHome("billing", "dev", [new("api_url", "https://api"), new("_private", "p")]);
        Assert.Null(home.Refusal);
        Assert.True(store.TryApply(home, out var rejection), rejection);
        vault.Save();

        Assert.Equal(
            [new EnvVariable("STRIPE_KEY", "sk"), new EnvVariable("_private", "p"), new EnvVariable("api_url", "https://api")],
            EnvResolution.Resolve(vault, "billing", TimeProvider.System).Variables);

        var onLogin = store.Plan("billing", "dev", [new("token", "t")], _stripe);
        Assert.Equal(
            "'token' cannot be a variable on this item: outside the environment's own items, a variable is a field named with capital letters, digits and '_', starting with a letter and not with KPEX_, KPXC_ or KP2A_",
            onLogin.Refusal);
        Assert.Null(vault.ReadField(_stripe, "token"));

        // Still refused at home: a standard field's name and KeePassXC's prefixes, in any case.
        foreach (var name in new[] { "password", "kpxc_note", "Kp2a_x" })
        {
            Assert.NotNull(store.PlanAtHome("billing", "dev", [new(name, "x")]).Refusal);
        }
    }

    /// <summary>Two names differing only in case are one variable on Windows and two on Linux, so a set holding both is never released.</summary>
    [Fact]
    public void A_set_holding_names_differing_only_in_case_is_refused_naming_both()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = "login" });
        Assert.True(vault.SetFields(_stripe, [new FieldWrite("API_URL", "upper")]));
        Assert.True(vault.AddTag(_stripe, "env:billing"));
        vault.AddEntry(new VaultEntry { GroupPath = _home.GroupPath, Title = _home.Title });
        Assert.True(vault.SetFields(_home, [new FieldWrite("api_url", "lower")]));
        Assert.True(vault.AddTag(_home, "env:billing"));
        vault.Save();

        var resolved = EnvResolution.Resolve(vault, "billing", TimeProvider.System);

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Equal(["API_URL", "api_url"], resolved.Problems.Select(problem => problem.Key).Order(StringComparer.Ordinal));
        Assert.All(resolved.Problems, problem => Assert.Contains("differs only in case", problem.Reason, StringComparison.Ordinal));
        Assert.Empty(resolved.Variables);
    }

    private string NewVaultPath()
    {
        return System.IO.Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".kdbx");
    }

    /// <summary>History items on one entry, or -1 when no entry answers to that name.</summary>
    private static int HistoryCount(Vault vault, EntryName name)
    {
        return vault.ReadHistory(name)?.Count ?? -1;
    }

    /// <summary>An ordinary entry carrying tags and fields, as KeePassXC would hold one.</summary>
    private static void Tagged(Vault vault, EntryName name, string[] tags, params (string Name, string Value, bool Protect)[] fields)
    {
        vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title, Password = "login" });

        if (fields.Length > 0)
        {
            Assert.True(vault.SetFields(name, [.. fields.Select(field => new FieldWrite(field.Name, field.Value, field.Protect))]));
        }

        foreach (var tag in tags)
        {
            Assert.True(vault.AddTag(name, tag));
        }
    }
}
