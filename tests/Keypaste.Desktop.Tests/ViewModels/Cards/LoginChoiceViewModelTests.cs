using Keypaste.Core.Approval;
using Keypaste.Core.Browser;
using Keypaste.Desktop.ViewModels.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Cards;

/// <summary>
/// keypaste's window choosing which saved login a page's new password belongs to (THREATS.md T-68): nothing is picked, Update
/// waits for a pick, and the answer names the login picked, a new login, or nothing.
/// </summary>
[Trait("Level", "Unit")]
public sealed class LoginChoiceViewModelTests
{
    private static LoginChoicePrompt Prompt() => new()
    {
        Identity = BrowserIdentity.ChromeWebStore,
        Site = "github.com",
        Username = "dana",
        Logins =
        [
            new LoginChoice("0123456789abcdef0123456789abcdef", "GitHub", "dana", new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero), "Work"),
            new LoginChoice("fedcba9876543210fedcba9876543210", "GitHub personal", string.Empty, null, string.Empty),
        ],
    };

    [Fact]
    public async Task Nothing_is_picked_and_update_waits_for_a_pick_which_the_answer_names()
    {
        var choice = new LoginChoiceViewModel(Prompt());
        choice.Arm();
        choice.IsInFront = true;

        Assert.Null(choice.Picked);
        Assert.False(choice.AllowOnceCommand.CanExecute(null));
        Assert.Equal(["no username", "top level", string.Empty], new[] { choice.Rows[1].Username, choice.Rows[1].Folder, choice.Rows[1].LastChanged });
        Assert.Contains("github.com changed a password", choice.Explained, StringComparison.Ordinal);

        choice.Picked = choice.Rows[1];
        choice.AllowOnceCommand.Execute(null);

        Assert.Equal(new LoginChoiceAnswer(ApprovalAnswer.ApprovedOnce, LoginChoiceAction.Update, "fedcba9876543210fedcba9876543210"), choice.Chosen(await choice.Answer));
    }

    [Fact]
    public async Task Save_as_new_login_answers_with_a_new_login_and_cancel_with_nothing()
    {
        var saving = new LoginChoiceViewModel(Prompt());
        saving.IsInFront = true;
        saving.SaveNewCommand.Execute(null);

        var cancelling = new LoginChoiceViewModel(Prompt());
        cancelling.Picked = cancelling.Rows[0];
        cancelling.Escape();

        Assert.Equal(new LoginChoiceAnswer(ApprovalAnswer.ApprovedOnce, LoginChoiceAction.SaveNew, null), saving.Chosen(await saving.Answer));
        Assert.Equal(LoginChoiceAction.None, cancelling.Chosen(await cancelling.Answer).Action);
    }

    [Fact]
    public void Save_as_new_login_is_an_allow_so_it_waits_for_the_card_to_arm_as_Update_does()
    {
        var choice = new LoginChoiceViewModel(Prompt());

        Assert.True(choice.IsAllow(choice.SaveNewCommand));
        Assert.True(choice.IsAllow(choice.AllowOnceCommand));
        Assert.False(choice.IsAllow(choice.DenyCommand));

        // Pressed while the card is not in front, it only brings the card forward.
        var broughtForward = 0;
        choice.BringToFront = () => broughtForward++;
        choice.SaveNewCommand.Execute(null);
        Assert.Equal(1, broughtForward);
        Assert.False(choice.IsAnswered);
    }
}
