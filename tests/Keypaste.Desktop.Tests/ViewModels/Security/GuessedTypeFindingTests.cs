using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Security;

/// <summary>Security lists exactly the fields whose type keypaste guessed and whose rule now releases them to an agent without asking, each opening its item, and Confirm type ends the finding.</summary>
[Trait("Level", "Integration")]
public sealed class GuessedTypeFindingTests : IDisposable
{
    private readonly SaidNotices _said = new();

    private static readonly EntryName _database = new("services", "Database");

    private readonly TempVault _fixture = new();
    private readonly AppAuthority _authority;

    public GuessedTypeFindingTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = _database.GroupPath, Title = _database.Title, Password = "db-login-Q7v2Lm9X-k4" });
            Assert.True(vault.SetFields(_database,
            [
                // Guessed Text, Allow by default: listed.
                new FieldWrite("DB_HOST", "db.internal", Protect: false, Type: FieldType.Text, TypeGuessed: true),
                // Guessed Secret, Ask by default: not listed until a rule allows it.
                new FieldWrite("DB_TOKEN", "tok-5", Protect: true, Type: FieldType.Secret, TypeGuessed: true),
                // Text the person set, not guessed: never listed.
                new FieldWrite("DB_NAME", "orders", Protect: false, Type: FieldType.Text),
            ]));
            vault.Save();
        }

#pragma warning disable CA2000 // The authority owns the session and disposes it.
        _authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home), null, () => new NobodyToAsk());
#pragma warning restore CA2000

        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _authority.Session.TryUnlock(_fixture.Path_, master.Value));
    }

    public void Dispose()
    {
        _authority.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public void Lists_exactly_the_guessed_fields_an_agent_gets_without_asking()
    {
        using var security = new RecommendationsViewModel(_authority.Session, _fixture.Home) { Toast = _said.Tell };

        var row = Assert.Single(security.GuessedFields);
        Assert.Equal("DB_HOST", row.Field);
        Assert.Equal("Guessed text · every agent gets it without asking", row.Detail);
        Assert.Equal("Confirm text", row.ConfirmLabel);
        Assert.True(security.NeedsReview >= 1);
    }

    [Fact]
    public void A_rule_that_allows_a_guessed_type_adds_its_fields_and_names_the_agent()
    {
        Assert.True(_authority.ChangeRules("claude-code", rules => rules.Setting(new TypeRule(new RuledType(FieldType.Secret), "claude-code", false, null, AccessRule.Allow), AccessRule.Allow, confirmed: true)).Changed);

        using var security = new RecommendationsViewModel(_authority.Session, _fixture.Home) { Toast = _said.Tell };

        Assert.Equal(["DB_HOST", "DB_TOKEN"], security.GuessedFields.Select(row => row.Field));
        Assert.Equal("Guessed secret · claude-code gets it without asking", security.GuessedFields[1].Detail);
    }

    /// <summary>A rule changed in the app checks Security again, so the finding follows it without waiting for the next unlock or save.</summary>
    [Fact]
    public void A_rule_changed_in_the_app_updates_the_finding()
    {
        using var shell = new ShellViewModel(_authority.Session, _fixture.Home, _authority, clipboard: new Clipboard.FakeClipboard(), clock: new ManualClock(AppClock.Start));
        Eventually.Holds(() => shell.Recommendations.GuessedFields.Count == 1, TimeSpan.FromSeconds(10), "the first check never listed DB_HOST");

        Assert.True(_authority.ChangeRules("claude-code", rules => rules.Setting(new TypeRule(new RuledType(FieldType.Secret), "claude-code", false, null, AccessRule.Allow), AccessRule.Allow, confirmed: true)).Changed);

        Eventually.Holds(() => shell.Recommendations.GuessedFields.Select(row => row.Field).SequenceEqual(["DB_HOST", "DB_TOKEN"]), TimeSpan.FromSeconds(10), "the finding did not follow the rule");
    }

    [Fact]
    public void Pressing_a_row_opens_its_item()
    {
        List<EntryName> opened = [];
        using var security = new RecommendationsViewModel(_authority.Session, _fixture.Home, opened.Add) { Toast = _said.Tell };

        ((IOpensItem)security.GuessedFields[0]).OpenCommand.Press();

        Assert.Equal([_database], opened);
    }

    [Fact]
    public async Task Confirm_type_clears_the_guess_and_the_finding()
    {
        using var security = new RecommendationsViewModel(_authority.Session, _fixture.Home) { Toast = _said.Tell };

        await security.ConfirmTypeAsync(security.GuessedFields[0]);
        await security.Checking;

        Assert.Empty(security.GuessedFields);
        Assert.Equal("DB_HOST on Database is confirmed as text. Change its type on the item to have agents asked.", _said.Last);
        var field = Assert.Single(_authority.Session.Unlocked!.Fields(_database)!, field => field.Name == "DB_HOST");
        Assert.Equal(FieldType.Text, field.Type);
        Assert.False(field.IsTypeGuessed);
        Assert.True(Assert.Single(_authority.Session.Unlocked!.Fields(_database)!, field => field.Name == "DB_TOKEN").IsTypeGuessed);
    }

    /// <summary>
    /// A field one agent gets without asking though this computer holds it as a Secret: confirming it as text would give it to every agent, so
    /// pressing Confirm alone changes nothing.
    /// </summary>
    [Fact]
    public async Task Confirm_type_changes_nothing_by_itself_when_a_stricter_type_is_held()
    {
        Assert.True(_authority.ChangeRules("claude-code", rules => rules.Setting(new TypeRule(new RuledType(FieldType.Secret), "claude-code", false, null, AccessRule.Allow), AccessRule.Allow, confirmed: true)).Changed);
        Assert.Null(_authority.Session.ConfirmTypes(_database, [("DB_HOST", FieldType.Secret)]));

        using var security = new RecommendationsViewModel(_authority.Session, _fixture.Home) { Toast = _said.Tell };
        var row = security.GuessedFields.Single(guessed => guessed.Field == "DB_HOST");
        Assert.Equal("Guessed text · claude-code gets it without asking", row.Detail);

        await security.ConfirmTypeAsync(row);
        await security.Checking;

        Assert.Equal(FieldType.Secret, _authority.Session.Unlocked!.TypeOfCustom(_database, "DB_HOST"));
        Assert.True(Assert.Single(_authority.Session.Unlocked!.Fields(_database)!, field => field.Name == "DB_HOST").IsTypeGuessed);
    }

    /// <summary>A field retyped after the check is not confirmed as the type the finding showed: its new type stays, and Security checks again.</summary>
    [Fact]
    public async Task Confirm_type_confirms_nothing_once_the_field_changed_since_the_check()
    {
        using var security = new RecommendationsViewModel(_authority.Session, _fixture.Home) { Toast = _said.Tell };
        var row = security.GuessedFields[0];

        var vault = _authority.Session.Unlocked!;
        vault.EditItem(_database, new ItemEdit { Fields = [new FieldEdit("DB_HOST", "DB_HOST", Type: FieldType.Secret, TypeGuessed: true)] });
        vault.Save();

        await security.ConfirmTypeAsync(row);
        await security.Checking;

        Assert.Contains("changed since this check", _said.Last, StringComparison.Ordinal);
        var field = Assert.Single(vault.Fields(_database)!, field => field.Name == "DB_HOST");
        Assert.Equal((FieldType.Secret, true), (field.Type, field.IsTypeGuessed));
    }
}
