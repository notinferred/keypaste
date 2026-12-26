using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// Changing an item's kind moves its fields between types, since a card's own are fixed: a change that
/// gives agents a field more freely is held until the person confirms a prompt naming the fields and the answers, each change that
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
        // Stored as Text, as another program may type it: the card's kind fixes its number Secret, and a Login's would follow what is stored.
        vault.CreateEntry(new VaultEntry { Title = _card.Title, GroupPath = _card.GroupPath }, [new FieldWrite("Number", _number, Protect: false, FieldType.Text)], [ItemKinds.CardTag]);
        vault.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>A tagged card made a Login, which lets its number's stored Text type decide, is asked first; cancelling changes nothing, and nothing reaches the log.</summary>
    [Fact]
    public void A_change_giving_agents_a_card_number_they_never_get_waits_for_the_person()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _home);
        NeverSecrets(context);
        var detail = context.Open(_card);

        detail.ChangeKindCommand.Press(Login);

        Assert.True(detail.IsConfirmingKindChange);
        Assert.Contains(detail.KindChangeLines, line => line.Contains("Number move from secrets to text values", StringComparison.Ordinal) && line.Contains("every agent: Never becomes Asks", StringComparison.Ordinal));
        Assert.DoesNotContain(detail.KindChangeLines, line => line.Contains(_number, StringComparison.Ordinal));
        Assert.Equal((ItemKind.Card, FieldType.Secret), Decided(context));

        detail.CancelKindChangeCommand.Execute(null);

        Assert.False(detail.IsConfirmingKindChange);
        Assert.Equal((ItemKind.Card, FieldType.Secret), Decided(context));
        Assert.Equal([ItemKinds.CardTag], context.Vault.Tags(_card));
        Assert.Empty(KindLines());
    }

    /// <summary>Once confirmed, the item is a Login keeping its kind, its card tag gone, its number Text, and the change is in the log.</summary>
    [Fact]
    public void A_confirmed_change_is_written_recorded_and_drops_the_card_tag()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _home);
        NeverSecrets(context);
        var detail = context.Open(_card);

        detail.ChangeKindCommand.Press(Login);
        detail.ConfirmKindChangeCommand.Press();

        Assert.False(detail.IsConfirmingKindChange);
        Assert.Equal((ItemKind.Login, FieldType.Text), Decided(context));
        Assert.Empty(context.Vault.Tags(_card)!);
        var line = Assert.Single(KindLines());
        Assert.Equal(("person", "prompt", "Visa"), (line.GetProperty("actor").GetString(), line.GetProperty("method").GetString(), line.GetProperty("args").GetProperty("entry").GetString()));
        Assert.Contains("Number from secrets to text values", line.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_number, line.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>With secrets and text both asked for, the change gives agents nothing more: it is made at once and still recorded.</summary>
    [Fact]
    public void A_change_giving_agents_nothing_more_is_made_at_once_and_recorded()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _home);
        var detail = context.Open(_card);

        detail.ChangeKindCommand.Press(Login);

        Assert.False(detail.IsConfirmingKindChange);
        Assert.Equal((ItemKind.Login, FieldType.Text), Decided(context));
        Assert.Equal("narrowing", Assert.Single(KindLines()).GetProperty("method").GetString());
    }

    private static TemplateChoice Login => TemplateChoice.Kept.Single(choice => choice.Kind == ItemKind.Login);

    /// <summary>The item's kind and its Number's type, as an agent's request is decided.</summary>
    private static (ItemKind, FieldType) Decided(UnlockedScreens context)
    {
        var source = new VaultCredentialSource(() => context.Vault);
        return (source.Kind(_card), FieldTypes.OfRequest("Number", source.Kind(_card), source.StoredType(_card, "Number"), source.IsProtected(_card, "Number")));
    }

    private void NeverSecrets(UnlockedScreens context) => TempVault.Sets(context.Vault, rules => rules.Saying(FieldType.Secret, AccessRule.Block), _home);

    private List<JsonElement> KindLines()
    {
        var path = KeypasteHome.AuditPath(_home);

        return !File.Exists(path)
            ? []
            : [.. File.ReadAllLines(path).Select(text => JsonElement.Parse(text)).Where(line => line.TryGetProperty("tool", out var tool) && tool.GetString() == AuditTools.KindChange)];
    }
}
