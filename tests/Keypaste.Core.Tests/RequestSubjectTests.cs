using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a request names within an item, a field or an attachment, as answers keep it, as it is written and as a person reads it.</summary>
[Trait("Level", "Integration")]
public sealed class RequestSubjectTests
{
    private const string _agent = "claude-code";
    private const string _item = "0123456789abcdef0123456789abcdef";
    private const string _spelled = "attachment:notes.txt";
    private static readonly RequestSubject _file = RequestSubject.OfAttachment("notes.txt");

    [Theory]
    [InlineData("password")]
    [InlineData("attachment")]
    [InlineData("attachment:")]
    [InlineData(_spelled)]
    [InlineData("attachment:attachment:notes.txt")]
    public void Every_subject_has_a_key_of_its_own_that_reads_back_as_itself(string name)
    {
        var (field, file) = (RequestSubject.OfField(name), RequestSubject.OfAttachment(name));

        Assert.NotEqual(field.Key, file.Key);
        Assert.Equal((field, file), (RequestSubject.Parse(field.Key), RequestSubject.Parse(file.Key)));
    }

    [Theory]
    [InlineData("API_KEY", "API_KEY")]
    [InlineData("attachment", "attachment")]
    [InlineData("attachments", "attachments")]
    [InlineData("field notes", "field notes")]
    [InlineData(_spelled, "field attachment:notes.txt")]
    [InlineData("attachment notes.txt", "field attachment notes.txt")]
    [InlineData("Attachment notes.txt", "field Attachment notes.txt")]
    [InlineData("field attachment notes.txt", "field field attachment notes.txt")]
    public void A_field_whose_name_reads_as_an_attachment_is_shown_as_a_field(string name, string shown)
    {
        Assert.Equal(shown, RequestSubject.OfField(name).Shown);
        Assert.Equal($"attachment {name}", RequestSubject.OfAttachment(name).Shown);
    }

    /// <summary>A file written before the two were told apart names the attachment by <c>field</c>, so it goes on being the attachment's and its text does not change.</summary>
    [Fact]
    public void Answers_for_both_are_written_apart_and_an_earlier_file_is_read_as_the_attachments()
    {
        using var home = new TempRules();
        var earlier = AgentRules.Defaults
            .Remembering(new RememberedAnswer(_agent, _item, _file, AccessRule.Allow), confirmed: true)
            .Remembering(new RememberedPick(_agent, "work/Mail", _file, _item), confirmed: true);
        var both = earlier
            .Remembering(new RememberedAnswer(_agent, _item, _spelled, AccessRule.Allow), confirmed: true)
            .Remembering(new RememberedPick(_agent, "work/Mail", _spelled, _item), confirmed: true);

        Assert.Contains($"item = \"{_item}\"\nfield = \"{_spelled}\"\nrule = \"allow\"", home.Written(earlier), StringComparison.Ordinal);
        Assert.Equal(earlier, home.Read());
        Assert.Contains($"item = \"{_item}\"\ncustom_field = \"{_spelled}\"\nrule = \"allow\"", home.Written(both), StringComparison.Ordinal);
        Assert.Equal(both, home.Read());

        var forgotten = both.Forgetting(both.Answers[0]).Forgetting(both.Picks[0]);
        Assert.Equal([RequestSubject.OfField(_spelled)], forgotten.Answers.Select(answer => answer.Field));
        Assert.Equal([RequestSubject.OfField(_spelled)], forgotten.Picks.Select(pick => pick.Field));
        Assert.Equal(4, both.Answers.Select(AgentRules.KeyOf).Concat(both.Picks.Select(AgentRules.KeyOf)).Distinct().Count());
    }

    /// <summary>An earlier keypaste kept one Always block for both, so it goes on blocking both, even beside an Allow given since for the field.</summary>
    [Fact]
    public void An_Always_block_saved_under_the_shared_name_goes_on_blocking_both()
    {
        var rules = AgentRules.Defaults
            .Remembering(new RememberedAnswer(_agent, _item, _spelled, AccessRule.Allow), confirmed: true)
            .Remembering(new RememberedAnswer(_agent, _item, _file, AccessRule.Block), confirmed: true);

        Assert.Equal(AccessRule.Block, rules.Decide(_agent, _item, _file, FieldType.File, []).Rule);
        Assert.Equal(AccessRule.Block, rules.Decide(_agent, _item, _spelled, FieldType.Text, []).Rule);
        Assert.Equal(AccessRule.Block, rules.DecideHeld(_agent, _item, _spelled, FieldType.Text, []).Rule);
        Assert.NotEqual(AccessRule.Block, rules.Decide(_agent, _item, "attachment:other.txt", FieldType.Text, []).Rule);
        Assert.NotEqual(rules.Governing(_item, _spelled, FieldType.Text), rules.Forgetting(rules.Answers[1]).Governing(_item, _spelled, FieldType.Text));
        Assert.Contains(rules.LoosenedWithout(_agent), line => line.Contains("Always block on attachment notes.txt of item", StringComparison.Ordinal));
    }

    /// <summary>A type recorded for the field never decides the attachment, whose type is always a file's.</summary>
    [Fact]
    public void A_type_recorded_for_the_field_never_decides_the_attachment()
    {
        var rules = AgentRules.Defaults.Confirming(new ConfirmedType(_item, _spelled, FieldType.PrivateKey));

        Assert.Equal(AccessRule.Block, rules.Decide(_agent, _item, _spelled, FieldType.Text, []).Rule);
        Assert.Equal(AgentRules.Defaults.Decide(_agent, _item, _file, FieldType.File, []), rules.Decide(_agent, _item, _file, FieldType.File, []));
    }

    private sealed class TempRules : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-subject-").FullName;

        private AgentRulesFile Held => new(Path.Combine(_directory, "agents.toml"), Path.Combine(_directory, "agents.id"));

        internal string Written(AgentRules rules)
        {
            Assert.True(Held.TryWrite(rules, seal: null, out var problem), problem);
            return File.ReadAllText(Held.Path);
        }

        internal AgentRules Read()
        {
            Assert.True(Held.TryRead(out var read, out var problem), problem);
            return read;
        }

        public void Dispose() => Directory.Delete(_directory, recursive: true);
    }
}
