using Xunit;

namespace Keypaste.Core.Tests;

/// <summary><c>kp://</c> references: one canonical spelling each, and nothing malformed read as one.</summary>
[Trait("Level", "Unit")]
public sealed class KpReferenceTests
{
    [Fact]
    public void An_env_reference_round_trips()
    {
        var text = KpReferences.For("acme-api", "staging", "DATABASE_URL");

        Assert.Equal("kp://acme-api/staging/DATABASE_URL", text);
        Assert.True(KpReferences.TryParse(text, out var reference, out _));
        Assert.Equal(new EnvReference("acme-api", "staging", "DATABASE_URL"), reference);
        Assert.Equal(text, reference.ToString());
    }

    [Theory]
    [InlineData("acme-api", "kp://acme-api/DATABASE_URL")]
    [InlineData("acme api", "kp://acme%20api/DATABASE_URL")]
    [InlineData("café #1", "kp://caf%C3%A9%20%231/DATABASE_URL")]
    public void A_stage_free_reference_round_trips_with_its_project_percent_encoded(string project, string expected)
    {
        var text = KpReferences.For(project, "DATABASE_URL");

        Assert.Equal(expected, text);
        Assert.True(KpReferences.TryParse(text, out var reference, out var error), error);
        Assert.Equal(new StageFreeReference(project, "DATABASE_URL"), reference);
        Assert.Equal(text, reference.ToString());
        Assert.Equal(KpReferences.For(project, "staging", "DATABASE_URL"), ((StageFreeReference)reference).In("staging").ToString());
    }

    [Fact]
    public void The_dev_profile_names_the_flat_project_group()
    {
        Assert.True(KpReferences.TryParse("kp://acme-api/dev/KEY", out var reference, out _));
        Assert.Equal(new EnvReference("acme-api", "dev", "KEY"), reference);
    }

    [Theory]
    [InlineData("", "github", "password", "kp:///github")]
    [InlineData("work/cloud", "aws", "username", "kp:///work/cloud/aws#username")]
    [InlineData("a", "one/two", "password", "kp:///a/one%2Ftwo")]
    [InlineData("a", "hash#tag", "url", "kp:///a/hash%23tag#url")]
    [InlineData("a", "100%", "notes", "kp:///a/100%25#notes")]
    [InlineData("my group", "with space", "password", "kp:///my%20group/with%20space")]
    [InlineData("a", "café", "password", "kp:///a/caf%C3%A9")]
    public void An_entry_reference_round_trips(string group, string title, string field, string expected)
    {
        var entry = new EntryName(group, title);
        var text = KpReferences.For(entry, field);

        Assert.Equal(expected, text);
        Assert.True(KpReferences.TryParse(text, out var reference, out var error), error);
        Assert.Equal(new EntryReference(entry, field), reference);
        Assert.Equal(text, reference.ToString());
    }

    [Fact]
    public void An_explicit_password_fragment_reads_as_the_default()
    {
        Assert.True(KpReferences.TryParse("kp:///github#password", out var reference, out _));
        Assert.Equal("kp:///github", reference.ToString());
    }

    [Theory]
    [InlineData("https://acme-api/dev/KEY")]
    [InlineData("KP://acme-api/dev/KEY")]
    [InlineData("kp:/acme-api/dev/KEY")]
    [InlineData("kp://acme-api//KEY")]
    [InlineData("kp:///a//b")]
    [InlineData("kp:///")]
    [InlineData("kp://")]
    [InlineData("kp://acme-api/bad-key")]
    [InlineData("kp://acme-api/KEY#password")]
    [InlineData("kp://acme%20api/")]
    [InlineData("kp://acme-api/dev/KEY/MORE")]
    [InlineData("kp://acme-api/dev/KEY#password")]
    [InlineData("kp://acme-api/dev/BAD-KEY")]
    [InlineData("kp://acme-api/Dev/KEY")]
    [InlineData("kp://acme-api/dev_x/KEY")]
    [InlineData("kp:///github#secret")]
    [InlineData("kp:///a%2")]
    [InlineData("kp:///a%GG")]
    [InlineData("kp:///a%0A")]
    [InlineData("kp:///a%FF")]
    [InlineData("kp:///a b")]
    [InlineData("kp:///a%2Fb/title")]
    public void A_malformed_reference_is_refused_with_a_reason(string text)
    {
        Assert.False(KpReferences.TryParse(text, out var reference, out var error));
        Assert.Null(reference);
        Assert.NotEmpty(error);
    }

