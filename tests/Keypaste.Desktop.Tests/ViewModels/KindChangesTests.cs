using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.ViewModels;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels;

/// <summary>
/// Changing an item's kind moves its protected fields between agents' categories, since a card's are card values: a change that
/// gives agents a field more freely is held until the person confirms a prompt naming the fields and the rules, each change that
/// moves fields is recorded, and the card's tag the kept kind replaces is removed.
/// </summary>
[Trait("Level", "Integration")]
public sealed class KindChangesTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _number = "SENTINEL-KIND-CHANGE-NUMBER";

    private static readonly EntryName _card = new(string.Empty, "Visa");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-kind-changes-").FullName;
    private readonly string _home;
    private readonly string _vaultPath;

    public KindChangesTests()
    {
        _home = Directory.CreateDirectory(Path.Combine(_directory, "home")).FullName;
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using var vault = ClaimedVault.Create(_vaultPath, _master);
        vault.AddEntry(new VaultEntry { Title = _card.Title, GroupPath = _card.GroupPath });
        Assert.True(vault.AddTag(_card, FieldCategories.CardTag));
        Assert.True(vault.SetFields(_card, [new FieldWrite("Number", _number)]));
        vault.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>A tagged card made a Login while custom fields are Allow and card values Ask is asked first; cancelling changes nothing, and nothing reaches the log.</summary>
    [Fact]
    public void A_change_giving_agents_a_card_number_unasked_waits_for_the_person()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _home);
        AllowCustomFields(context);
        var detail = context.Open(_card);

        detail.ChangeKindCommand.Press(Login);

        Assert.True(detail.IsConfirmingKindChange);
        Assert.Contains(detail.KindChangeLines, line => line.Contains("Number move from card values to custom fields", StringComparison.Ordinal) && line.Contains("every agent: Ask becomes Allow", StringComparison.Ordinal));
        Assert.DoesNotContain(detail.KindChangeLines, line => line.Contains(_number, StringComparison.Ordinal));
        Assert.Equal((ItemKind.Card, FieldCategory.Card), Decided(context));

        detail.CancelKindChangeCommand.Execute(null);

        Assert.False(detail.IsConfirmingKindChange);
        Assert.Equal((ItemKind.Card, FieldCategory.Card), Decided(context));
        Assert.Equal([FieldCategories.CardTag], context.Vault.Tags(_card));
        Assert.Empty(KindLines());
    }

    /// <summary>Once confirmed, the item is a Login keeping its kind, its card tag gone, its number a custom field an agent's Allow releases, and the change is in the log.</summary>
    [Fact]
    public void A_confirmed_change_is_written_recorded_and_drops_the_card_tag()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _home);
        AllowCustomFields(context);
        var detail = context.Open(_card);

        detail.ChangeKindCommand.Press(Login);
        detail.ConfirmKindChangeCommand.Press();

        Assert.False(detail.IsConfirmingKindChange);
        Assert.Equal((ItemKind.Login, FieldCategory.CustomField), Decided(context));
        Assert.Equal(CategoryRule.Allow, context.Session.ReadAgentRules(context.Vault).Decide(TempVault.Agent, null, "Number", FieldCategory.CustomField).Rule);
        Assert.Empty(context.Vault.Tags(_card)!);
        var line = Assert.Single(KindLines());
        Assert.Equal(("prompt", "Visa"), (line.GetProperty("method").GetString(), line.GetProperty("args").GetProperty("entry").GetString()));
        Assert.Contains("Number from card values to custom fields", line.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_number, line.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>Under the default rules, card values and custom fields are both Ask, so the change gives agents nothing more: it is made at once and still recorded.</summary>
    [Fact]
    public void A_change_giving_agents_nothing_more_is_made_at_once_and_recorded()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _home);
        var detail = context.Open(_card);

        detail.ChangeKindCommand.Press(Login);

        Assert.False(detail.IsConfirmingKindChange);
        Assert.Equal((ItemKind.Login, FieldCategory.CustomField), Decided(context));
        Assert.Equal("narrowing", Assert.Single(KindLines()).GetProperty("method").GetString());
    }

    private static TemplateChoice Login => TemplateChoice.Kept.Single(choice => choice.Kind == ItemKind.Login);

    /// <summary>The item's kind and its Number's category, as an agent's request is decided.</summary>
    private static (ItemKind, FieldCategory) Decided(UnlockedScreens context)
    {
        var source = new VaultCredentialSource(() => context.Vault);
        return (source.Kind(_card), FieldCategories.Of("Number", source.Tags(_card), source.Kind(_card), source.IsProtected(_card, "Number")));
    }

    private void AllowCustomFields(UnlockedScreens context)
    {
        var vault = context.Vault;
        var rules = new SealedAgentRules(
            AgentRulesFile.For(_home, context.Session.Identity!),
            () => vault,
            edit =>
            {
                edit(vault);
                vault.Save();
                return AgentSave.Saved;
            },
            AgentRulesFile.Shared(_home));

        Assert.True(rules.TryChange(held => held.Allowing(FieldCategory.CustomField, confirmed: true), out var problem), problem);
    }

    private List<JsonElement> KindLines()
    {
        var path = KeypasteHome.AuditPath(_home);

        return !File.Exists(path)
            ? []
            : [.. File.ReadAllLines(path).Select(text => JsonDocument.Parse(text).RootElement.Clone()).Where(line => line.TryGetProperty("tool", out var tool) && tool.GetString() == AuditTools.KindChange)];
    }
}
