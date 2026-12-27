using System.Text.Json;
using Keypaste.Core.Agents;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a later keypaste chose for a folder stays where this version can't read it, and what this one reads is still changed and turned off.</summary>
public sealed partial class KeptEnvFilesTests
{
    private const string _elsewhere = """{"folder":"/made/up","name":".env","place":{"of":"later"},"reader":"a new one"}""";

    private string HomeId => AgentRulesFile.For(_directory, Identity).HomeId()!;

    private string Choices => _vault.ReadRecords(ReservedGroups.Keys, KeptEnvChoices.FilesField).Single(record => record.Title == KeptEnvChoices.Title(HomeId)).Value!;

    [Fact]
    public void A_choice_only_a_later_keypaste_reads_stays_while_others_are_turned_off_and_on()
    {
        TurnOn();
        Write($"[{_elsewhere},{Choices[1..]}");

        Assert.Equal(KeptEnvStatus.UpToDate, Assert.Single(_files.Refresh()).Status);
        Assert.True(_files.TurnOff(_folder.Path_, ".env", removeFile: false).Done);
        Assert.Equal($"[{_elsewhere}]", Choices);
        TurnOn();
        Assert.Contains(_elsewhere, Choices, StringComparison.Ordinal);
        Assert.Equal(2, JsonElement.Parse(Choices).GetArrayLength());
    }

    [Fact]
    public void An_unknown_part_of_a_choice_stays_when_it_and_another_are_changed()
    {
        TurnOn();
        Write(Choices.Replace("\"folder\":", "\"later\":\"kept\",\"folder\":", StringComparison.Ordinal));

        Assert.True(_files.SetReader(_folder.Path_, ".env", KeptEnvReader.Literal).Done);

        Assert.Contains("\"later\":\"kept\"", Choices, StringComparison.Ordinal);
        Assert.Equal(KeptEnvReader.Literal, Assert.Single(KeptEnvChoices.Read(_vault, HomeId)).Reader);
    }

    /// <summary>A reader this version doesn't know writes only what every reader takes alike, and stays as it was chosen.</summary>
    [Fact]
    public void An_unknown_reader_counts_as_any_and_stays()
    {
        TurnOn();
        Write(Choices.Replace("\"reader\":0", "\"reader\":77", StringComparison.Ordinal));

        Assert.Equal(KeptEnvReader.Any, Assert.Single(KeptEnvChoices.Read(_vault, HomeId)).Reader);
        KeptEnvChoices.Write(_vault, HomeId, KeptEnvChoices.Read(_vault, HomeId));
        Assert.Contains("\"reader\":77", Choices, StringComparison.Ordinal);
    }

    /// <summary>The person turned the file off here, so a later keypaste must not go on writing it from a choice this one can't read.</summary>
    [Fact]
    public void A_file_whose_choice_can_no_longer_be_read_is_still_turned_off()
    {
        TurnOn();
        Write(Choices.Replace("\"place\":", "\"place\":7,\"was\":", StringComparison.Ordinal));
        Assert.Equal(KeptEnvStatus.NotKept, Assert.Single(_files.Refresh()).Status);

        var off = _files.TurnOff(_folder.Path_, ".env", removeFile: false);

        Assert.True(off.Done, off.Reason);
        Assert.Equal("[]", Choices);
        Assert.Empty(_files.Refresh());
    }

    [Fact]
    public void Choices_in_another_shape_are_refused_and_left_as_they_are()
    {
        TurnOn();
        const string later = """{"v":2,"files":[]}""";
        Write(later);

        Assert.Empty(KeptEnvChoices.Read(_vault, HomeId));
        var refused = Assert.Throws<VaultNotSavedException>(() => KeptEnvChoices.Write(_vault, HomeId, []));
        Assert.Contains("update keypaste", refused.Why, StringComparison.Ordinal);
        Assert.Equal(later, Choices);
    }

    /// <summary>The vault still says the file is on, in a form or for a file this version can't tell, so turning it off says what to do instead of that it worked.</summary>
    [Theory]
    [InlineData("""{"v":2,"files":[]}""")]
    [InlineData("""[{"at":"/made/up/.env","later":1}]""")]
    [InlineData("7")]
    public void A_file_that_may_still_be_on_in_a_newer_form_is_not_said_to_be_off(string later)
    {
        TurnOn();
        Write(later);
        var shown = Assert.Single(_files.Refresh());
        Assert.Equal(KeptEnvStatus.NotKept, shown.Status);

        var off = _files.TurnOff(_folder.Path_, ".env", removeFile: false);

        Assert.False(off.Done);
        Assert.Contains("update keypaste", off.Reason, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(shown.Folder, ".env"), off.Reason, StringComparison.Ordinal);
        Assert.Equal(later, Choices);
        Assert.Single(_files.Refresh());
    }

    /// <summary>Text that is no JSON is nobody's choices, so it stops nothing and the next choice takes its place.</summary>
    [Fact]
    public void Damaged_choices_are_replaced()
    {
        TurnOn();
        Write("not json");
        Assert.Equal(KeptEnvStatus.NotKept, Assert.Single(_files.Refresh()).Status);
        Assert.True(_files.TurnOff(_folder.Path_, ".env", removeFile: false).Done);

        TurnOn();

        Assert.Equal(1, JsonElement.Parse(Choices).GetArrayLength());
    }

    /// <summary>A setting this version doesn't know stays while another of the same file is changed, and goes when the person picks another.</summary>
    [Fact]
    public void An_unknown_reader_stays_when_another_setting_of_the_file_changes_and_goes_when_another_is_picked()
    {
        TurnOn();
        Write(Choices.Replace("\"reader\":0", "\"reader\":77", StringComparison.Ordinal));

        Assert.True(_files.AcceptGit(_folder.Path_, ".env", KeptEnvGit.Unknown).Done);
        Assert.Contains("\"reader\":77", Choices, StringComparison.Ordinal);

        Assert.True(_files.SetReader(_folder.Path_, ".env", KeptEnvReader.Literal).Done);
        Assert.DoesNotContain("\"reader\":77", Choices, StringComparison.Ordinal);
    }

    private void Write(string choices)
    {
        _vault.WriteRecord(new EntryName(ReservedGroups.Keys, KeptEnvChoices.Title(HomeId)), AcafIds.Agent, KeptEnvChoices.FilesField, choices);
        _vault.Save();
    }
}
