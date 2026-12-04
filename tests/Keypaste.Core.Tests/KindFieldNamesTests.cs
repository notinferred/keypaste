using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A card's expiry joins into one <c>MM/YY</c> only from a month and a year it can tell, and the set's secrets are protected.</summary>
[Trait("Level", "Unit")]
public sealed class KindFieldNamesTests
{
    [Theory]
    [InlineData("4", "2030", "04/30")]
    [InlineData("04", "30", "04/30")]
    [InlineData("12", "2000", "12/00")]
    [InlineData(" 1 ", " 2099 ", "01/99")]
    public void A_month_and_a_year_of_this_century_join_as_MM_YY(string month, string year, string expiry) =>
        Assert.Equal(expiry, KindFieldNames.CardExpiry(month, year));

    [Theory]
    [InlineData("0", "2030")]
    [InlineData("13", "2030")]
    [InlineData("April", "2030")]
    [InlineData("4", "1999")]
    [InlineData("4", "2100")]
    [InlineData("4", "203")]
    [InlineData("4", "")]
    [InlineData("", "2030")]
    [InlineData("-4", "2030")]
    public void Anything_else_joins_as_nothing_so_the_caller_keeps_both(string month, string year) =>
        Assert.Null(KindFieldNames.CardExpiry(month, year));

    [Theory]
    [InlineData(KindFieldNames.Number)]
    [InlineData(KindFieldNames.SecurityCode)]
    [InlineData(KindFieldNames.Pin)]
    [InlineData(KindFieldNames.PrivateKey)]
    [InlineData(KindFieldNames.Options)]
    [InlineData(DatabaseEngines.UrlField)]
    public void A_secret_of_the_set_is_protected(string name) => Assert.True(KindFieldNames.IsProtected(name));

    [Theory]
    [InlineData(KindFieldNames.CardholderName)]
    [InlineData(KindFieldNames.ExpirationDate)]
    [InlineData(KindFieldNames.Address)]
    [InlineData(KindFieldNames.City)]
    [InlineData(KindFieldNames.PublicKey)]
    [InlineData(KindFieldNames.NetworkName)]
    [InlineData(IndexedEntry.HostField)]
    public void A_plain_field_of_the_set_is_not(string name) => Assert.False(KindFieldNames.IsProtected(name));

    [Theory]
    [InlineData(KindFieldNames.Brand, ItemKind.Card)]
    [InlineData(KindFieldNames.Company, ItemKind.Identity)]
    [InlineData(KindFieldNames.Country, ItemKind.Identity)]
    [InlineData(KindFieldNames.KeyType, ItemKind.SshKey)]
    public void A_name_of_one_kinds_set_is_plain_only_on_that_kind(string name, ItemKind kind)
    {
        Assert.True(KnownPlainFields.IsPlain(name, isProtected: false, kind));
        Assert.All(Enum.GetValues<ItemKind>().Where(other => other != kind), other => Assert.False(KnownPlainFields.IsPlain(name, isProtected: false, other)));
    }
}
