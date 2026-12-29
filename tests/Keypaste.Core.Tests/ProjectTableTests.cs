using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Reading a project as one table, and writing the changes made in it.</summary>
[Trait("Level", "Integration")]
public sealed class ProjectTableTests : IDisposable
{
    private const string _project = "shopfront";
    private static readonly EntryName _stripe = new(string.Empty, "Stripe");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-project-table-").FullName;
    private readonly ValueMarks _marks = new();
    private readonly Vault _vault;

    public ProjectTableTests()
    {
        _vault = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword);
        _vault.AddEntry(new VaultEntry { Title = "Stripe", Username = "shop@acme.dev", Password = "made-up-password", Url = "https://dashboard.stripe.com" });
        _vault.SetFields(_stripe, [new FieldWrite("Secret key", "made-up-stripe")]);
        Apply(
            Set("API_URL", "dev", "https://dev.acme.test"),
            Set("API_URL", "prod", "https://acme.test"),
            Set("SESSION_SECRET", "dev", "made-up-session-dev"),
            Set("SESSION_SECRET", "staging", "made-up-session-shared"),
            Set("SESSION_SECRET", "prod", "made-up-session-shared"));
    }

    private EntryName Stripe => _stripe with { Uuid = _vault.EntryUuid(_stripe) };

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _vault.Dispose();
        _marks.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void It_reads_each_key_across_the_environments_in_order()
    {
        var table = Read();

        Assert.Equal(["dev", "staging", "prod"], table.Environments);
        Assert.Equal(["API_URL", "SESSION_SECRET"], table.Keys.Select(key => key.Name));
        Assert.All(table.Keys[0].Cells, cell => Assert.Null(cell.Plain));
        Assert.Equal([true, false, true], table.Keys[0].Cells.Select(cell => cell.HasValue));
    }

    [Fact]
    public void A_secret_is_hidden_in_every_environment_and_its_value_is_never_in_the_table()
    {
        var secret = Read().Keys.Single(key => key.Name == "SESSION_SECRET");

        Assert.All(secret.Cells, cell => Assert.True(cell.IsHidden));
        Assert.All(secret.Cells, cell => Assert.Null(cell.Plain));
        Assert.DoesNotContain("made-up", secret.Cells[0].ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_same_value_in_two_environments_has_the_same_mark_and_another_a_different_one()
    {
        var secret = Read().Keys.Single(key => key.Name == "SESSION_SECRET");

        Assert.Equal(Cell(secret, "staging").Mark, Cell(secret, "prod").Mark);
        Assert.NotEqual(Cell(secret, "dev").Mark, Cell(secret, "prod").Mark);
        using var others = new ValueMarks();
        Assert.NotEqual(others.Of("made-up-session-shared"), Cell(secret, "prod").Mark);
    }

    [Fact]
    public void A_value_of_several_lines_says_how_many_follow_the_first()
    {
        Apply(Set("SIGNING_KEY", "dev", "-----BEGIN MADE-UP KEY-----\none\ntwo\n-----END MADE-UP KEY-----\n"));

        Assert.Equal(3, Cell("SIGNING_KEY", "dev").MoreLines);
        Assert.Equal(0, Cell("API_URL", "dev").MoreLines);
    }

    [Fact]
    public void A_change_reaches_its_own_environment_alone_though_two_held_the_same()
    {
        Apply(Set("SESSION_SECRET", "prod", "made-up-session-new"));

        Assert.Equal("made-up-session-shared", Value("SESSION_SECRET", "staging"));
        Assert.Equal("made-up-session-new", Value("SESSION_SECRET", "prod"));
        Assert.Equal("made-up-session-dev", Value("SESSION_SECRET", "dev"));
    }

    [Fact]
    public void A_change_to_one_item_tagged_into_two_environments_leaves_the_other_as_it_was()
    {
        _vault.CreateVariableItem(new EntryName(EnvConvention.GroupPath(_project), "shared"), Tag("dev"), new FieldWrite("SHARED_TOKEN", "made-up-shared"));
        _vault.AddTag(new EntryName(EnvConvention.GroupPath(_project), "shared"), Tag("prod"));

        Apply(Set("SHARED_TOKEN", "prod", "made-up-only-prod"));

        Assert.Equal("made-up-shared", Value("SHARED_TOKEN", "dev"));
        Assert.Equal("made-up-only-prod", Value("SHARED_TOKEN", "prod"));
        Assert.Empty(Cell("SHARED_TOKEN", "prod").Problems);
    }

    [Fact]
    public void A_value_changed_in_place_keeps_the_earlier_one_in_its_items_history()
    {
        Apply(Set("API_URL", "dev", "https://test.acme.test"));

        var revisions = _vault.ReadHistory(Cell("API_URL", "dev").Source!.HeldBy);
        Assert.NotNull(revisions);
        Assert.NotEmpty(revisions);
    }

    [Fact]
    public void A_logins_field_gives_the_value_and_a_change_to_it_reaches_every_place_that_uses_it()
    {
        var login = new ProjectLogin(Stripe, "Secret key");
        Apply(Use("STRIPE_KEY", "dev", login), Use("STRIPE_KEY", "staging", login), Set("STRIPE_KEY", "prod", "made-up-own"));

        Assert.True(login.IsSameField(Cell("STRIPE_KEY", "dev").Login));
        Assert.Equal("made-up-stripe", Value("STRIPE_KEY", "staging"));

        Apply(new ProjectTableChange(ProjectTableChangeKind.SetValue, "STRIPE_KEY", "dev", "made-up-stripe-new", login));

        Assert.Equal("made-up-stripe-new", Value("STRIPE_KEY", "dev"));
        Assert.Equal("made-up-stripe-new", Value("STRIPE_KEY", "staging"));
        Assert.Equal("made-up-own", Value("STRIPE_KEY", "prod"));
        Assert.Equal("made-up-stripe-new", _vault.ReadField(_stripe, "Secret key"));
    }

    [Fact]
    public void Removing_a_logins_value_leaves_the_login_whole()
    {
        Apply(Use("STRIPE_KEY", "dev", new ProjectLogin(Stripe, "Secret key")));
        Apply(new ProjectTableChange(ProjectTableChangeKind.RemoveValue, "STRIPE_KEY", "dev"));

        Assert.Null(Value("STRIPE_KEY", "dev"));
        Assert.Equal("made-up-stripe", _vault.ReadField(_stripe, "Secret key"));
    }

    [Fact]
    public void A_login_is_named_when_a_change_takes_it_out_of_an_environment()
    {
        _vault.SetFields(_stripe, [new FieldWrite("STRIPE_KEY", "made-up-stripe")]);
        _vault.AddTag(_stripe, Tag("dev"));
        _vault.AddTag(_stripe, Tag("prod"));
        ProjectTableChange[] leaving =
        [
            Set("STRIPE_KEY", "prod", "made-up-own"),
            Use("STRIPE_KEY", "prod", new ProjectLogin(Stripe, "Secret key")),
            new(ProjectTableChangeKind.RemoveValue, "STRIPE_KEY", "prod"),
            new(ProjectTableChangeKind.RemoveKey, "STRIPE_KEY"),
        ];

        Assert.All(leaving, change => Assert.Contains(("Stripe", Tag("prod")), Leaving(change)));
        Assert.Equal([("Stripe", Tag("dev"))], Leaving(Set("STRIPE_KEY", "dev", "made-up-own")));
        Assert.Empty(Leaving(Set("SESSION_SECRET", "prod", "made-up-own")));
        Assert.Empty(Leaving(new ProjectTableChange(ProjectTableChangeKind.SetValue, "STRIPE_KEY", "prod", "made-up-new", new ProjectLogin(Stripe, "STRIPE_KEY"))));

        Apply(leaving[2]);

        Assert.False(EnvProfileNames.RequiresLiveApproval(_vault.Tags(_stripe)!));

        IEnumerable<(string, string)> Leaving(ProjectTableChange change) => ProjectTableEdit.Leaving(_vault, _project, [change]).SelectMany(item => item.Tags.Select(tag => (item.Entry.Title, tag)));
    }

    /// <summary>The login's tag gives every value it has, so what stood in for the others while it was out goes as it returns.</summary>
    [Fact]
    public void A_login_taken_out_returns_by_the_tag_it_had_and_leaves_nothing_in_its_place()
    {
        _vault.SetFields(_stripe, [new FieldWrite("STRIPE_KEY", "made-up-stripe"), new FieldWrite("STRIPE_REGION", "made-up-region")]);
        _vault.AddTag(_stripe, Tag("prod"));
        var before = InProd();

        var taken = ProjectTableEdit.Apply(_vault, _project, [new ProjectTableChange(ProjectTableChangeKind.RemoveValue, "STRIPE_KEY", "prod")]);
        Assert.NotEqual(before, InProd());
        Apply([.. taken.Select(item => item.Return())]);

        Assert.Equal(before, InProd());
        Assert.Equal("made-up-stripe", Value("STRIPE_KEY", "prod"));
        Assert.Equal("made-up-region", Value("STRIPE_REGION", "prod"));

        List<string> InProd() => [.. _vault.ReadTags().Where(entry => entry.Tags.Contains(Tag("prod"))).Select(entry => entry.Name.Title).Order(StringComparer.Ordinal)];
    }

    /// <summary>An edit answers every item it took a value from: whole by its tag, or with its value gone.</summary>
    [Fact]
    public void An_edit_says_each_item_it_took_a_value_from()
    {
        _vault.SetFields(_stripe, [new FieldWrite("API_URL", "made-up-other"), new FieldWrite("STRIPE_REGION", "made-up-region")]);
        _vault.AddTag(_stripe, Tag("prod"));

        var taken = ProjectTableEdit.Apply(_vault, _project, [new ProjectTableChange(ProjectTableChangeKind.RemoveKey, "API_URL"), new ProjectTableChange(ProjectTableChangeKind.RemoveValue, "STRIPE_REGION", "prod")]);

        Assert.Equal(
            [("API_URL", "dev", "API_URL", null), ("API_URL", "prod", "API_URL (2)", null), ("API_URL", "prod", "Stripe", Tag("prod")), ("STRIPE_REGION", "prod", "Stripe", Tag("prod"))],
            taken.Select(item => (item.Key, item.Environment, item.From.Item.Title, item.Tag)).OrderBy(item => item.Key, StringComparer.Ordinal).ThenBy(item => item.Environment, StringComparer.Ordinal).ThenBy(item => item.Title, StringComparer.Ordinal));
    }

    [Fact]
    public void A_key_whose_last_value_goes_keeps_its_name_with_no_value_anywhere()
    {
        Apply(new ProjectTableChange(ProjectTableChangeKind.RemoveValue, "API_URL", "dev"), new ProjectTableChange(ProjectTableChangeKind.RemoveValue, "API_URL", "prod"));

        var key = Read().Keys.Single(each => each.Name == "API_URL");
        Assert.All(key.Cells, cell => Assert.False(cell.HasValue));
        Assert.Equal(["dev", "staging", "prod"], Read().Environments);
        Assert.DoesNotContain(EnvResolution.List(_vault, _project, "dev").Variables, variable => variable.Key == "API_URL");
    }

    [Fact]
    public void A_kept_name_is_never_given_to_an_app_and_a_value_takes_its_place()
    {
        Apply(new ProjectTableChange(ProjectTableChangeKind.KeepName, "LATER_KEY"));
        _vault.Save();

        Assert.Contains(Read().Keys, key => key.Name == "LATER_KEY");
        var resolved = EnvResolution.Resolve(_vault, _project, "dev", TimeProvider.System);
        Assert.DoesNotContain(resolved.Variables, variable => variable.Key == "LATER_KEY");
        Assert.Contains(resolved.Variables, variable => variable.Key == "API_URL");

        Apply(Set("LATER_KEY", "prod", "made-up-later"));

        Assert.Equal([false, false, true], Read().Keys.Single(key => key.Name == "LATER_KEY").Cells.Select(cell => cell.HasValue));
    }

    [Fact]
    public void Removing_a_key_takes_it_out_of_every_environment_and_leaves_the_environments()
    {
        Apply(new ProjectTableChange(ProjectTableChangeKind.RemoveKey, "API_URL"), new ProjectTableChange(ProjectTableChangeKind.RemoveKey, "SESSION_SECRET"));

        Assert.Empty(Read().Keys);
        Assert.Equal(["dev", "staging", "prod"], Read().Environments);
    }

    [Fact]
    public void An_environment_added_with_nothing_in_it_stays_and_outlives_a_save()
    {
        Apply(new ProjectTableChange(ProjectTableChangeKind.AddEnvironment, string.Empty, "preview"));
        _vault.Save();

        Assert.Contains("preview", Read().Environments);
        Assert.Equal(["API_URL", "SESSION_SECRET"], Read().Keys.Select(key => key.Name));
    }

    [Fact]
    public void A_name_that_no_variable_can_have_is_refused()
    {
        Assert.Throws<VaultException>(() => Apply(new ProjectTableChange(ProjectTableChangeKind.KeepName, "NOT A NAME")));
        Assert.Throws<VaultException>(() => Apply(Set("GOOD_NAME", "not an environment", "x")));
    }

    [Fact]
    public void A_reference_nothing_follows_is_refused_as_a_new_value_and_over_one_there_is()
    {
        Apply(Set("GOOD_NAME", "dev", "made-up-first"));

        foreach (var key in new[] { "GOOD_NAME", "NEW_NAME" })
        {
            Assert.Contains("without its item's ID", Assert.Throws<VaultException>(() => Apply(Set(key, "dev", "kp:///Logins/Mail#password"))).Message, StringComparison.Ordinal);
        }

        Assert.Equal("made-up-first", Value("GOOD_NAME", "dev"));
    }

    [Theory]
    [InlineData("one")]
    [InlineData("two")]
    [InlineData("three")]
    public void A_key_on_two_items_says_so_and_either_items_value_or_a_new_one_settles_it(string value)
    {
        ProjectVariables.Set(_vault, _project, "CLASHING", "one");
        ProjectVariables.AddTwin(_vault, _project, "dev", "CLASHING", "two");

        var clash = Cell("CLASHING", "dev");
        Assert.Equal(EnvProblemKind.OnSeveralItems, Assert.Single(clash.Problems).Kind);
        Assert.Equal(2, clash.Holders.Count);
        Assert.True(clash.IsOnSeveralItems);
        Assert.Null(clash.Mark);
        Assert.Null(ProjectTable.ReadValue(_vault, _project, "CLASHING", "dev"));
        Assert.Equal(["one", "two"], ProjectTable.ReadHoldings(_vault, _project, "CLASHING", "dev").Select(holding => holding.Value).Order(StringComparer.Ordinal));

        Apply(Set("CLASHING", "dev", value));

        Assert.Empty(Cell("CLASHING", "dev").Problems);
        Assert.Equal(value, Value("CLASHING", "dev"));
        Assert.Single(ProjectTable.ReadHoldings(_vault, _project, "CLASHING", "dev"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_key_two_items_agree_on_or_one_was_picked_for_changes_and_goes_as_one(bool picked)
    {
        ProjectVariables.Set(_vault, _project, "SHARED", "one");
        var twin = ProjectVariables.AddTwin(_vault, _project, "dev", "SHARED", picked ? "two" : "one");
        Assert.True(!picked || ProjectRecords.Pick(_vault, _project, "dev", twin, "SHARED"));
        Assert.Empty(Cell("SHARED", "dev").Problems);

        Apply(Set("SHARED", "dev", "three"));
        Assert.Empty(Cell("SHARED", "dev").Problems);
        Assert.Equal("three", Value("SHARED", "dev"));

        ProjectVariables.AddTwin(_vault, _project, "dev", "SHARED", "three");
        Apply(new ProjectTableChange(ProjectTableChangeKind.RemoveValue, "SHARED", "dev"));
        Assert.Empty(ProjectTable.ReadHoldings(_vault, _project, "SHARED", "dev"));
    }

    [Fact]
    public void The_login_a_key_is_named_for_is_offered_first()
    {
        _vault.AddEntry(new VaultEntry { Title = "Apple", Username = "me", Password = "made-up-apple" });

        var choices = LoginChoice.For(_vault, _project, "STRIPE_SECRET_KEY");

        Assert.Equal(["Stripe", "Apple"], choices.Select(choice => choice.Item.Title));
        Assert.True(choices[0].Fits);
        Assert.False(choices[1].Fits);
        Assert.Contains("Secret key", choices[0].Fields);
        Assert.DoesNotContain(LoginChoice.For(_vault, _project, "SECRET_KEY"), choice => choice.Fits);
        Assert.DoesNotContain(choices, choice => EnvConvention.ProjectOf(choice.Item.GroupPath) is not null);
    }

    private static string Tag(string environment) => ProjectTag.TryFor(_project, environment, out var tag, out _) ? tag : throw new InvalidOperationException();

    private static ProjectTableChange Set(string key, string environment, string value) => new(ProjectTableChangeKind.SetValue, key, environment, value);

    private static ProjectTableChange Use(string key, string environment, ProjectLogin login) => new(ProjectTableChangeKind.UseLogin, key, environment, Login: login);

    private static ProjectTableCell Cell(ProjectTableKey key, string environment) => key.Cells.Single(cell => cell.Environment == environment);

    private void Apply(params ProjectTableChange[] changes) => ProjectTableEdit.Apply(_vault, _project, changes);

    private ProjectTable Read() => ProjectTable.Read(_vault, _project, _marks, TimeProvider.System);

    private ProjectTableCell Cell(string key, string environment) => Cell(Read().Keys.Single(each => each.Name == key), environment);

    private string? Value(string key, string environment) => ProjectTable.ReadValue(_vault, _project, key, environment);
}
