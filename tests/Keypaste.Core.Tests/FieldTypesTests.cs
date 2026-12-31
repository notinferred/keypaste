using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What each field type decides, how a field shows, the fixed types of standard fields, and the tokens a type is stored as.</summary>
[Trait("Level", "Unit")]
public sealed class FieldTypesTests
{
    /// <summary>Each type's descriptor, as PRODUCT's Field types and the decisions of 2026-12-14 set them.</summary>
    public static TheoryData<FieldType, string, FieldMenuGroup, bool, AccessRule, ReleaseForm> Descriptors => new()
    {
        { FieldType.Text, "text", FieldMenuGroup.CanBeShown, false, AccessRule.Allow, ReleaseForm.Value },
        { FieldType.Url, "url", FieldMenuGroup.CanBeShown, false, AccessRule.Allow, ReleaseForm.Value },
        { FieldType.Email, "email", FieldMenuGroup.CanBeShown, false, AccessRule.Allow, ReleaseForm.Value },
        { FieldType.Date, "date", FieldMenuGroup.CanBeShown, false, AccessRule.Allow, ReleaseForm.Value },
        { FieldType.Checkbox, "checkbox", FieldMenuGroup.CanBeShown, false, AccessRule.Allow, ReleaseForm.Value },
        { FieldType.Secret, "secret", FieldMenuGroup.Asked, true, AccessRule.Ask, ReleaseForm.Value },
        { FieldType.Note, "note", FieldMenuGroup.Asked, false, AccessRule.Ask, ReleaseForm.Value },
        { FieldType.File, "file", FieldMenuGroup.Asked, false, AccessRule.Ask, ReleaseForm.Value },
        { FieldType.Certificate, "certificate", FieldMenuGroup.Asked, true, AccessRule.Ask, ReleaseForm.Value },
        { FieldType.OneTimeCode, "otp", FieldMenuGroup.Special, false, AccessRule.Ask, ReleaseForm.CurrentCode },
        { FieldType.PrivateKey, "private-key", FieldMenuGroup.Special, true, AccessRule.Block, ReleaseForm.Never },
        { FieldType.Passkey, "passkey", FieldMenuGroup.Special, false, AccessRule.Block, ReleaseForm.Never },
        { FieldType.Reference, "reference", FieldMenuGroup.Special, false, AccessRule.Ask, ReleaseForm.Value },
    };

    [Theory]
    [MemberData(nameof(Descriptors))]
    public void Each_type_has_its_token_group_starts_hidden_default_rule_and_release_form(
        FieldType type, string token, FieldMenuGroup group, bool startsHidden, AccessRule rule, ReleaseForm release)
    {
        Assert.Equal(new FieldTypeDescriptor(type, token, group, startsHidden, rule, release), FieldTypes.Of(type));
        Assert.Equal(token, FieldTypes.Token(type));
        Assert.True(FieldTypes.TryParse(token, out var parsed), $"'{token}' did not parse");
        Assert.Equal(type, parsed);
    }

