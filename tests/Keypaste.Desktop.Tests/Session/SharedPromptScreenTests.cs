using Keypaste.Core.Audit;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Every open vault's prompts share one screen, which each vault's Show the prompt and its asking read whatever vault asked; a
/// vault that stops answering withdraws its own prompt from it, so no vault still open shows or brings forward a prompt left behind.
/// </summary>
[Trait("Level", "UI")]
public sealed class SharedPromptScreenTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("lock")]
    [InlineData("quit")]
    public Task A_vault_that_stops_answering_takes_its_prompt_off_the_screen_the_vault_still_unlocked_shares(string how) =>
        HeadlessSession.On(async () =>
        {
            await using var asking = await PromptedApp.StartAsync();
            await using var other = await PromptedApp.StartAsync(screen: asking.Screen);
            var reply = asking.Ask();
            var window = await asking.PromptAsync();

            Assert.True(asking.Screen.IsAsking);
            Assert.True(asking.Authority.IsAsking);
            Assert.True(other.Authority.IsAsking, "the vault still unlocked did not see the prompt on the screen they share");
            Assert.True(asking.Authority.ShowPrompt());
            Assert.True(other.Authority.ShowPrompt());

            if (how == "lock")
            {
                asking.Authority.Session.Lock(VaultLockReason.Manual);
            }
            else
            {
                asking.Authority.Dispose();
            }

            var answered = await reply.WaitAsync(_wait, Token);

            Assert.NotNull(answered);
            Assert.Equal((AuditDecision.Denied, AuditMethod.VaultLocked), (answered.Decision, answered.Method));
            Assert.Null(answered.Value);
            await PromptedApp.WithdrawnAsync(window);
            await PromptedApp.UntilAsync(() => !asking.Screen.IsAsking);
            Assert.True(other.Authority.Session.IsUnlocked);
            Assert.False(other.Authority.IsAsking);
            Assert.False(other.Authority.ShowPrompt());
            Assert.False(asking.Authority.IsAsking);
            Assert.False(asking.Authority.ShowPrompt());
        });
}
