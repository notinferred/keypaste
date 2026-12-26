using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>An item's name comes before its header's buttons: a button gives up its words, and only while the name needs their room.</summary>
[Trait("Level", "UI")]
public sealed class ItemHeaderTests
{
    private const string _key = "deploy-key";
    private const string _otherKey = "deploy-key-for-the-staging-hosts";
    private const string _thirdKey = "deploy-key-for-the-release-hosts";
    private const string _certificate = "api.staging.acme.dev";
    private const string _long = "northwind-postgres-production";

    private static void Seed(Vault vault)
    {
        foreach (var title in new[] { _key, _otherKey, _thirdKey })
        {
            vault.AddEntry(new VaultEntry { Title = title });
            Assert.True(vault.SetFields(new EntryName(string.Empty, title), [new FieldWrite("Private key", FieldScreensExport.DemoKey, Type: FieldType.PrivateKey), new FieldWrite(KindFieldNames.PublicKey, "ssh-ed25519 AAAA", Protect: false)]));
        }

        vault.AddEntry(new VaultEntry { Title = _certificate });
        Assert.True(vault.SetFields(new EntryName(string.Empty, _certificate), [new FieldWrite("Certificate", FieldScreensExport.DemoCertificate(_certificate, DateTimeOffset.UtcNow.AddDays(90), _certificate), Type: FieldType.Certificate)]));
        vault.AddEntry(new VaultEntry { Title = _long, Password = RenderedShell.Current });
    }

    [Fact]
    public Task Replace_shows_only_its_icon_while_the_name_needs_its_words_room() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-certificate-header-", Seed);
        shell.Window.Width = 1280;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == _certificate);
        shell.Settle();

        AssertHeader(shell, "EntryTitle", "ReplaceCertificate", Strings.ReplaceX64ca19, words: true, Strings.ReplaceTheCertificate);
        var title = shell.Named<TextBlock>("EntryTitle");
        var word = shell.Named<Button>("ReplaceCertificate").GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == Strings.ReplaceX64ca19);

        while (word.IsEffectivelyVisible)
        {
            Assert.All(title.TextLayout.TextLines, line => Assert.False(line.HasCollapsed, $"{title.Text} is cut beside the button's words at {shell.Window.Width}"));
            Assert.True(shell.Window.Width > 860, "the words never gave way");
            shell.Window.Width -= 20;
            shell.Settle();
        }

        AssertHeader(shell, "EntryTitle", "ReplaceCertificate", Strings.ReplaceX64ca19, words: false, Strings.ReplaceTheCertificate);
        shell.Window.Width = 1280;
        shell.Settle();
        AssertHeader(shell, "EntryTitle", "ReplaceCertificate", Strings.ReplaceX64ca19, words: true, Strings.ReplaceTheCertificate);
    });

    [Fact]
    public Task Copy_public_key_shows_only_its_icon_while_the_name_needs_its_words_room() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-header-", Seed);
        shell.Window.Width = 1280;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == _key);
        shell.Settle();

        foreach (var (width, words) in new[] { (1280, true), (860, false), (1280, true), (860, false) })
        {
            shell.Window.Width = width;
            shell.Settle();
            AssertHeader(shell, "EntryTitle", "CopyPublicKey", Strings.CopyPublicKey, words);
        }
    });

    /// <summary>Whatever the width and the item before, words show only beside a whole name, and a name says itself whole only while it is cut.</summary>
    [Fact]
    public Task Going_from_item_to_item_fits_the_header_to_each_name() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-header-names-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        for (var width = 1280; width >= 860; width -= 30)
        {
            shell.Window.Width = width;

            foreach (var title in new[] { _key, _otherKey, _thirdKey, _key })
            {
                entries.Selected = entries.Rows.Single(row => row.Title == title);
                shell.Settle();
                var name = shell.Named<TextBlock>("EntryTitle");
                var isCut = name.TextLayout.TextLines.Any(line => line.HasCollapsed);
                var word = shell.Named<Button>("CopyPublicKey").GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == Strings.CopyPublicKey);

                Assert.Equal(title, name.Text);
                Assert.False(isCut && word.IsEffectivelyVisible, $"{title} is cut beside the button's words at {width}");
                Assert.Equal(isCut ? title : null, ToolTip.GetTip(name));
            }
        }
    });

    [Fact]
    public Task Restore_in_Trash_shows_only_its_icon_while_the_name_needs_its_words_room() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-trash-header-", Seed);
        shell.Window.Width = 1280;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == _long);
        shell.Settle();
        entries.DeleteCommand.Press();
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        trash.Selected = Assert.Single(trash.Rows);

        foreach (var (width, words) in new[] { (1600, true), (1000, false), (1600, true) })
        {
            shell.Window.Width = width;
            shell.Settle();
            AssertHeader(shell, "DetailTitle", "RestoreButton", Strings.Restore, words);
        }
    });

    private static void AssertHeader(RenderedShell shell, string name, string button, string says, bool words, string? inFull = null)
    {
        var title = shell.Named<TextBlock>(name);
        var action = shell.Named<Button>(button);
        var word = Assert.Single(action.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == says);

        Assert.All(title.TextLayout.TextLines, line => Assert.False(line.HasCollapsed, $"{title.Text} is cut at {shell.Window.Width}"));
        Assert.True(words == word.IsEffectivelyVisible, $"{says} {(words ? "lost" : "kept")} its words at {shell.Window.Width}");
        Assert.Equal(words ? null : inFull ?? says, ToolTip.GetTip(action));
        Assert.Equal(inFull ?? says, ControlAutomationPeer.CreatePeerForElement(action).GetName());
    }
}
