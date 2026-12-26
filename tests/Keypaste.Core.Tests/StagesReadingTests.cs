using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A change to a value names every stage it can change: its item's own, and each whose variable is linked to it through any number of items.</summary>
[Trait("Level", "Integration")]
public sealed class StagesReadingTests : IDisposable
{
    private static readonly EntryName _source = new("services", "Source");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-stages-reading-").FullName;
    private readonly Vault _vault;

    public StagesReadingTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), EnvStoreTests.MasterPassword);
        Hold(_source, "API_KEY", "value", "env:billing");
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void A_value_nothing_links_to_is_read_by_its_items_stages_alone()
    {
        Hold(new("services", "Other"), "API_KEY", "value", "env:shop:prod");

        Assert.Equal(["billing/dev"], Reading());
    }

    [Fact]
    public void Each_stage_linked_to_it_is_named_however_many_links_away()
    {
        var first = Linked("First", "FIRST_KEY", _source, "API_KEY", "env:shop:prod");
        var untagged = Linked("Between", "BETWEEN_KEY", first, "FIRST_KEY");
        Linked("Last", "LAST_KEY", untagged, "BETWEEN_KEY", "env:web:staging", "env:billing:prod");

        Assert.Equal(["billing/dev", "billing/prod", "shop/prod", "web/staging"], Reading());
    }

    [Fact]
    public void A_link_to_another_field_of_the_item_names_nothing()
    {
        Assert.True(_vault.SetFields(_source, [new FieldWrite("OTHER_KEY", "value")]));
        Linked("First", "FIRST_KEY", _source, "OTHER_KEY", "env:shop:prod");

        Assert.Equal(["billing/dev"], Reading());
    }

    /// <summary>A link that leads nowhere now is put right by the change, so its stage is one it reaches.</summary>
    [Fact]
    public void A_stage_whose_link_leads_nowhere_yet_is_named()
    {
        Linked("First", "FIRST_KEY", _source, "API_KEY", "env:shop:prod");
        Assert.True(_vault.SetFields(_source, [new FieldWrite("API_KEY", "kp:///services/Gone?id=00000000000000000000000000000000#KEY")]));

        Assert.Equal(["billing/dev", "shop/prod"], Reading());
    }

    [Fact]
    public void Links_that_lead_back_to_themselves_end_and_name_each_stage_once()
    {
        var first = Linked("First", "FIRST_KEY", _source, "API_KEY", "env:shop:prod");
        Assert.True(_vault.SetFields(_source, [new FieldWrite("API_KEY", To(first, "FIRST_KEY"))]));

        Assert.Equal(["billing/dev", "shop/prod"], Reading());
    }

    [Fact]
    public void A_stage_linked_to_a_value_that_fills_in_from_it_is_named()
    {
        Assert.True(_vault.SetFields(_source, [new FieldWrite("WHOLE_URL", "https://{S:PART}@example.com"), new FieldWrite("PART", "{S:API_KEY}")]));
        Linked("First", "FIRST_KEY", _source, "WHOLE_URL", "env:shop:prod");

        Assert.Equal(["billing/dev", "shop/prod"], Reading());
        Assert.Equal(["billing/dev", "shop/prod"], Reading("PART"));
    }

    /// <summary>Two items of one name are two values: only the one asked about counts.</summary>
    [Fact]
    public void A_link_to_a_twin_of_the_item_names_nothing()
    {
        var item = _source with { Uuid = _vault.EntryUuid(_source) };
        Linked("First", "FIRST_KEY", _source, "API_KEY", "env:shop:prod");
        _vault.AddEntry(new VaultEntry { GroupPath = _source.GroupPath, Title = _source.Title });
        var twin = _vault.ReadEntries().Single(entry => entry.Title == _source.Title && entry.Uuid != item.Uuid);

        Assert.Equal(["billing/dev", "shop/prod"], Reading(item));
        Assert.Empty(Reading(_source with { Uuid = twin.Uuid }));
    }

    private string[] Reading(string field = "API_KEY") => [.. EnvResolution.StagesReading(_vault, _source, field).Select(stage => stage.ToString())];

    private string[] Reading(EntryName item) => [.. EnvResolution.StagesReading(_vault, item, "API_KEY").Select(stage => stage.ToString())];

    private string To(EntryName item, string field) => FieldReferences.To(item with { Uuid = _vault.EntryUuid(item) }, field);

    private EntryName Linked(string title, string key, EntryName to, string field, params string[] tags)
    {
        var item = new EntryName("services", title);
        Hold(item, key, To(to, field), tags);
        return item;
    }

    private void Hold(EntryName item, string key, string value, params string[] tags)
    {
        _vault.AddEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title });
        Assert.True(_vault.SetFields(item, [new FieldWrite(key, value)]));
        Assert.All(tags, tag => Assert.True(_vault.AddTag(item, tag)));
    }
}