    [Fact]
    public void A_reference_longer_than_2048_characters_is_refused()
    {
        var atLimit = "kp:///" + new string('a', KpReferences.MaximumLength - "kp:///".Length);

        Assert.True(KpReferences.TryParse(atLimit, out _, out _));
        Assert.False(KpReferences.TryParse(atLimit + "a", out _, out var error));
        Assert.Contains("2048", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("env/acme-api", "KEY", "kp:///env/acme-api/KEY")]
    [InlineData("env/acme-api/staging", "KEY", "kp:///env/acme-api/staging/KEY")]
    [InlineData("env/acme-api", ".env", "kp:///env/acme-api/.env")]
    [InlineData("work", "github", "kp:///work/github")]
    public void ForEntry_names_an_entry_by_its_path_under_env_as_anywhere_else(string group, string title, string expected) =>
        Assert.Equal(expected, KpReferences.ForEntry(new EntryName(group, title)));

    [Fact]
    public void ForEntry_carries_the_items_UUID_so_a_field_given_it_is_followed()
    {
        var reference = KpReferences.ForEntry(new EntryName("work", "github") { Uuid = "46C9B1FFBD4ABC4BBB260C6190BAD20C" });

        Assert.Equal("kp:///work/github?id=46C9B1FFBD4ABC4BBB260C6190BAD20C", reference);
        Assert.True(FieldReferences.TryTarget(reference!, out var target));
        Assert.Equal(new ReferenceTarget("46C9B1FFBD4ABC4BBB260C6190BAD20C", "password"), target);
    }

    [Fact]
    public void ForEntry_names_nothing_for_a_reserved_or_untitled_entry()
    {
        Assert.Null(KpReferences.ForEntry(new EntryName(ReservedGroups.Tokens, "t1")));
        Assert.Null(KpReferences.ForEntry(new EntryName("work", string.Empty)));
    }

    [Theory]
    [InlineData("kp://acme-api/staging/DATABASE_URL?id=k3x9p2qa")]
    [InlineData("kp://acme-api/DATABASE_URL?id=k3x9p2qa")]
    public void A_variable_reference_carries_its_id_after_the_name_and_round_trips(string text)
    {
        Assert.True(KpReferences.TryParse(text, out var reference, out var error), error);

        Assert.Equal("k3x9p2qa", reference switch
        {
            EnvReference env => env.Id,
            StageFreeReference free => free.Id,
            _ => null,
        });
        Assert.Equal(text, reference.ToString());
    }

    [Fact]
    public void A_stage_free_reference_keeps_its_id_in_the_stage_a_run_chooses()
    {
        Assert.True(KpReferences.TryParse("kp://acme-api/DATABASE_URL?id=k3x9p2qa", out var reference, out _));

        Assert.Equal(new EnvReference("acme-api", "staging", "DATABASE_URL", "k3x9p2qa"), ((StageFreeReference)reference).In("staging"));
    }

    [Fact]
    public void WithId_writes_the_id_and_leaves_a_reference_without_one_as_it_is()
    {
        Assert.Equal("kp://acme-api/dev/KEY?id=abcdefgh", KpReferences.WithId(KpReferences.For("acme-api", "dev", "KEY"), "abcdefgh"));
        Assert.Equal("kp://acme-api/KEY", KpReferences.WithId(KpReferences.For("acme-api", "KEY"), null));
        Assert.Throws<ArgumentException>(() => KpReferences.WithId("kp://acme-api/KEY", "Not An Id"));
    }

    [Theory]
    [InlineData("kp://acme-api/KEY?id=")]
    [InlineData("kp://acme-api/KEY?id=ABCDEFGH")]
    [InlineData("kp://acme-api/KEY?id=abc")]
    [InlineData("kp://acme-api/KEY?name=abcdefgh")]
    [InlineData("kp://acme-api/KEY?id=abcdefgh&x=1")]
    [InlineData("kp://acme-api/KEY?id=abcd?id=efgh")]
    public void A_query_other_than_one_well_formed_id_is_refused(string text)
    {
        Assert.False(KpReferences.TryParse(text, out _, out var error));
        Assert.Contains("?id=", error, StringComparison.Ordinal);
    }

    [Fact]
    public void An_item_reference_keeps_its_field_after_the_hash_and_takes_no_id()
    {
        Assert.True(KpReferences.TryParse("kp:///work/aws#username", out var reference, out _));
        Assert.Equal(new EntryReference(new EntryName("work", "aws"), "username"), reference);

        Assert.False(KpReferences.TryParse("kp:///work/aws?id=abcdefgh", out _, out _));
    }
}