    [Fact]
    public void Every_type_has_one_descriptor_listed_by_menu_group()
    {
        Assert.Equal(Enum.GetValues<FieldType>().Order(), FieldTypes.All.Select(descriptor => descriptor.Type).Order());
        Assert.Equal(FieldTypes.All.Count, FieldTypes.All.Select(descriptor => descriptor.Token).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(FieldTypes.All.OrderBy(descriptor => descriptor.Group).Select(descriptor => descriptor.Type), FieldTypes.All.Select(descriptor => descriptor.Type));
    }

    [Fact]
    public void Only_the_types_that_can_be_shown_are_fingerprinted()
    {
        Assert.Equal(
            [FieldType.Text, FieldType.Url, FieldType.Email, FieldType.Date, FieldType.Checkbox],
            FieldTypes.All.Where(descriptor => descriptor.IsFingerprinted).Select(descriptor => descriptor.Type));
    }

    /// <summary>Protection in the file hides a field whatever its type but a note, an item's own or a custom one, which only the person hides.</summary>
    [Fact]
    public void A_protected_field_starts_hidden_and_shows_no_value_unless_it_is_a_note()
    {
        foreach (var type in Enum.GetValues<FieldType>())
        {
            var field = new EntryField("Memo", IsProtected: true, IsReadOnly: false) { Type = type };
            Assert.Equal(type != FieldType.Note, FieldDisplay.StartsHidden(field, ItemKind.None));
            Assert.Equal(type == FieldType.Note, FieldDisplay.ShowsValue(field, ItemKind.None));
        }

        Assert.False(FieldDisplay.StartsHidden(new EntryField("Notes", IsProtected: true, IsReadOnly: false) { Type = FieldType.Note }, ItemKind.None));
        AssertHidden(new EntryField("Memo", IsProtected: true, IsReadOnly: false));
        AssertHidden(new EntryField("Memo", IsProtected: true, IsReadOnly: false) { Type = FieldType.Note, IsTypeGuessed = true });
        AssertHidden(new EntryField("Memo", IsProtected: false, IsReadOnly: false) { Type = FieldType.Note, IsTypeGuessed = true });
        AssertHidden(new EntryField("Address", IsProtected: true, IsReadOnly: false) { Type = FieldType.Note, IsTypeGuessed = true });
        Assert.True(FieldDisplay.ShowsValue(new EntryField("Address", IsProtected: false, IsReadOnly: false) { Type = FieldType.Note, IsTypeGuessed = true }, ItemKind.None));

        Assert.False(FieldDisplay.StartsHidden(new EntryField("Memo", IsProtected: false, IsReadOnly: false) { Type = FieldType.Text }, ItemKind.None));
    }

    /// <summary>A mark hides a note, an item's own or a custom one, whatever its protection.</summary>
    [Theory]
    [InlineData("Notes", false)]
    [InlineData("Notes", true)]
    [InlineData("Memo", false)]
    [InlineData("Memo", true)]
    public void A_marked_note_starts_hidden_and_shows_no_value(string name, bool isProtected) =>
        AssertHidden(new EntryField(name, isProtected, IsReadOnly: false) { Type = FieldType.Note, IsMarkedHidden = true });

    private static void AssertHidden(EntryField field)
    {
        Assert.True(FieldDisplay.StartsHidden(field, ItemKind.None), $"{field} starts shown");
        Assert.False(FieldDisplay.ShowsValue(field, ItemKind.None), $"{field} shows its value");
    }

    [Fact]
    public void A_type_that_is_not_defined_has_no_descriptor() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => FieldTypes.Of((FieldType)99));

    [Fact]
    public void A_protected_field_shows_as_secret_unless_its_type_is_a_special_one()
    {
        Assert.Equal(FieldType.Secret, FieldDisplay.ShownAs(new EntryField("Region", IsProtected: true, IsReadOnly: false) { Type = FieldType.Text }, ItemKind.None));
        Assert.Equal(FieldType.Note, FieldDisplay.ShownAs(new EntryField("Lines", IsProtected: true, IsReadOnly: false) { Type = FieldType.Note }, ItemKind.None));
        Assert.Equal(FieldType.Certificate, FieldDisplay.ShownAs(new EntryField("TLS", IsProtected: true, IsReadOnly: false) { Type = FieldType.Certificate }, ItemKind.None));
        Assert.Equal(FieldType.Secret, FieldDisplay.ShownAs(new EntryField("Host", IsProtected: true, IsReadOnly: false), ItemKind.None));
        Assert.Equal(FieldType.OneTimeCode, FieldDisplay.ShownAs(new EntryField("Code", IsProtected: true, IsReadOnly: false) { Type = FieldType.OneTimeCode }, ItemKind.None));
        Assert.Equal(FieldType.PrivateKey, FieldDisplay.ShownAs(new EntryField("SSH", IsProtected: true, IsReadOnly: false) { Type = FieldType.PrivateKey }, ItemKind.None));
    }

    [Fact]
    public void An_unprotected_field_shows_its_stored_type_else_text_when_known_plain_else_secret()
    {
        Assert.Equal(FieldType.Url, FieldDisplay.ShownAs(new EntryField("Login page", IsProtected: false, IsReadOnly: false) { Type = FieldType.Url }, ItemKind.None));
        Assert.Equal(FieldType.Secret, FieldDisplay.ShownAs(new EntryField("Host", IsProtected: false, IsReadOnly: false) { Type = FieldType.Secret }, ItemKind.None));
        Assert.Equal(FieldType.Text, FieldDisplay.ShownAs(new EntryField("Host", IsProtected: false, IsReadOnly: false), ItemKind.None));
        Assert.Equal(FieldType.Secret, FieldDisplay.ShownAs(new EntryField("Region", IsProtected: false, IsReadOnly: false), ItemKind.None));
    }

