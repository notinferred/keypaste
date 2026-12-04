using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Which type a new field takes from its name, how a field shows, and the tokens a type is stored as.</summary>
[Trait("Level", "Unit")]
public sealed class FieldTypesTests
{
    [Theory]
    [InlineData("GITHUB_TOKEN")]
    [InlineData("apiKey")]
    [InlineData("db-password")]
    [InlineData("Pass")]
    [InlineData("SECRET2")]
    [InlineData("Admin PWD")]
    [InlineData("Passport")]
    [InlineData("Keyboard")]
    [InlineData("Monkey")]
    [InlineData("Card PIN")]
    [InlineData("CVV")]
    [InlineData("Wallet seed")]
    [InlineData("mnemonic")]
    [InlineData("Authorization")]
    [InlineData("Credentials")]
    [InlineData("PRIVATE_SSH")]
    [InlineData("client cert")]
    [InlineData("backup otp")]
    [InlineData("")]
    [InlineData("   ")]
    public void A_new_field_whose_name_holds_a_secret_word_anywhere_or_no_name_is_hidden(string name) =>
        Assert.Equal(FieldType.Hidden, FieldTypes.ForNewField(name));

    [Theory]
    [InlineData("Region")]
    [InlineData("Zone")]
    [InlineData("Host")]
    [InlineData("Email")]
    [InlineData("Public key")]
    [InlineData("Expiration date")]
    public void A_new_field_with_a_known_plain_name_or_no_secret_word_is_text(string name) =>
        Assert.Equal(FieldType.Text, FieldTypes.ForNewField(name));

    [Fact]
    public void A_protected_field_shows_hidden_whatever_type_it_stores_but_a_one_time_code()
    {
        Assert.Equal(FieldType.Hidden, FieldTypes.ShownAs(new EntryField("Region", IsProtected: true, IsReadOnly: false) { Type = FieldType.Text }, ItemKind.None));
        Assert.Equal(FieldType.Hidden, FieldTypes.ShownAs(new EntryField("Host", IsProtected: true, IsReadOnly: false), ItemKind.None));
        Assert.Equal(FieldType.OneTimeCode, FieldTypes.ShownAs(new EntryField("Code", IsProtected: true, IsReadOnly: false) { Type = FieldType.OneTimeCode }, ItemKind.None));
    }

    [Fact]
    public void An_unprotected_field_shows_its_stored_type_else_text_when_known_plain_else_hidden()
    {
        Assert.Equal(FieldType.Url, FieldTypes.ShownAs(new EntryField("Login page", IsProtected: false, IsReadOnly: false) { Type = FieldType.Url }, ItemKind.None));
        Assert.Equal(FieldType.Hidden, FieldTypes.ShownAs(new EntryField("Host", IsProtected: false, IsReadOnly: false) { Type = FieldType.Hidden }, ItemKind.None));
        Assert.Equal(FieldType.Text, FieldTypes.ShownAs(new EntryField("Host", IsProtected: false, IsReadOnly: false), ItemKind.None));
        Assert.Equal(FieldType.Hidden, FieldTypes.ShownAs(new EntryField("Region", IsProtected: false, IsReadOnly: false), ItemKind.None));
    }

    [Fact]
    public void A_name_of_one_kinds_set_shows_as_text_only_on_an_item_of_that_kind()
    {
        Assert.Equal(FieldType.Text, FieldTypes.ShownAs(new EntryField("Brand", IsProtected: false, IsReadOnly: false), ItemKind.Card));
        Assert.Equal(FieldType.Hidden, FieldTypes.ShownAs(new EntryField("Brand", IsProtected: false, IsReadOnly: false), ItemKind.Login));
        Assert.Equal(FieldType.Text, FieldTypes.ShownAs(new EntryField("Company", IsProtected: false, IsReadOnly: false), ItemKind.Identity));
        Assert.Equal(FieldType.Hidden, FieldTypes.ShownAs(new EntryField("Company", IsProtected: false, IsReadOnly: false), ItemKind.Environment));
    }

    [Fact]
    public void Only_hidden_and_one_time_code_are_secret()
    {
        Assert.Equal([FieldType.Hidden, FieldType.OneTimeCode], Enum.GetValues<FieldType>().Where(FieldTypes.IsSecret));
    }

    [Theory]
    [InlineData(FieldType.Text, "text")]
    [InlineData(FieldType.Hidden, "hidden")]
    [InlineData(FieldType.Url, "url")]
    [InlineData(FieldType.Email, "email")]
    [InlineData(FieldType.Date, "date")]
    [InlineData(FieldType.Multiline, "multiline")]
    [InlineData(FieldType.OneTimeCode, "otp")]
    [InlineData(FieldType.Checkbox, "checkbox")]
    public void Each_type_is_stored_as_its_token_and_read_back(FieldType type, string token)
    {
        Assert.Equal(token, FieldTypes.Name(type));
        Assert.True(FieldTypes.TryParse(token, out var parsed), $"'{token}' did not parse");
        Assert.Equal(type, parsed);
    }

    [Theory]
    [InlineData("Text")]
    [InlineData("TEXT")]
    [InlineData("password")]
    [InlineData("")]
    [InlineData(" text")]
    [InlineData("0")]
    public void A_token_that_is_not_one_of_them_spelled_exactly_reads_as_no_type(string token) =>
        Assert.False(FieldTypes.TryParse(token, out _), $"'{token}' parsed");

    [Theory]
    [InlineData("true", true)]
    [InlineData(" TRUE ", true)]
    [InlineData("True", true)]
    [InlineData("false", false)]
    [InlineData("yes", false)]
    [InlineData("1", false)]
    [InlineData("", false)]
    public void Only_true_in_any_case_is_checked(string value, bool isChecked) =>
        Assert.Equal(isChecked, FieldTypes.IsChecked(value));

    [Fact]
    public void A_checkbox_keeps_true_or_false()
    {
        Assert.Equal("true", FieldTypes.Checkbox(true));
        Assert.Equal("false", FieldTypes.Checkbox(false));
    }

    [Fact]
    public void A_date_reads_only_as_year_month_day()
    {
        Assert.True(FieldTypes.TryReadDate("2026-02-28", out var date));
        Assert.Equal(new DateOnly(2026, 2, 28), date);
        Assert.Equal("2026-02-28", date.ToString(FieldTypes.DateFormat, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("28/02/2026")]
    [InlineData("2026-2-28")]
    [InlineData("2026-02-30")]
    [InlineData(" 2026-02-28")]
    [InlineData("")]
    public void Anything_else_does_not_read_as_a_date(string value) =>
        Assert.False(FieldTypes.TryReadDate(value, out _), $"'{value}' read as a date");
}
