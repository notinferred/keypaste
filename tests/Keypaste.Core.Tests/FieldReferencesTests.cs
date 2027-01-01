using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A Reference keeps KeePass's <c>{REF:…@I:…}</c> for a standard field and a <c>kp:///</c> item reference with the item's UUID for a custom
/// one, and only a whole value that names one item is followed.
/// </summary>
[Trait("Level", "Unit")]
public sealed class FieldReferencesTests
{
    private const string _uuid = "46C9B1FFBD4ABC4BBB260C6190BAD20C";

    private static readonly EntryName _stripe = new("work", "Stripe") { Uuid = _uuid };

    [Theory]
    [InlineData("title", "{REF:T@I:" + _uuid + "}")]
    [InlineData("username", "{REF:U@I:" + _uuid + "}")]
    [InlineData("password", "{REF:P@I:" + _uuid + "}")]
    [InlineData("url", "{REF:A@I:" + _uuid + "}")]
    [InlineData("notes", "{REF:N@I:" + _uuid + "}")]
    public void A_standard_field_is_referenced_as_KeePassXC_writes_it_and_read_back(string field, string written)
    {
        Assert.Equal(written, FieldReferences.To(_stripe, field));
        Assert.True(FieldReferences.TryTarget(written, out var target));
        Assert.Equal(new ReferenceTarget(_uuid, field), target);
    }

    [Fact]
    public void A_lower_case_reference_reads_as_the_same_target()
    {
        Assert.True(FieldReferences.MayBeReference("{ref:p@i:46c9b1ffbd4abc4bbb260c6190bad20c}"));
        Assert.True(FieldReferences.TryTarget("{ref:p@i:" + "46c9b1ffbd4abc4bbb260c6190bad20c" + "}", out var target));
        Assert.Equal(new ReferenceTarget(_uuid, "password"), target);
    }

    [Theory]
    [InlineData("STRIPE_KEY", "kp:///work/Stripe?id=" + _uuid + "#STRIPE_KEY")]
    [InlineData("Secret key", "kp:///work/Stripe?id=" + _uuid + "#Secret%20key")]
    public void A_custom_field_is_referenced_as_a_kp_reference_with_the_items_UUID(string field, string written)
    {
        Assert.Equal(written, FieldReferences.To(_stripe, field));
        Assert.True(FieldReferences.IsReference(written));
        Assert.True(FieldReferences.TryTarget(written, out var target));
        Assert.Equal(new ReferenceTarget(_uuid, field), target);
    }

    [Fact]
    public void A_run_reference_keeps_its_field_and_takes_an_items_UUID()
    {
        Assert.True(KpReferences.TryParse("kp:///work/Stripe?id=" + "46c9b1ffbd4abc4bbb260c6190bad20c" + "#STRIPE_KEY", out var parsed, out var error), error);
        Assert.Equal(new EntryReference(new EntryName("work", "Stripe"), "STRIPE_KEY", _uuid), parsed);
        Assert.Equal("kp:///work/Stripe?id=" + _uuid + "#STRIPE_KEY", parsed.ToString());
        Assert.False(KpReferences.TryParse("kp:///work/Stripe#Secret%20key", out _, out _));
        Assert.False(KpReferences.TryParse("kp:///work/Stripe?id=46C9#STRIPE_KEY", out _, out _));
    }

    [Theory]
    [InlineData("{REF:P@T:Stripe}")]
    [InlineData("{REF:A@O:needle}")]
    [InlineData("{REF:I@I:" + _uuid + "}")]
    [InlineData("kp://acme-api/dev/STRIPE_KEY")]
    [InlineData("kp:///work/Stripe")]
    [InlineData("kp:///work/Stripe#STRIPE_KEY")]
    public void A_reference_that_names_no_one_item_is_a_reference_keypaste_does_not_follow(string value)
    {
        Assert.True(FieldReferences.IsReference(value));
        Assert.True(FieldReferences.MayBeReference(value));
        Assert.False(FieldReferences.TryTarget(value, out _));
    }

    [Theory]
    [InlineData("{REF:O@I:" + _uuid + "}")]
    [InlineData("see {REF:P@I:" + _uuid + "}")]
    [InlineData("{REF:P@I:" + _uuid + "} ")]
    [InlineData("kp:///work/Stripe?id=abc#STRIPE_KEY")]
    [InlineData("sk-live-1")]
    public void A_value_that_is_not_a_whole_reference_is_not_one(string value)
    {
        Assert.False(FieldReferences.IsReference(value));
        Assert.False(FieldReferences.TryTarget(value, out _));
    }

    [Fact]
    public void A_reference_names_its_item_by_UUID_and_a_field_an_agent_may_name()
    {
        Assert.Throws<ArgumentException>(() => FieldReferences.To(new EntryName("work", "Stripe"), "password"));
        Assert.Throws<ArgumentException>(() => FieldReferences.To(_stripe, "otp"));
        Assert.Throws<ArgumentException>(() => FieldReferences.To(_stripe, "Password"));
    }

    [Fact]
    public void Collecting_links_reads_every_wanted_field_KeePass_has_and_never_O()
    {
        HashSet<string> uuids = [];

        FieldReferences.Collect("{REF:O@I:" + _uuid + "} {REF:I@I:00000000000000000000000000000001}", uuids);

        Assert.Equal(["00000000000000000000000000000001"], uuids);
    }
}
