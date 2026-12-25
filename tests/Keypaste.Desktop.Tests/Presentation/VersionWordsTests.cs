using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Xunit;

namespace Keypaste.Desktop.Tests.Presentation;

/// <summary>What History's row says of a version: the fields by name, and less where the versions don't tell.</summary>
[Trait("Level", "Unit")]
public sealed class VersionWordsTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void It_names_each_field_by_what_was_done_to_it_and_sets_machine_names_apart()
    {
        var words = Of([
            new(FieldChangeKind.Removed, "Region"), new(FieldChangeKind.Renamed, "STRIPE_KEY", "API_KEY"), new(FieldChangeKind.Changed, "Password"),
            new(FieldChangeKind.Changed, "DATABASE_URL"), new(FieldChangeKind.Added, "UserName")]);

        Assert.Equal("Changed Password, DATABASE_URL · Added Username · Renamed API_KEY to STRIPE_KEY · Removed Region", words.What);
        Assert.Equal("STRIPE_KEY|DATABASE_URL|API_KEY", words.MachineNames);
    }

    /// <summary>A name another program wrote can hold what a screen must not draw.</summary>
    [Fact]
    public void A_field_name_is_drawn_without_its_control_characters() =>
        Assert.DoesNotContain(Of([new(FieldChangeKind.Added, "one\ntwo\u202E")]).What, sign => sign is '\n' or '\u202E');

    [Fact]
    public void It_says_no_more_than_the_versions_tell()
    {
        var version = new ItemVersion(_now.UtcDateTime, []);

        Assert.Equal("Created", VersionWords.Of(version with { IsOldest = true, IsCreation = true }, _now).What);
        Assert.Equal("Oldest version kept", VersionWords.Of(version with { IsOldest = true }, _now).What);
        Assert.Equal("Kept by a merge", VersionWords.Of(version with { IsFromMerge = true }, _now).What);
        Assert.Equal("Changed Tags", VersionWords.Of(version with { TagsChanged = true }, _now).What);
        Assert.Equal("Changed other details", VersionWords.Of(version with { OtherDetailsChanged = true }, _now).What);
        Assert.Equal("No field changed", VersionWords.Of(version, _now).What);
    }

    [Fact]
    public void An_attachment_keeps_its_own_name_though_a_field_has_it() =>
        Assert.Equal("Changed Website, URL", Of([new(FieldChangeKind.Changed, "URL"), new(FieldChangeKind.Changed, "URL") { IsAttachment = true }]).What);

    /// <summary>A passkey is one row on the item's page, whatever fields KeePassXC keeps it in.</summary>
    [Theory]
    [InlineData(FieldChangeKind.Added, FieldChangeKind.Added, "Added Region, Passkey")]
    [InlineData(FieldChangeKind.Changed, FieldChangeKind.Added, "Changed Passkey · Added Region")]
    [InlineData(FieldChangeKind.Removed, FieldChangeKind.Removed, "Added Region · Removed Passkey")]
    public void A_passkeys_parts_read_as_one(FieldChangeKind key, FieldChangeKind account, string said) => Assert.Equal(said, Of([
        new(FieldChangeKind.Added, "Region"), new(key, "KPEX_PASSKEY_PRIVATE_KEY_PEM"), new(account, "KPEX_PASSKEY_USERNAME")]).What);

    private static VersionWords Of(FieldChange[] changes) => VersionWords.Of(new ItemVersion(_now.UtcDateTime, changes), _now);
}
