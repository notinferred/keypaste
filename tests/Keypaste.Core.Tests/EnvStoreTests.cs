using Keypaste.Core.Agents;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Where a project's variables are written and removed: a new one as its own item under <c>env/&lt;project&gt;</c>, typed and
/// tagged into the stage, an existing one on the entry tagged into the stage that holds it, never on an untagged entry.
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

    private static readonly EntryName _home = ProjectVariables.Home("billing");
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
    public void VariableItem_IsTheVariablesNameInTheProjectsFolder()
    {
        Assert.Equal(new EntryName("env/billing", "DATABASE_URL"), EnvStore.VariableItem("billing", "DATABASE_URL"));
    }


    [Fact]
    public void Set_ANewKey_CreatesItsOwnItemTagged_Typed_WithNoRevision_AndSurvivesAReopen()
    {
        var path = NewVaultPath();
        var item = EnvStore.VariableItem("billing", "DATABASE_URL");

        using (var vault = ClaimedVault.Create(path, MasterPassword))
        {
            var plan = new EnvStore(vault).Set("billing", "dev", "DATABASE_URL", "postgres://u:p@db/x");

            Assert.Null(plan.Refusal);
            Assert.True(plan.CreatesItems);
            Assert.Equal(
                new EnvKeyWrite("DATABASE_URL", EnvWriteChange.New, item, "DATABASE_URL") { CreatesItem = true, IsOwnItem = true, Type = FieldType.Secret },
                Assert.Single(plan.Keys));
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);

        Assert.Equal(["env:billing"], reopened.Tags(item));
        var field = Assert.Single(reopened.Fields(item)!);
        Assert.Equal(("DATABASE_URL", true, FieldType.Secret, false), (field.Name, field.IsProtected, field.Type, field.IsTypeGuessed));
        Assert.Equal("postgres://u:p@db/x", reopened.ReadField(item, "DATABASE_URL"), StringComparer.Ordinal);
        Assert.Equal(0, HistoryCount(reopened, item));
        Assert.Null(reopened.Find(_home));

        var resolved = EnvResolution.Resolve(reopened, "billing", new ManualClock());
        Assert.Equal([new EnvVariable("DATABASE_URL", "postgres://u:p@db/x")], resolved.Variables);
        Assert.Equal([new EnvSource("DATABASE_URL", item, "DATABASE_URL")], resolved.Sources);
    }

    [Fact]
    public void Set_ANewKeyWithATypeThatCanBeShown_IsASecret_UnlessItsKeyIsMarkedNotSecret()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var store = new EnvStore(vault);

        var plan = store.Set("billing", "dev", "API_HOST", "api.example.com", type: FieldType.Url);

        Assert.Null(plan.Refusal);
        Assert.Equal((FieldType.Secret, true), (Assert.Single(plan.Keys).Type, plan.Keys[0].IsProtected));
        var field = Assert.Single(vault.Fields(EnvStore.VariableItem("billing", "API_HOST"))!);
        Assert.Equal((FieldType.Secret, false, true), (field.Type, field.IsTypeGuessed, field.IsProtected));

        NotSecretKeys.Mark(vault, "billing", "SITE");
        store.Set("billing", "dev", "SITE", "api.example.com", type: FieldType.Url);
        var marked = Assert.Single(vault.Fields(EnvStore.VariableItem("billing", "SITE"))!);
        Assert.Equal((FieldType.Url, false, false), (marked.Type, marked.IsTypeGuessed, marked.IsProtected));
    }

    [Fact]
    public void Set_ATypeOnAnExistingVariable_RetypesItWhereItLives_EvenWithItsValueUnchanged()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var store = new EnvStore(vault);
        store.Set("billing", "dev", "DEBUG", "true", type: FieldType.Text);
        NotSecretKeys.Mark(vault, "billing", "DEBUG");
        store.Set("billing", "dev", "DEBUG", "true", type: FieldType.Text);
        var item = EnvStore.VariableItem("billing", "DEBUG");

        // As the app records the person's mark on this computer.
        vault.Types.Written(AgentRules.Defaults.Seeing(vault.Types.Seen).Confirming(new ConfirmedType(vault.EntryUuid(item)!, "DEBUG", FieldType.Text)).Records, full: false);

        var plan = store.Set("billing", "dev", "DEBUG", "true", type: FieldType.Checkbox);

        Assert.Equal((EnvWriteChange.Replaces, FieldType.Checkbox), (Assert.Single(plan.Keys).Change, plan.Keys[0].Type));
        Assert.Equal(FieldType.Checkbox, vault.Fields(item)!.Single().Type);
        Assert.Equal(EnvWriteChange.Unchanged, Assert.Single(store.Set("billing", "dev", "DEBUG", "true", type: FieldType.Checkbox).Keys).Change);
    }

    [Theory]
    [InlineData(FieldType.Date, "14/12/2026")]
    [InlineData(FieldType.Checkbox, "yes")]
    [InlineData(FieldType.File, "x")]
    [InlineData(FieldType.Passkey, "x")]
    [InlineData(FieldType.Reference, "not a reference")]
    public void Set_AValueTheTypeNamedCannotHold_IsRefused_AndWritesNothing(FieldType type, string value)
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);

        var plan = new EnvStore(vault).Set("billing", "dev", "WHEN", value, type: type);

        Assert.StartsWith("WHEN", plan.Refusal, StringComparison.Ordinal);
        Assert.Empty(vault.ReadEntries());
    }


    [Fact]
    public void Set_ANewKeyInAnotherEnvironment_GetsItsOwnItemTaggedIntoThatStage()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var plan = new EnvStore(vault).Set("billing", "staging", "DATABASE_URL", "staging-db");

        var home = EnvStore.VariableItem("billing", "DATABASE_URL");
        Assert.Equal(home, Assert.Single(plan.Keys).Entry);
        Assert.Equal(["env:billing:staging"], vault.Tags(home));
        Assert.DoesNotContain("env/billing/staging", vault.ReadGroupPaths());
        Assert.Empty(EnvResolution.List(vault, "billing", "dev").Variables);
        Assert.Equal([new EnvVariable("DATABASE_URL", "staging-db")], EnvResolution.List(vault, "billing", "staging").Variables);
    }

    [Fact]
    public void Set_TheSameNewKeyInTwoStages_GivesEachItsOwnItem_UnderTheFirstFreeTitle()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var store = new EnvStore(vault);
        store.Set("billing", "dev", "TOKEN", "dev-token");

        var plan = store.Set("billing", "staging", "TOKEN", "staging-token");

        var second = new EntryName("env/billing", "TOKEN (2)");
        Assert.Equal(second, Assert.Single(plan.Keys).Entry);
        Assert.Equal(["env:billing:staging"], vault.Tags(second));
        Assert.Equal([new EnvVariable("TOKEN", "dev-token")], EnvResolution.List(vault, "billing", "dev").Variables);
        Assert.Equal([new EnvVariable("TOKEN", "staging-token")], EnvResolution.List(vault, "billing", "staging").Variables);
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
    public void Set_AKeyAnUntaggedEntryUnderEnvIsTitled_GetsAnItemUnderTheNextTitle_AndLeavesThatEntryAlone()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var token = new EntryName("env/billing", "TOKEN");
        vault.AddEntry(new VaultEntry { GroupPath = token.GroupPath, Title = token.Title, Password = "first" });

        var plan = new EnvStore(vault).Set("billing", "dev", "TOKEN", "second");

        var created = new EntryName("env/billing", "TOKEN (2)");
        Assert.Equal(created, Assert.Single(plan.Keys).Entry);
        Assert.Equal("second", vault.ReadField(created, "TOKEN"), StringComparer.Ordinal);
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
        Assert.Equal(0, HistoryCount(vault, EnvStore.VariableItem("billing", "TOKEN")));
        Assert.Equal(SavedRead.Current, vault.ReadSaved(out _));
    }

    [Fact]
    public void Set_WithAnEntry_PutsANewKeyOnThatTaggedEntry()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        Tagged(vault, _stripe, ["env:billing"]);

        var plan = new EnvStore(vault).Set("billing", "dev", "WEBHOOK_SECRET", "whsec", _stripe);

        Assert.Equal(new EnvKeyWrite("WEBHOOK_SECRET", EnvWriteChange.New, _stripe, "WEBHOOK_SECRET") { Type = FieldType.Secret }, Assert.Single(plan.Keys));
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

        Assert.Equal("'billing/dev' already has 'TOKEN', which differs from 'Token' only in case (env/billing/variables)", plan.Refusal);
        Assert.Null(vault.Find(EnvStore.VariableItem("billing", "Token")));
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
        Assert.Equal(string.Empty, vault.ReadField(EnvStore.VariableItem("billing", "OPTIONAL"), "OPTIONAL"), StringComparer.Ordinal);
    }

    /// <summary>One plan touching three entries costs each one revision, and each created item none.</summary>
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
        Assert.Equal(0, HistoryCount(vault, EnvStore.VariableItem("billing", "NEW_ONE")));
        Assert.Equal(["NEW_ONE"], vault.Fields(EnvStore.VariableItem("billing", "NEW_ONE"))!.Select(field => field.Name));
        Assert.Equal(["NEW_TWO"], vault.Fields(EnvStore.VariableItem("billing", "NEW_TWO"))!.Select(field => field.Name));
    }

    [Fact]
    public void Remove_AField_TakesItOffItsEntry_AndHistoryKeepsIt()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var store = new EnvStore(vault);
        ProjectVariables.Set(vault, "billing", "TOKEN", "first");
        ProjectVariables.Set(vault, "billing", "OTHER", "kept");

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
        Assert.Equal(["TOKEN"], vault.Fields(EnvStore.VariableItem("billing", "TOKEN"))!.Select(field => field.Name));
    }

    /// <summary>
    /// The variable's item keeps its tag when its last key is removed, so the project still exists, and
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






    /// <summary>An untagged <c>.env</c> another app made under the project's folder is left as it was; a new variable still gets its own item.</summary>
    [Fact]
    public void Plan_BesideAnUntaggedDotEnv_WritesTheVariablesOwnItem_AndLeavesTheDotEnvAlone()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        vault.AddEntry(new VaultEntry { GroupPath = "env/billing", Title = ".env", Password = "kept" });
        var store = new EnvStore(vault);
        var created = EnvStore.VariableItem("billing", "NEW_KEY");

        var plan = store.Plan("billing", "dev", [new("NEW_KEY", "v")]);

        Assert.Null(plan.Refusal);
        Assert.Equal(created, Assert.Single(plan.Keys).Entry);
        Assert.True(store.TryApply(plan, out var rejection), rejection);

        Assert.Equal(["env:billing"], vault.Tags(created));
        Assert.Equal("v", vault.ReadField(created, "NEW_KEY"), StringComparer.Ordinal);
        Assert.Null(vault.ReadField(new EntryName("env/billing", ".env"), "NEW_KEY"));
        Assert.Equal("kept", vault.Find(new EntryName("env/billing", ".env"))?.Password, StringComparer.Ordinal);
    }


    [Fact]
    public void Plan_SaysWhichOtherStagesAKeyChanges_AndANewOnesOwnItemChangesNoOther()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        Tagged(vault, _stripe, ["env:billing", "env:billing:staging", "env:shop:dev"], ("STRIPE_KEY", "s1", true));

        var plan = new EnvStore(vault).Plan("billing", "dev", [new("STRIPE_KEY", "s2"), new("FRESH", "f")]);

        Assert.Null(plan.Refusal);
        Assert.True(plan.CreatesItems);
        Assert.Equal(
            [
                new EnvKeyWrite("FRESH", EnvWriteChange.New, EnvStore.VariableItem("billing", "FRESH"), "FRESH")
                {
                    CreatesItem = true,
                    IsOwnItem = true,
                    Type = FieldType.Secret,
                },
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
    public void A_lower_case_name_is_a_variable_on_its_own_item_and_not_on_a_tagged_login()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = "login" });
        Assert.True(vault.SetFields(_stripe, [new FieldWrite("STRIPE_KEY", "sk"), new FieldWrite("region", "eu", Protect: false)]));
        Assert.True(vault.AddTag(_stripe, "env:billing"));
        var store = new EnvStore(vault);

        var home = store.Plan("billing", "dev", [new("api_url", "https://api"), new("_private", "p")]);
        Assert.Null(home.Refusal);
        Assert.True(store.TryApply(home, out var rejection), rejection);
        vault.Save();

        Assert.Equal(
            [new EnvVariable("STRIPE_KEY", "sk"), new EnvVariable("_private", "p"), new EnvVariable("api_url", "https://api")],
            EnvResolution.Resolve(vault, "billing", new ManualClock()).Variables);

        var onLogin = store.Plan("billing", "dev", [new("token", "t")], _stripe);
        Assert.Equal(
            "'token' cannot be a variable on this item: a lower-case variable is the field of the item titled with its name, and elsewhere a variable is named with capital letters, digits and '_', starting with a letter and not with KPEX_, KPXC_ or KP2A_",
            onLogin.Refusal);
        Assert.Null(vault.ReadField(_stripe, "token"));

        // Still refused at home: a standard field's name and KeePassXC's prefixes, in any case.
        foreach (var name in new[] { "password", "kpxc_note", "Kp2a_x" })
        {
            Assert.NotNull(store.Plan("billing", "dev", [new(name, "x")]).Refusal);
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
        var lower = new EntryName("env/billing", "api_url");
        vault.AddEntry(new VaultEntry { GroupPath = lower.GroupPath, Title = lower.Title });
        Assert.True(vault.SetFields(lower, [new FieldWrite("api_url", "lower")]));
        Assert.True(vault.AddTag(lower, "env:billing"));
        vault.Save();

        var resolved = EnvResolution.Resolve(vault, "billing", new ManualClock());

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Equal(["API_URL", "api_url"], resolved.Problems.Select(problem => problem.Key).Order(StringComparer.Ordinal));
        Assert.All(resolved.Problems, problem => Assert.Contains("differs only in case", problem.Reason, StringComparison.Ordinal));
        Assert.Empty(resolved.Variables);
    }

    /// <summary>A lower-case variable counts on the item titled with it wherever it sits, and not on another item in the project's folder.</summary>
    [Fact]
    public void A_lower_case_variable_counts_on_the_item_titled_with_it_wherever_it_sits()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        Tagged(vault, new EntryName("Work", "api_url"), ["env:billing"], ("api_url", "https://work", false));
        Tagged(vault, _home, ["env:billing"], ("region", "eu", false), ("TOKEN", "t", true));

        Assert.Equal(
            [new EnvVariable("TOKEN", "t"), new EnvVariable("api_url", "https://work")],
            EnvResolution.List(vault, "billing", "dev").Variables);
        Assert.Contains("lower-case variable is the field of the item titled with its name", new EnvStore(vault).Plan("billing", "dev", [new("region2", "x")], _home).Refusal, StringComparison.Ordinal);
    }

    /// <summary>
    /// Removing a variable whose item holds nothing else moves the item to Trash, where it can be restored; the last item of a stage stays,
    /// so the stage stays listed until it is removed itself.
    /// </summary>
    [Fact]
    public void Remove_MovesAnItemLeftHoldingNothingToTrash_ButKeepsAStagesLastItem()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        var store = new EnvStore(vault);
        store.Set("billing", "dev", "TOKEN", "t");
        store.Set("billing", "dev", "OTHER", "o");

        Assert.Equal(EnvRemoveOutcome.ItemTrashed, store.Remove("billing", "dev", "TOKEN").Outcome);
        Assert.Null(vault.Find(EnvStore.VariableItem("billing", "TOKEN")));
        Assert.Equal(["TOKEN"], vault.ReadRecycled().Select(recycled => recycled.Title));

        Assert.Equal(EnvRemoveOutcome.FieldRemoved, store.Remove("billing", "dev", "OTHER").Outcome);
        Assert.Empty(vault.Fields(EnvStore.VariableItem("billing", "OTHER"))!);
        Assert.Equal(["dev"], ProjectCatalog.Read(vault).Find("billing")!.Environments.Select(stage => stage.Name));
    }

    /// <summary>An item holding anything besides the variable, such as a login's password, keeps everything else and only loses the field.</summary>
    [Fact]
    public void Remove_FromAnItemHoldingMore_RemovesTheFieldOnly()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        Tagged(vault, _stripe, ["env:billing"], ("STRIPE_KEY", "s", true));
        new EnvStore(vault).Set("billing", "dev", "OTHER", "o");

        Assert.Equal(EnvRemoveOutcome.FieldRemoved, new EnvStore(vault).Remove("billing", "dev", "STRIPE_KEY").Outcome);
        Assert.Equal("login", vault.Find(_stripe)!.Password);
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
