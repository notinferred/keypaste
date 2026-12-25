using System.Text;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Search;

/// <summary>
/// An item the search found inside itself: listed after every item found by a name, saying which field, attachment or notes it was and never what
/// they say, in the results, in the suggestions and to a screen reader.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ShownSearchRowsTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _value = "north-7";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-shown-rows-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Seeded()
    {
        var path = Path.Combine(_directory, "vault.kdbx");
        using var vault = ClaimedVault.Create(path, _master);
        vault.AddEntry(new VaultEntry { Title = "Archive", Password = "a" });
        vault.AddEntry(new VaultEntry { Title = "Backup", Password = "b" });
        vault.AddEntry(new VaultEntry { Title = "North office", Password = "c" });
        vault.AddEntry(new VaultEntry { Title = "Zoo", Username = "north@example.test", Password = "d" });
        Assert.True(vault.SetFields(new EntryName(string.Empty, "Archive"), [new FieldWrite("Region", _value, Protect: false, FieldType.Text)]));
        Assert.True(vault.SetFields(new EntryName(string.Empty, "Backup"), [new FieldWrite("Northern site", "x", Protect: false, FieldType.Text), new FieldWrite("Pin", "north-pin", Protect: true, FieldType.Secret)]));
        Assert.True(vault.AddAttachment(new EntryName(string.Empty, "Zoo"), "north map.pdf", new MemoryStream(Encoding.UTF8.GetBytes("map")), out _));
        vault.Save();
        return path;
    }

    [Fact]
    public void Items_found_by_a_name_come_first_then_those_found_inside_each_in_the_lists_order()
    {
        using var screens = new UnlockedScreens(Seeded(), _master);
        var entries = screens.Entries;
        entries.Table.Choose(TableStates.Title);

        entries.Search = "north";

        Assert.Equal(["North office", "Zoo", "Archive", "Backup"], entries.Rows.Select(row => row.Title));
        Assert.Equal([false, false, true, true], entries.Rows.Select(row => row.IsFoundInside));
    }

    [Fact]
    public void A_row_says_which_field_or_attachment_was_found_with_the_match_marked_and_never_the_value()
    {
        using var screens = new UnlockedScreens(Seeded(), _master);
        var entries = screens.Entries;

        entries.Search = "north";
        AssertReason(Row("Archive"), "Region", marked: []);
        AssertReason(Row("Backup"), "field Northern site", marked: ["North"]);
        AssertReason(Row("Zoo"), "username north@example.test", marked: ["north"]);

        entries.Search = "map";
        AssertReason(Row("Zoo"), "attachment north map.pdf", marked: ["map"]);

        entries.Search = "zoo map";
        AssertReason(Row("Zoo"), "attachment north map.pdf", marked: ["map"]);

        entries.Search = "example map";
        AssertReason(Row("Zoo"), "username north@example.test · attachment north map.pdf", marked: ["example", "map"]);

        // A hidden value finds nothing, beside a word that does find the item too.
        entries.Search = "north-pin";
        Assert.Empty(entries.Rows);
        entries.Search = "backup north-pin";
        Assert.Empty(entries.Rows);

        EntryRow Row(string title) => entries.Rows.Single(row => row.Title == title);

        static void AssertReason(EntryRow row, string says, string[] marked)
        {
            Assert.True(row.TellsBelow);
            Assert.Equal((says, says), (row.SecondLine, row.BelowLine));
            Assert.Equal(marked, row.SecondLineMarks.Select(span => row.SecondLine.Substring(span.Start, span.Length)));
            Assert.Contains(row.Why, row.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(_value, row.ToString(), StringComparison.Ordinal);
        }
    }

    /// <summary>A name found inside another, or inside the sentence's own words, takes its marks at its own place.</summary>
    [Fact]
    public void Each_name_is_marked_at_its_own_place_when_one_holds_another()
    {
        const string query = "reg";
        EntryRow Row(MatchedFields fields, params MatchMarks[] marks) =>
            new("Router", string.Empty, fields) { Uuid = "00", Marks = marks, Tags = [.. marks.Select(mark => mark.Tag).OfType<string>()] };

        static MatchMarks Found(MatchedFields field, string name, string? tag = null) =>
            new(field, [new TextSpan(name.IndexOf(query, StringComparison.OrdinalIgnoreCase), query.Length)]) { Label = tag is null ? name : null, Tag = tag };

        AssertMarks(Row(MatchedFields.FieldName, Found(MatchedFields.FieldName, "Region code"), Found(MatchedFields.FieldName, "Region")), "fields Region code, Region", [7, 20]);
        AssertMarks(Row(MatchedFields.FieldName, Found(MatchedFields.FieldName, "My Region"), Found(MatchedFields.FieldName, "Region")), "fields My Region, Region", [10, 18]);
        AssertMarks(
            Row(MatchedFields.Tag | MatchedFields.FieldName, Found(MatchedFields.Tag, "old region", "old region"), Found(MatchedFields.FieldName, "region")),
            "tag old region, field region",
            [8, 22]);

        static void AssertMarks(EntryRow row, string says, int[] starts)
        {
            Assert.Equal(says, row.SecondLine);
            Assert.Equal(starts, row.SecondLineMarks.Select(span => span.Start));
            Assert.All(row.SecondLineMarks, span => Assert.Equal(query, says.Substring(span.Start, span.Length), ignoreCase: true));
        }
    }

    /// <summary>Notes give the row their label alone, whenever search may read them.</summary>
    [Fact]
    public void Notes_are_named_and_never_quoted()
    {
        var row = new EntryRow("Router", string.Empty, MatchedFields.Notes) { Uuid = "00", Marks = [new MatchMarks(MatchedFields.Notes, [])] };

        Assert.Equal(Strings.Notes, row.SecondLine);
        Assert.Empty(row.SecondLineMarks);
        Assert.True(row.IsFoundInside);
    }

    /// <summary>Core reads a card's and an identity's rows by the same rules the item's page draws them by.</summary>
    [Fact]
    public void Core_knows_which_presets_hold_lines_and_a_checkboxs_words()
    {
        foreach (var layout in TemplateChoice.All)
        {
            Assert.All(layout.Lead.Concat(layout.Trail), preset => Assert.Equal(preset.IsMultiline, KindFieldNames.HoldsLines(layout.Kind, preset.Name)));
        }

        Assert.Equal((Strings.Yes, Strings.No), (FieldTypes.CheckedWord, FieldTypes.UncheckedWord));
    }
}
