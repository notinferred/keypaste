using Avalonia.Controls;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.Views.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>Where several items hold a variable, its row shows and copies the value a run uses, and never another item's.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class PickedVariableTests
{
    private const string _key = "MAIL_KEY";
    private const string _first = "wqk-7Hd2-first";
    private const string _second = "bvn-4Ks9-second";
    private static readonly EntryName _mail = new("services", "Mail");
    private static readonly EntryName _spare = new("services", "Spare mail");

    [Theory]
    [InlineData("Mail", _first)]
    [InlineData("Spare mail", _second)]
    public Task A_picked_variable_shows_and_copies_the_value_a_run_uses(string item, string value) => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project);
        await PickAsync(project, item);
        shell.Settle();

        Assert.Equal(item, Row(project).Source);
        Assert.Equal(["Change which item", $"Open {item}", "Take out of this stage"], Offered(shell));
        Assert.Equal(value, RunUses(shell));
        Assert.Equal(value, await ShownAsync(shell));
        Assert.Equal(value, await CopiedAsync(shell));
        Assert.Contains($"id={Picked(shell).Variable}", Row(project).Variable!.Reference, StringComparison.Ordinal);

        Row(project).Open!.Execute(null);
        shell.Settle();
        Assert.Equal(item, Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail?.Title);
    });

    /// <summary>The pick makes the row again, so the keyboard, which was on its menu, goes to the new one.</summary>
    [Fact]
    public Task Picking_from_the_keyboard_leaves_it_in_the_row() => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project);
        Assert.True(More(shell).Focus());
        await PickAsync(project, "Spare mail");
        shell.Settle();

        var focused = Assert.IsType<Control>(shell.Window.FocusManager!.GetFocusedElement(), exactMatch: false);
        Assert.Equal(Row(project), focused.FindAncestorOfType<FieldRow>()?.DataContext);
    });

    /// <summary>Two items of one name are told apart by the item picked, not by the name.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public Task Of_two_items_of_one_name_the_picked_one_gives_the_value(int holder) => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project, vault =>
        {
            ProjectVariables.Set(vault, "billing", "dev", _key, _first);
            ProjectVariables.AddTwin(vault, "billing", "dev", _key, _second);
        });
        await ((IAsyncRelayCommand)Row(project).Holders[holder].Pick).ExecuteAsync(null);
        shell.Settle();

        var used = RunUses(shell);
        Assert.Equal(used, await ShownAsync(shell));
        Assert.Equal(used, await CopiedAsync(shell));
        Assert.Contains(used, (string[])[_first, _second]);
    });

    [Fact]
    public Task Picking_another_item_hides_a_shown_value_and_shows_only_the_new_one() => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project);
        await PickAsync(project, "Mail");
        Assert.Equal(_first, await ShownAsync(shell));

        await PickAsync(project, "Spare mail");
        shell.Settle();

        Assert.Null(project.RevealedKey);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<RevealedValue>(), value => value.IsRevealed);
        Assert.Equal(_second, await ShownAsync(shell));
        Assert.Equal(_second, await CopiedAsync(shell));
    });

    /// <summary>A pick a run's prompt or a terminal makes while a form here keeps the list as it was gives neither value from the old row.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_row_whose_item_no_longer_answers_shows_and_copies_nothing(bool draft) => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project);
        await PickAsync(project, "Mail");
        shell.Settle();

        if (draft)
        {
            project.BeginAddProfileCommand.Execute(null);
            project.NewProfile = "staging";
        }

        var stale = Row(project).Variable!;
        await PickElsewhereAsync(shell, _spare);
        Assert.Equal(_second, RunUses(shell));

        Assert.Null(stale.Reveal());
        Assert.Null(project.RevealedKey);
        await stale.CopyValueCommand.ExecuteAsync(null);
        Assert.Null(shell.Clipboard.Content);
        Assert.Equal(NoLongerGives(draft), Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).Error);
        Assert.Equal(draft ? "staging" : string.Empty, project.NewProfile);
        Assert.Equal(draft ? "Mail" : "Spare mail", Row(project).Source);
    });

    /// <summary>A value on screen goes as another item is picked elsewhere, though what is half typed keeps the list from being read again.</summary>
    [Fact]
    public Task A_shown_value_hides_when_another_item_is_picked_elsewhere_and_what_is_typed_stays() => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project);
        await PickAsync(project, "Mail");
        Assert.Equal(_first, await ShownAsync(shell));
        project.BeginAddProfileCommand.Execute(null);
        project.NewProfile = "staging";

        await shell.Session.WriteAsync(vault => vault.AddTag(_mail, "later"), done => done);
        shell.Settle();
        Assert.Equal(_key, project.RevealedKey);

        await PickElsewhereAsync(shell, _spare);
        shell.Settle();

        Assert.Equal(_second, RunUses(shell));
        Assert.Null(project.RevealedKey);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<RevealedValue>(), value => value.IsRevealed);
        Assert.Equal("staging", project.NewProfile);
    });

    /// <summary>A variable on one item when the list was read gives nothing once another item, or a file, holds it too with another value.</summary>
    [Theory]
    [InlineData("picked")]
    [InlineData("not picked")]
    [InlineData("a file")]
    public Task A_row_that_had_one_item_gives_nothing_once_another_holds_it(string added) => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project, vault => Hold(vault, _mail, _first));
        project.BeginAddProfileCommand.Execute(null);
        project.NewProfile = "staging";
        await shell.Session.WriteAsync(vault => added == "a file" ? AttachKey(vault) : HoldSpare(vault), done => done);

        if (added == "picked")
        {
            await PickElsewhereAsync(shell, _spare);
            Assert.Equal(_second, RunUses(shell));
        }
        else
        {
            Assert.Equal(EnvOutcome.Unusable, EnvResolution.Resolve(shell.Session.Unlocked!, "billing", "dev", [_key], TimeProvider.System).Outcome);
        }

        var row = Row(project).Variable!;
        Assert.Null(row.Reveal());
        await row.CopyValueCommand.ExecuteAsync(null);
        Assert.Null(shell.Clipboard.Content);
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
        Assert.Equal(NoLongerGives(typing: true), screen.Error);
        Assert.Equal("staging", project.NewProfile);

        project.CancelAddProfileCommand.Execute(null);
        Assert.Null(row.Reveal());
        Assert.Equal(NoLongerGives(typing: false), screen.Error);
        Assert.NotSame(row, Row(project).Variable);
    });

    [Fact]
    public Task Items_holding_one_value_are_counted_and_offer_everything_but_a_pick() => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project, vault => Seed(vault, _first, _first));

        Assert.Equal("2 items", Row(project).Source);
        Assert.Contains("services/Mail", Row(project).FromTip, StringComparison.Ordinal);
        Assert.Contains("services/Spare mail", Row(project).FromTip, StringComparison.Ordinal);
        Assert.Equal(["Open Mail", "Take out of this stage"], Offered(shell));
        Assert.Equal(_first, await ShownAsync(shell));
        Assert.Equal(_first, await CopiedAsync(shell));

        await Row(project).TakeOut!.ExecuteAsync(null);
        shell.Settle();
        Assert.Equal("Spare mail", Row(project).Source);
        Assert.Equal(_first, await ShownAsync(shell));
    });

    /// <summary>A value typed in the project and held by an item of the vault too still offers that item.</summary>
    [Fact]
    public Task A_typed_value_an_item_holds_too_offers_that_item() => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project, vault =>
        {
            ProjectVariables.Set(vault, "billing", "dev", _key, _first);
            Hold(vault, _spare, _first);
        });

        Assert.Equal("2 items", Row(project).Source);
        Assert.Equal(["Open Spare mail", "Take out of this stage"], Offered(shell));
        await Row(project).TakeOut!.ExecuteAsync(null);
        shell.Settle();
        Assert.Empty(Row(project).Source);
        Assert.Equal(_first, await ShownAsync(shell));
    });

    /// <summary>Replacing one of two equal values leaves them different, so the row asks for a pick and gives neither.</summary>
    [Fact]
    public Task Replacing_one_of_two_equal_values_leaves_no_value_to_show_until_one_is_picked() => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project, vault => Seed(vault, _first, _first));
        project.BeginReplace(Row(project).Variable!);

        foreach (var character in _second)
        {
            project.ReplacementValue.Type(character);
        }

        await project.ConfirmReplaceCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.True(Row(project).NeedsPick);
        Assert.Null(Row(project).Variable);
        await PickAsync(project, "Mail");
        Assert.Equal(_second, await ShownAsync(shell));
    });

    /// <summary>With the picked item in Trash a run uses the one item left, and where several are left it asks again; the row does the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Once_the_picked_item_is_in_trash_only_what_a_run_uses_is_given(bool third) => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project, vault =>
        {
            Seed(vault, _first, _second);

            if (third)
            {
                Hold(vault, new EntryName("services", "Old mail"), "third");
            }
        });
        await PickAsync(project, "Mail");
        var before = Row(project).Variable!;
        Assert.Equal(_first, await ShownAsync(shell));

        await shell.Session.WriteAsync(vault => vault.RemoveEntry(_mail) == DeletionOutcome.Recycled, done => done);
        Assert.Null(before.Reveal());
        shell.Settle();

        if (third)
        {
            Assert.True(Row(project).NeedsPick);
            Assert.Null(Row(project).Variable);
            Assert.Equal(["Change which item"], Offered(shell));
            return;
        }

        Assert.Equal("Spare mail", Row(project).Source);
        Assert.Equal(["Open Spare mail", "Take out of this stage"], Offered(shell));
        Assert.Equal(_second, RunUses(shell));
        Assert.Equal(_second, await ShownAsync(shell));
        Assert.Equal(_second, await CopiedAsync(shell));
    });

    /// <summary>A run refuses the picked item once it expires, and the person can still pick the other from the row.</summary>
    [Fact]
    public Task An_expired_pick_can_still_be_changed_from_its_row() => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project);
        await PickAsync(project, "Mail");
        await shell.Session.WriteAsync(vault =>
        {
            vault.SetExpiryUnchecked(_mail, new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
            return true;
        }, done => done);
        project.Reload();
        shell.Settle();

        Assert.Equal("Expired", Row(project).Source);
        Assert.Equal(["Change which item", "Open Mail", "Take out of this stage"], Offered(shell));
        await PickAsync(project, "Spare mail");
        shell.Settle();
        Assert.False(Row(project).IsRefused);
        Assert.Equal(_second, await ShownAsync(shell));
    });

    [Fact]
    public Task A_pick_that_cant_be_saved_keeps_the_value_the_run_used() => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project);
        await PickAsync(project, "Mail");
        var path = shell.Session.VaultPath!;
        var good = File.ReadAllBytes(path);
        File.WriteAllText(path, "not a vault");
        await PickAsync(project, "Spare mail");
        File.WriteAllBytes(path, good);
        shell.Settle();

        Assert.Equal("Mail", Row(project).Source);
        Assert.Equal(_first, await ShownAsync(shell));
    });

    private static RenderedShell Open(out EnvProjectViewModel project, Action<Vault>? seed = null)
    {
        var shell = new RenderedShell("keypaste-picked-", seed ?? (vault => Seed(vault, _first, _second)));
        project = shell.OpenProject();
        shell.Settle();
        return shell;
    }

    private static void Seed(Vault vault, string first, string second)
    {
        Hold(vault, _mail, first);
        Hold(vault, _spare, second);
    }

    private static void Hold(Vault vault, EntryName item, string value)
    {
        vault.AddEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title });
        Assert.True(vault.SetFields(item, [new FieldWrite(_key, value, Protect: true)]));
        Assert.True(vault.AddTag(item, "env:billing"));
    }

    private static EnvKeyRow Row(EnvProjectViewModel project) => project.Rows.Single(row => row.Key == _key);

    private static Task PickAsync(EnvProjectViewModel project, string item) =>
        ((IAsyncRelayCommand)Row(project).Holders.Single(holder => holder.Title == item).Pick).ExecuteAsync(null);

    /// <summary>Picks an item as a run's prompt does, without the project's screen.</summary>
    private static async Task PickElsewhereAsync(RenderedShell shell, EntryName item)
    {
        var clash = new EnvClash("billing", "dev", _key, Holders(shell));
        await shell.Session.WriteAsync(vault => ProjectRecords.Pick(vault, clash, clash.Holders.ToList().FindIndex(holder => holder.Source.Entry == item)), done => done);
    }

    private static bool HoldSpare(Vault vault)
    {
        Hold(vault, _spare, _second);
        return true;
    }

    private static bool AttachKey(Vault vault)
    {
        vault.AddEntry(new VaultEntry { GroupPath = _spare.GroupPath, Title = _spare.Title });
        return vault.AddTag(_spare, "env:billing") && vault.AddAttachment(_spare, _key, new MemoryStream([1, 2, 3]), out _);
    }

    private static string NoLongerGives(bool typing) =>
        $"Mail no longer gives MAIL_KEY in this stage, so nothing was shown or copied. {(typing ? "Save or cancel what you're typing" : "Check the list")}, then try again.";

    private static IReadOnlyList<EnvHolder> Holders(RenderedShell shell) =>
        EnvMatrix.Build(shell.Session.Unlocked!, "billing", TimeProvider.System).Row(_key)!.Cells.Single(cell => cell.Profile == "dev").Holders;

    private static string RunUses(RenderedShell shell) =>
        EnvResolution.Resolve(shell.Session.Unlocked!, "billing", "dev", [_key], TimeProvider.System).VariableOf(_key)!.Value;

    private static ProjectPick Picked(RenderedShell shell) => Assert.Single(ProjectRecords.Find(shell.Session.Unlocked!, "billing")!.Picks);

    /// <summary>What the row draws once Reveal is pressed, left shown.</summary>
    private static async Task<string?> ShownAsync(RenderedShell shell)
    {
        await shell.Session.WritingAsync(() => true);
        shell.Settle();
        var cell = Cell(shell);
        shell.Hover(cell);
        shell.Tap(cell.RevealToggle);
        shell.Settle();
        var value = cell.GetVisualDescendants().OfType<RevealedValue>().Single();
        Assert.True(value.IsRevealed);
        return value.Rendered;
    }

    private static async Task<string?> CopiedAsync(RenderedShell shell)
    {
        var cell = Cell(shell);
        shell.Hover(cell);
        shell.Tap(cell.CopyButton);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        return shell.Clipboard.Content;
    }

    private static CopyableValue Cell(RenderedShell shell) =>
        shell.Window.GetVisualDescendants().OfType<CopyableValue>().Single(found => found is { Name: "CopyVariable", IsEffectivelyVisible: true, Subject: _key });

    private static Button More(RenderedShell shell) =>
        shell.Window.GetVisualDescendants().OfType<VariableMenu>()
            .Single(menu => menu is { IsVisible: true, DataContext: EnvKeyRow { Key: _key } } && menu.GetVisualAncestors().OfType<Control>().All(parent => parent.IsVisible))
            .FindControl<Button>("VariableMore")!;

    private static List<string> Offered(RenderedShell shell)
    {
        shell.Settle();
        var button = More(shell);
        var menu = Assert.IsType<ButtonMenu>(button.Flyout);
        menu.ShowAt(button);
        shell.Settle();
        var offered = menu.Items.OfType<MenuItem>().Where(item => item.IsVisible).Select(item => $"{item.Header}").ToList();
        menu.Hide();
        shell.Settle();
        return offered;
    }
}
