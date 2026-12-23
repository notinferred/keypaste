using Keypaste.Core;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Presentation;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// Hide a revealed value after, on the secret path (THREATS T-25): once it passes untouched it masks every secret of the item's open Edit,
/// leaving the edit open and what was typed in it; the person's next key or click shows them again for another stretch.
/// </summary>
[Trait("Level", "Integration")]
public sealed class HideRevealedAfterTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _password = "SENTINEL-TIMER-PASSWORD-2f7a";

    private static readonly EntryName _item = new(string.Empty, "github");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-hide-after-").FullName;
    private readonly string _vaultPath;

    public HideRevealedAfterTests()
    {
        _vaultPath = Path.Combine(_directory, "vault.kdbx");
        KeePassInterop.WriteForeignUnchecked(_vaultPath, System.Text.Encoding.UTF8.GetBytes(_master), null, "AES-KDF", "AES-256");

        using var vault = ClaimedVault.Open(_vaultPath, _master);
        vault.AddEntry(new VaultEntry { Title = _item.Title, Password = _password });
        vault.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void It_masks_the_open_edit_once_it_passes_and_a_touch_shows_it_again()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);

        detail.EditCommand.Press();
        context.Clock.Advance(Mask.HideRevealedAfter - TimeSpan.FromSeconds(1));
        Assert.False(detail.IsEditMasked, "the edit masked before its time");

        context.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(detail.IsEditMasked, "Hide a revealed value after did not mask the edit");
        Assert.True(detail.IsEditing, "the timer closed the edit");
        Assert.Equal(_password, detail.NewPassword.Compose());

        detail.EditSecrets.Touched();
        Assert.False(detail.IsEditMasked, "a touch did not show the secrets again");
        context.Clock.Advance(Mask.HideRevealedAfter - TimeSpan.FromSeconds(1));
        Assert.False(detail.IsEditMasked, "a touch did not start the time again");
        context.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(detail.IsEditMasked);

        detail.CancelCommand.Press();
        Assert.False(detail.IsEditMasked, "a closed edit still reads as masked");
        context.Clock.Advance(Mask.HideRevealedAfter);
        Assert.False(detail.IsEditMasked, "a closed edit's timer still fired");
    }

    /// <summary>A pane disposed with its edit open, as the lock disposes it, leaves no timer behind to fire on it.</summary>
    [Fact]
    public void A_pane_disposed_mid_edit_stops_its_timer()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);
        var before = context.Clock.PendingTimers;

        detail.EditCommand.Press();
        Assert.Equal(before + 1, context.Clock.PendingTimers);

        detail.Dispose();
        Assert.Equal(before, context.Clock.PendingTimers);
    }
}
