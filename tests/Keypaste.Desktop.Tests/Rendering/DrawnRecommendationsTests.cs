using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.ViewModels.Security;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Security on screen: it draws the keys left in each item's notes and each weak or reused
/// password by item, and no frame or automation name carries a value.
/// </summary>
[Trait("Level", "UI")]
public sealed class DrawnRecommendationsTests
{
    private const string _keyValue = "SENTINEL-NOTE-VALUE-81c4e2";
    private const string _token = "ghp_SENTINELDRAWNTOKEN4f6a";
    private const string _stripeLogin = "SENTINEL-STRIPE-LOGIN-7c2e90";
    private const string _weak = "hunter2";

    [Fact]
    public Task Recommendations_draws_an_items_keys_as_one_finding_and_no_value_and_counts_it_without_the_accent() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell(
            seed: vault => vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = _stripeLogin, Notes = $"STRIPE_SECRET_KEY={_keyValue}\n{_token}" }));
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);

        var recommendations = shell.Show<RecommendationsViewModel>(DestinationKind.Recommendations);
        var row = Assert.Single(recommendations.Rows);
        recommendations.ChosenSection = recommendations.Sections.Single(section => ReferenceEquals(section.Finding?.Page, row));
        row.IsExpanded = true;
        RenderedShell.Drain();
        var card = shell.Named<ContentControl>("FindingPage").GetVisualDescendants().OfType<TextBlock>().ToList();
        var heading = card.First(block => block.Name == "RecommendationKey" && block.Text == "2 keys in the notes of Stripe");
        var key = shell.Named<ItemsControl>("RecommendationKeys").GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == "STRIPE_SECRET_KEY");
        var frame = shell.Frame();
        var mono = TextStyle.Of(key);
        var sans = TextStyle.Of(heading);

        Assert.True(frame.Shows("2 keys in the notes of Stripe", sans, frame.Of(heading, shell.Window)), "the finding is not drawn");

        Assert.True(frame.Shows("STRIPE_SECRET_KEY", mono, frame.Of(key, shell.Window)), "the key is not drawn");

        foreach (var value in new[] { _keyValue, _token })
        {
            Assert.False(frame.Shows(value, mono, frame.Everywhere), "a value left in notes is drawn in mono");
            Assert.False(frame.Shows(value, sans, frame.Everywhere), "a value left in notes is drawn in sans");
            AutomationSurface.AssertNothingExposes(shell.Window, value);
        }

        // Security's count at the sidebar's foot, in the count's colour, not the accent.
        var count = shell.Named<ListBox>("FootNav").GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("place-count") && text.IsEffectivelyVisible && text.Text?.Length > 0);
        Assert.Equal("1", count.Text);
    });

    [Fact]
    public Task Recommendations_draws_each_weak_and_reused_password_by_item_and_never_the_password() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell(
            seed: vault =>
            {
                vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Password = _weak });
                vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Shop", Password = RenderedShell.Current });
            });
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);

        var recommendations = shell.Show<RecommendationsViewModel>(DestinationKind.Recommendations);
        // The reused password is one finding over the logins that share it (210), its page naming each.
        recommendations.ChosenSection = recommendations.Sections.Single(section => section.Finding?.Page is ReusedPassword);
        RenderedShell.Drain();
        Assert.Equal("Password used by 2 logins", shell.Named<TextBlock>("PlaceHeading").Text);
        var shared = shell.Named<ContentControl>("FindingPage").GetVisualDescendants().OfType<TextBlock>().First(block => block.Name == "FindingLogin" && block.Text == "Shop");
        Assert.True(shell.Frame().Shows("Shop", TextStyle.Of(shared), shell.Frame().Of(shared, shell.Window)), "a login that shares it is not drawn");

        // The weak one's page names its login and why it is flagged.
        recommendations.ChosenSection = recommendations.Sections.Single(section => section.Finding?.Title == "Mail");
        RenderedShell.Drain();
        var card = shell.Named<ContentControl>("FindingPage");
        var problem = shell.Named<ListBox>("PlaceSections").GetVisualDescendants().OfType<TextBlock>().First(block => block.Classes.Contains("section-heading") && block.Text == "Weak");
        var item = card.GetVisualDescendants().OfType<TextBlock>().First(block => block.Name == "FindingLogin" && block.Text == "Mail");
        var where = card.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == "Short or predictable enough to be guessed");
        var frame = shell.Frame();
        var label = TextStyle.Of(problem);
        var caption = TextStyle.Of(where);

        Assert.True(frame.Shows("Weak", label, frame.Of(problem, shell.Window)), "the problem is not drawn");
        Assert.Equal(3, Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(problem).GetHeadingLevel());
        Assert.True(frame.Shows("Mail", TextStyle.Of(item), frame.Of(item, shell.Window)), "the item is not drawn");
        Assert.True(frame.Shows("Short or predictable enough to be guessed", caption, frame.Of(where, shell.Window)), "why it is flagged is not drawn");

        foreach (var value in new[] { _weak, RenderedShell.Current })
        {
            Assert.False(frame.Shows(value, label, frame.Everywhere), "a password is drawn in the problem's style");
            Assert.False(frame.Shows(value, caption, frame.Everywhere), "a password is drawn in the caption's style");
            AutomationSurface.AssertNothingExposes(shell.Window, value);
        }

        // Security's count at the sidebar's foot, in the count's colour, not the accent: the weak password and the one two logins share.
        var count = shell.Named<ListBox>("FootNav").GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("place-count") && text.IsEffectivelyVisible && text.Text?.Length > 0);
        Assert.Equal("2", count.Text);
    });

    [Fact]
    public Task No_main_screen_draws_a_recommendation_or_a_banner_for_one() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell(
            seed: vault => vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = "p", Notes = $"STRIPE_SECRET_KEY={_keyValue}" }));
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        Assert.NotEmpty(shell.Shell.Recommendations.Rows);

        foreach (var destination in Destinations.Places.Where(place => place.Kind != DestinationKind.Recommendations))
        {
            shell.Shell.Current = destination;
            RenderedShell.Drain();

            Assert.DoesNotContain(
                shell.Window.GetVisualDescendants().OfType<TextBlock>(),
                block => block.IsEffectivelyVisible && block.Text is "STRIPE_SECRET_KEY" or "Weak passwords");
            Assert.Null(shell.Shell.Notice);
        }
    });
}
