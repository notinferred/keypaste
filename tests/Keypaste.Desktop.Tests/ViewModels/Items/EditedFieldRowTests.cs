using Keypaste.Core;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>Which field types a row draws masked and keeps protected.</summary>
[Trait("Level", "Unit")]
public sealed class EditedFieldRowTests
{
    [Theory]
    [InlineData(FieldType.Secret)]
    [InlineData(FieldType.Certificate)]
    [InlineData(FieldType.PrivateKey)]
    [InlineData(FieldType.OneTimeCode)]
    [InlineData(FieldType.Passkey)]
    public void A_type_that_starts_hidden_or_is_special_is_masked(FieldType type) =>
        Assert.True(FieldTypeChoice.Masks(type), $"{type} is drawn in the clear");

    [Theory]
    [InlineData(FieldType.Text)]
    [InlineData(FieldType.Url)]
    [InlineData(FieldType.Email)]
    [InlineData(FieldType.Date)]
    [InlineData(FieldType.Checkbox)]
    [InlineData(FieldType.File)]
    [InlineData(FieldType.Note)]
    [InlineData(FieldType.Reference)]
    public void A_type_shown_in_the_clear_a_file_and_a_note_are_not_masked(FieldType type) =>
        Assert.False(FieldTypeChoice.Masks(type), $"{type} is masked");

    [Fact]
    public void A_protected_field_of_a_special_type_shows_masked() =>
        Assert.True(FieldTypeChoice.Masks(FieldDisplay.ShownAs(new EntryField("SSH", IsProtected: true, IsReadOnly: false) { Type = FieldType.PrivateKey }, ItemKind.None)));
}
