using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>Type and rules' Change in Agents closes it and opens Agents on the rules of the item's vault, as any other way of leaving the item does.</summary>
[Trait("Level", "UI")]
public sealed class ChangeInAgentsTests
{
    private const string _field = "Region";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task It_opens_Agents_with_the_keyboard_on_its_place(bool byKey) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-change-in-agents-");
        var detail = OpenRules(shell, "github", byKey);

        Choose(shell, byKey);

        AssertOnAgents(shell, detail, byKey);
    });

    [Fact]
    public Task It_opens_from_a_vault_that_cannot_be_written() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-change-in-agents-read-only-");
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!);
        shell.SessionClock.Advance(VaultFileWatch.Poll);
        shell.Settle();
        var detail = OpenRules(shell, "github", byKey: true);
        Assert.False(detail.EditCommand.CanExecute(null));

        Choose(shell, byKey: true);

        AssertOnAgents(shell, detail, byKey: true);
    });

    /// <summary>Agents keeps the vault last chosen there, so the link names the item's own.</summary>
    [Fact]
    public Task It_shows_the_rules_of_the_vault_the_item_is_in() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-change-in-agents-vaults-", secondVault: "acme", seedSecond: vault =>
            vault.SetFields(new EntryName(string.Empty, "example"), [new FieldWrite(_field, "eu-west", Protect: false, Type: FieldType.Text)]));
        var acme = shell.Shell.Vaults!.All.Single(vault => vault.Session != shell.Session).Session;
        var agents = shell.Show<AgentActivityViewModel>(DestinationKind.AgentActivity);
        agents.ShownVault = agents.VaultChoices.Single(choice => ReferenceEquals(choice.Vault, shell.Session));
        shell.Shell.ShowVaultOf(acme);
        var detail = OpenRules(shell, "example", byKey: true);

        Choose(shell, byKey: true);

        AssertOnAgents(shell, detail, byKey: true);
        Assert.Same(acme, Assert.IsType<AgentActivityViewModel>(shell.Shell.Content).ShownVault?.Vault);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task An_unsaved_edit_is_asked_about_first(bool discards) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-change-in-agents-draft-");
        var detail = OpenRules(shell, "github", byKey: true, () =>
        {
            var open = shell.Shell.EntriesInView!.Detail!;
            open.EditCommand.Execute(null);
            open.DraftUsername += "x";
        });

        Choose(shell, byKey: true);

        Assert.Null(detail.TypeAndRules);
        Assert.True(shell.Shell.HasDiscardPrompt);
        Assert.Equal(DestinationKind.Entries, shell.Shell.Current.Kind);
        var answer = shell.Named<Button>(discards ? "ConfirmDiscard" : "KeepDraft");
        Assert.True(answer.Focus(NavigationMethod.Tab));
        Press(shell, PhysicalKey.Enter);

        if (discards)
        {
            AssertOnAgents(shell, detail, byKey: true);
            return;
        }

        Assert.Equal(DestinationKind.Entries, shell.Shell.Current.Kind);
        Assert.Same(detail, shell.Shell.EntriesInView!.Detail);
        Assert.Equal("mex", detail.DraftUsername);
    });

    private static EntryDetailViewModel OpenRules(RenderedShell shell, string item, bool byKey, Action? before = null)
    {
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.Single(row => row.Title == item);
        shell.Settle();
        var detail = items.Detail!;
        var row = shell.Window.GetVisualDescendants().OfType<FieldRow>().First(row => row is { DataContext: EntryFieldRow { Name: _field }, IsEffectivelyVisible: true });
        Assert.True(row.Focus(byKey ? NavigationMethod.Tab : NavigationMethod.Pointer));
        before?.Invoke();
        shell.Settle();
        detail.Fields.Single(field => field.Name == _field).TypeAndRulesCommand.Execute(null);
        shell.Settle();
        Assert.NotNull(detail.TypeAndRules);
        return detail;
    }

    private static void Choose(RenderedShell shell, bool byKey)
    {
        var link = shell.Named<Button>("TypeAndRulesLimits");

        if (byKey)
        {
            Assert.True(link.Focus(NavigationMethod.Tab));
            Press(shell, PhysicalKey.Enter);
        }
        else
        {
            shell.Tap(link);
            shell.Settle();
        }
    }

    private static void AssertOnAgents(RenderedShell shell, EntryDetailViewModel left, bool byKey)
    {
        Assert.Null(left.TypeAndRules);
        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.Equal(DestinationKind.AgentActivity, shell.Shell.Current.Kind);
        Assert.IsType<AgentActivityViewModel>(shell.Shell.Content);
        var focused = shell.Window.FocusManager!.GetFocusedElement();
        var place = Assert.IsType<ListBoxItem>(focused);
        Assert.Equal(DestinationKind.AgentActivity, Assert.IsType<NavItem>(place.DataContext).Destination.Kind);
        Assert.Equal(byKey, place.Classes.Contains(":focus-visible"));
    }

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        shell.Settle();
    }
}
