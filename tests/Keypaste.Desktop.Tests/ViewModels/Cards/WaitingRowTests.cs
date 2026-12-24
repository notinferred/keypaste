using Keypaste.Core.Ownership;
using Keypaste.Desktop.ViewModels.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Cards;

[Trait("Level", "Rules")]
public sealed class WaitingRowTests
{
    /// <summary>Everything keypaste's own bridge, terminal, relay and app say was asked reads as a sentence on the unlock card and on the unlock screen.</summary>
    [Theory]
    [InlineData(UnlockWaitKind.Agent, "a value", "asked for a value.", "wants")]
    [InlineData(UnlockWaitKind.Agent, "a set of values", "asked for a set of values.", "wants")]
    [InlineData(UnlockWaitKind.Agent, "item names", "asked for item names.", "wants")]
    [InlineData(UnlockWaitKind.Agent, "a search", "asked for a search.", "wants")]
    [InlineData(UnlockWaitKind.Agent, "run npm test", "asked to run npm test.", "wants to")]
    [InlineData(UnlockWaitKind.Agent, "save a value", "asked to save a value.", "wants to")]
    [InlineData(UnlockWaitKind.Agent, "change an item", "asked to change an item.", "wants to")]
    [InlineData(UnlockWaitKind.Agent, "unlock keypaste", "asked to unlock keypaste.", "wants to")]
    [InlineData(UnlockWaitKind.Terminal, "run npm test", "asked to run npm test.", "wants to")]
    [InlineData(UnlockWaitKind.Terminal, "load web (dev)", "asked to load web (dev).", "wants to")]
    [InlineData(UnlockWaitKind.Browser, "fill github.com", "asked to fill github.com.", "wants to")]
    [InlineData(UnlockWaitKind.Browser, "make a password on github.com", "asked to make a password on github.com.", "wants to")]
    [InlineData(UnlockWaitKind.Browser, "add a login", "asked to add a login.", "wants to")]
    public void A_request_reads_as_a_sentence(UnlockWaitKind kind, string asked, string sentence, string wants)
    {
        var row = new WaitingRow(new UnlockWait("token", kind, "Chrome", "/v.kdbx", "key", asked, DateTimeOffset.UnixEpoch));
        Assert.Equal($"Chrome {sentence}", row.CardSentence);
        Assert.Equal(wants, row.Wants);
    }
}