    [Fact]
    public void A_name_of_one_kinds_set_shows_as_text_only_on_an_item_of_that_kind()
    {
        Assert.Equal(FieldType.Text, FieldDisplay.ShownAs(new EntryField("Brand", IsProtected: false, IsReadOnly: false), ItemKind.Card));
        Assert.Equal(FieldType.Secret, FieldDisplay.ShownAs(new EntryField("Brand", IsProtected: false, IsReadOnly: false), ItemKind.Login));
        Assert.Equal(FieldType.Text, FieldDisplay.ShownAs(new EntryField("Company", IsProtected: false, IsReadOnly: false), ItemKind.Identity));
        Assert.Equal(FieldType.Secret, FieldDisplay.ShownAs(new EntryField("Company", IsProtected: false, IsReadOnly: false), ItemKind.Project));
    }

    [Theory]
    [InlineData("Password", FieldType.Secret)]
    [InlineData("UserName", FieldType.Text)]
    [InlineData("URL", FieldType.Url)]
    [InlineData("Notes", FieldType.Note)]
    [InlineData("Title", null)]
    [InlineData("password", null)]
    public void A_standard_field_has_its_fixed_type(string field, FieldType? type) =>
        Assert.Equal(type, FieldTypes.OfStandard(field));

    [Theory]
    [InlineData(ItemKind.Card, KindFieldNames.Number, FieldType.Secret)]
    [InlineData(ItemKind.Card, KindFieldNames.SecurityCode, FieldType.Secret)]
    [InlineData(ItemKind.Card, KindFieldNames.Pin, FieldType.Secret)]
    [InlineData(ItemKind.Card, KindFieldNames.CardholderName, FieldType.Text)]
    [InlineData(ItemKind.Card, KindFieldNames.ExpirationDate, FieldType.Date)]
    [InlineData(ItemKind.Identity, KindFieldNames.FirstName, FieldType.Text)]
    [InlineData(ItemKind.Identity, KindFieldNames.Address, FieldType.Text)]
    [InlineData(ItemKind.Identity, KindFieldNames.Email, FieldType.Email)]
    [InlineData(ItemKind.Identity, "Passport number", null)]
    [InlineData(ItemKind.Login, KindFieldNames.Number, null)]
    public void A_cards_and_an_identitys_own_fields_have_their_fixed_types(ItemKind kind, string field, FieldType? type) =>
        Assert.Equal(type, FieldTypes.OfKindField(kind, field));

    [Theory]
    [InlineData("Text")]
    [InlineData("TEXT")]
    [InlineData("password")]
    [InlineData("")]
    [InlineData(" text")]
    [InlineData("0")]
    [InlineData("hidden")]
    [InlineData("multiline")]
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

    /// <summary>A guess never cuts a value of several lines, and never turns a code's setup into a Note, which would release it.</summary>
    [Theory]
    [InlineData(FieldType.Text, "a\nb", FieldType.Note)]
    [InlineData(FieldType.Url, "a\rb", FieldType.Note)]
    [InlineData(FieldType.Text, "a", FieldType.Text)]
    [InlineData(FieldType.Secret, "a\nb", FieldType.Secret)]
    [InlineData(FieldType.PrivateKey, "a\nb", FieldType.PrivateKey)]
    [InlineData(FieldType.OneTimeCode, "a\nb", FieldType.OneTimeCode)]
    [InlineData(FieldType.Passkey, "a\nb", FieldType.Passkey)]
    public void A_value_of_several_lines_is_guessed_a_type_that_keeps_them(FieldType guessed, string value, FieldType given) =>
        Assert.Equal(given, FieldTypes.KeepingLines(guessed, value));

    /// <summary>Only an attachment is a File, and a Passkey has no value to type, so a text field is offered neither.</summary>
    [Fact]
    public void A_text_field_can_be_given_every_type_but_File_and_Passkey() =>
        Assert.Equal([FieldType.File, FieldType.Passkey], FieldTypes.All.Select(descriptor => descriptor.Type).Where(type => !FieldTypes.IsForText(type)));

    /// <summary>What a type takes doesn't follow from how it shows: a Note is readable and takes several lines.</summary>
    [Fact]
    public void Only_a_note_and_the_types_that_start_hidden_take_several_lines() =>
        Assert.Equal(
            [FieldType.Certificate, FieldType.Note, FieldType.PrivateKey, FieldType.Secret],
            FieldTypes.All.Select(descriptor => descriptor.Type).Where(FieldTypes.TakesLines).OrderBy(type => type.ToString(), StringComparer.Ordinal));
}
