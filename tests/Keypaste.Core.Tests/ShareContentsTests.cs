using Keypaste.Core.Online;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a link carries, the whole item or the fields named, whatever a field is called.</summary>
[Trait("Level", "Integration")]
public sealed class ShareContentsTests : IDisposable
{
    private readonly ShareFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    /// <summary>A field called like the words for the whole item or the login goes alone, and the record and the log say it was that field.</summary>
    [Theory]
    [InlineData("item")]
    [InlineData("login")]
    public async Task A_field_called_like_a_word_is_shared_alone_and_recorded_as_that_field(string name)
    {
        Plant(name);

        var (outcome, fields) = await ShareAsync(ShareContents.Of(name));

        Assert.Equal([(name, "SENTINEL-NAMED-FIELD")], fields);
        Assert.Equal($"field {name}", outcome.Info!.Field);
        using var vault = _fixture.Open();
        Assert.Equal($"field {name}", Assert.Single(new ShareStore(vault).List()).Field);
        Assert.Contains($"\"field\":\"field {name}\"", _fixture.AuditText(), StringComparison.Ordinal);
    }

    /// <summary>The whole item and the login go on carrying what they did and being recorded by their words, as shares made earlier are.</summary>
    [Fact]
    public async Task The_whole_item_and_the_login_are_recorded_by_their_words()
    {
        Plant("item");

        var (whole, everything) = await ShareAsync(ShareContents.Whole);
        var (login, three) = await ShareAsync(ShareContents.Login);

        Assert.Equal(("item", "login"), (whole.Info!.Field, login.Info!.Field));
        Assert.Equal(["username", "password", "url", "item"], everything.Select(field => field.Name));
        Assert.Equal(["username", "password", "url"], three.Select(field => field.Name));
    }

    [Fact]
    public void No_two_contents_a_word_could_confuse_are_written_alike()
    {
        ShareContents[] contents =
        [
            ShareContents.Whole, ShareContents.Login, ShareContents.Of("item"), ShareContents.Of("login"), ShareContents.Of("field item"),
            ShareContents.Of("password"), ShareContents.Of("item", "password"),
        ];

        Assert.Equal(["item", "login", "field item", "field login", "field field item", "password", "item, password"], contents.Select(each => each.Text));
        Assert.Equal(contents.Length, contents.Distinct().Count());
        Assert.Equal((ShareContents.Whole, ShareContents.Login), (ShareContents.OfWord("item"), ShareContents.OfWord("login")));
        Assert.Equal(ShareContents.Of("username", "password", "url"), ShareContents.Login);
        Assert.Throws<ArgumentException>(() => ShareContents.Of());
    }

    [Theory]
    [InlineData("username\npassword")]
    [InlineData("")]
    public void A_text_holding_a_line_break_or_nothing_is_no_field(string text) =>
        Assert.NotNull(ShareService.Validate(ShareFixture.Request(ShareFixture.Chase) with { Contents = ShareContents.Of(text) }));

    private void Plant(string name)
    {
        using var vault = _fixture.Open();
        Assert.True(vault.SetFields(ShareFixture.Chase, [new FieldWrite(name, "SENTINEL-NAMED-FIELD", Type: FieldType.Secret)]));
        vault.Save();
    }

    private async Task<(ShareOutcome Outcome, IReadOnlyList<(string Name, string Value)> Fields)> ShareAsync(ShareContents contents)
    {
        using var vault = _fixture.Open();
        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(ShareFixture.Chase) with { Contents = contents }, CancellationToken.None);
        Assert.True(outcome.Ok, outcome.Message);
        Assert.True(ShareLink.TryParse(outcome.Link!, out var id, out var key));
        Assert.True(ShareCrypto.TryOpen(_fixture.Server.Shares[id].Envelope, key, [], out var payload, out var refusal), refusal);
        return (outcome, [.. payload.Fields.Select(field => (field.Name, field.Value))]);
    }
}
