using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a request names within an item, a field or an attachment, as answers keep it, as it is written and as a person reads it.</summary>
[Trait("Level", "Integration")]
public sealed class RequestSubjectTests
{
    private const string _spelled = "attachment:notes.txt";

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
}
