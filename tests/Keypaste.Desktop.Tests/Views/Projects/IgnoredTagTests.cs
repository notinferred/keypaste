using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A tag no stage reads is named in a strip at the window's foot, one at a time, with one thing to do about it.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class IgnoredTagTests
{
    private static readonly EntryName _resend = new("services", "Resend");

    [Fact]
    public Task One_strip_at_a_time_and_closing_it_shows_the_next() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-ignored-tag-", vault => Seed(vault, "env:billing:Prod", "env:billing:Bad_Stage"));
        shell.OpenProject();
        shell.Settle();
        var strips = shell.Window.GetVisualDescendants().OfType<TextBlock>().Where(text => text is { Name: "IgnoredTag", IsEffectivelyVisible: true }).ToList();
        var first = Assert.Single(strips).Text;

        shell.Tap(shell.Named<Button>("CloseIgnoredTag"));
        shell.Settle();
        var second = shell.Named<TextBlock>("IgnoredTag").Text;
        Assert.NotEqual(first, second);
        Assert.Contains("Resend's tag env:billing:Prod isn't an environment's name, so no environment reads it", new[] { first, second });
        shell.Tap(shell.Named<Button>("CloseIgnoredTag"));
        shell.Settle();

        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text is { Name: "IgnoredTag", IsEffectivelyVisible: true });
        Assert.Equal(["env:billing:Bad_Stage", "env:billing:Prod"], Tags(shell.Session));
    });

    [Fact]
    public Task Its_link_changes_the_tag_at_once() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-ignored-tag-fix-", vault => Seed(vault, "env:billing:Prod"));
        shell.OpenProject();
        shell.Settle();
        var link = shell.Named<Button>("ChangeIgnoredTag");
        Assert.Equal("Change to prod", link.Content);

        shell.Tap(link);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        Assert.Equal(["env:billing:prod"], Tags(shell.Session));
        Assert.False(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).HasIgnoredTag);
        Assert.Contains(shell.Shell.Toasts.Shown, shown => shown.Message == "Resend is in prod now.");
        using var reopened = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(["env:billing:prod"], reopened.Tags(_resend));
    });

    [Fact]
    public Task A_tag_no_environment_fits_opens_its_item_and_other_places_show_no_strip() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-ignored-tag-open-", vault => Seed(vault, "env:billing:Bad_Stage"));
        shell.OpenProject();
        shell.Settle();
        var link = shell.Named<Button>("ChangeIgnoredTag");
        Assert.Equal("Open item", link.Content);

        shell.Tap(link);
        shell.Settle();

        Assert.Equal("Resend", Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail?.Title);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text is { Name: "IgnoredTag", IsEffectivelyVisible: true });
        shell.Shell.Current = Destinations.Of(DestinationKind.Settings);
        shell.Settle();
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text is { Name: "IgnoredTag", IsEffectivelyVisible: true });
    });

    [Fact]
    public Task A_failed_save_keeps_the_tag_and_its_strip() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-ignored-tag-fails-", vault => Seed(vault, "env:billing:Prod"));
        shell.OpenProject();
        shell.Settle();
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        await screen.IgnoredTag!.Change.ExecuteAsync(null);
        shell.Settle();

        Assert.Equal(["env:billing:Prod"], Tags(shell.Session));
        Assert.True(screen.HasIgnoredTag);
        Assert.NotNull(screen.Error);
    });

    private static List<string> Tags(AppVaultSession session) => session.Read(vault => vault.Tags(_resend)?.Order(StringComparer.Ordinal).ToList() ?? [], []);

    private static void Seed(Vault vault, params string[] tags)
    {
        vault.AddEntry(new VaultEntry { GroupPath = _resend.GroupPath, Title = _resend.Title });
        Assert.True(vault.SetFields(_resend, [new FieldWrite("RESEND_API_KEY", "re_1")]));

        foreach (var tag in tags)
        {
            Assert.True(vault.AddTag(_resend, tag));
        }
    }
}
