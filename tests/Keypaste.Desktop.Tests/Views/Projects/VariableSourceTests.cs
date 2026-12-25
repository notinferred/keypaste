using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.Tests.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A variable's row says where its value comes from after the dots, and its ⋯ menu changes the item, opens it or takes it out of the stage.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class VariableSourceTests
{
    private const string _shown = "wqk-7Hd2-mZ";
    private static readonly EntryName _resend = new("services", "Resend");
    private static readonly EntryName _backup = new("services", "Resend backup");

    [Fact]
    public Task Each_row_names_its_source_once_and_a_typed_value_names_none() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variable-source-", Seed);
        var project = shell.OpenProject();

        Assert.Equal("Resend", Row(project, "RESEND_API_KEY").Source);
        Assert.Equal("Resend \u203a RESEND_API_KEY", Row(project, "MAIL_KEY").Source);
        Assert.Empty(Row(project, "PORT").Source);
        Assert.False(Row(project, "PORT").HasMenu);
        project.SelectedProfile = "prod";
        shell.Settle();
        var clash = Row(project, "RESEND_API_KEY");
        Assert.Equal("2 items hold it with different values", clash.Source);
        Assert.True(clash.NeedsPick);
        Assert.Contains(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == clash.Source && text.Classes.Contains("warn"));
    });

    [Fact]
    public Task The_menu_offers_only_what_the_row_can_do_and_opens_the_item() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variable-menu-", Seed);
        var project = shell.OpenProject();

        Assert.Equal(["Open Resend", "Take out of this stage"], Offered(shell, "RESEND_API_KEY"));
        Assert.Equal(["Open Resend"], Offered(shell, "MAIL_KEY"));
        project.SelectedProfile = "prod";
        shell.Settle();
        Assert.Equal(["Change which item"], Offered(shell, "RESEND_API_KEY"));

        project.SelectedProfile = "dev";
        shell.Settle();
        Row(project, "MAIL_KEY").Open!.Execute(null);
        shell.Settle();
        Assert.Equal("Resend", Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail?.Title);
    });

    /// <summary>The row's Reveal, Copy and ⋯ stand 4 apart, as an item's do, and stay where they are while Reveal says Hide.</summary>
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(720, 520)]
    public Task The_rows_buttons_stand_4_apart_and_keep_their_places_while_the_value_shows(double width, double height) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variable-buttons-", Seed);
        shell.OpenProject();
        (shell.Window.Width, shell.Window.Height) = (width, height);
        shell.Settle();
        var value = shell.Window.GetVisualDescendants().OfType<CopyableValue>().Single(found => found is { Name: "CopyVariable", IsEffectivelyVisible: true, Subject: "RESEND_API_KEY" });
        var masked = Drawn();
        value.RevealToggle.Toggle();
        var shown = Drawn();

        Assert.Equal(masked, shown);
        Assert.All(masked.Zip(masked.Skip(1)), pair => Assert.Equal(4, pair.Second.X - pair.First.Right, 0.5));

        Rect[] Drawn()
        {
            shell.Hover(value);
            shell.Frame();
            var more = value.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "VariableMore");
            return [.. new[] { value.RevealToggle, value.CopyButton, more }.Select(button => new Rect(button.TranslatePoint(default, shell.Window)!.Value, button.Bounds.Size))];
        }
    });

    /// <summary>A shown value is drawn whole where the row has room, in place of its source, and moves nothing: where things stand would tell its length.</summary>
    [Fact]
    public Task A_shown_value_takes_the_line_from_its_source_and_moves_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variable-shown-", vault =>
        {
            Seed(vault);
            Assert.True(vault.SetFields(_resend, [new FieldWrite("RESEND_API_KEY", new string('x', 30))]));
        });
        shell.OpenProject();
        shell.Window.Width = 1400;
        shell.Settle();
        var line = shell.Window.GetVisualDescendants().OfType<SourcedValue>().Single(found => found is { IsEffectivelyVisible: true, DataContext: EnvVariableRow { Key: "RESEND_API_KEY" } });
        var source = line.GetVisualDescendants().OfType<VariableSource>().Single();
        var value = line.GetVisualDescendants().OfType<RevealedValue>().Single();
        var (masked, beside) = (value.Bounds, source.Bounds);
        Assert.Equal(1, source.Opacity);

        value.BeginReveal();
        shell.Frame();
        Assert.False(value.IsCut, "the value was cut with room to spare");
        Assert.Equal((masked, beside, 0d), (value.Bounds, source.Bounds, source.Opacity));

        value.EndReveal();
        shell.Frame();
        Assert.Equal((masked, beside, 1d), (value.Bounds, source.Bounds, source.Opacity));
    });

    /// <summary>However a shown value hides, its source is back beside it at once, on the page left as well as on the one opened again.</summary>
    [Theory]
    [InlineData("hide")]
    [InlineData("time")]
    [InlineData("another place")]
    [InlineData("the row leaves")]
    [InlineData("lock")]
    public Task The_source_is_back_as_soon_as_the_value_hides(string way) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variable-back-", Seed);
        shell.Window.SetValue(CopyableValue.ClockProperty, shell.Clock);
        shell.OpenProject();
        shell.Settle();
        var line = Line();
        var cell = line.FindAncestorOfType<CopyableValue>()!;
        var value = line.GetVisualDescendants().OfType<RevealedValue>().Single();
        var source = line.GetVisualDescendants().OfType<VariableSource>().Single();
        cell.RevealToggle.Toggle();
        shell.Frame();
        Assert.Equal((true, 0d, false), (value.IsRevealed, source.Opacity, source.IsHitTestVisible));

        switch (way)
        {
            case "hide":
                cell.RevealToggle.Toggle();
                break;
            case "time":
                shell.Clock.Advance(Mask.HideRevealedAfter);
                RenderedShell.Drain();
                break;
            case "another place":
                shell.Show<EntriesViewModel>(DestinationKind.Entries);
                break;
            case "the row leaves":
                cell.Content = null;
                break;
            default:
                shell.PressLock();
                Assert.True(shell.IsLocked);
                break;
        }

        Assert.Equal((false, 1d, true), (value.IsRevealed, source.Opacity, source.IsHitTestVisible));

        if (way == "another place")
        {
            shell.OpenProject();
            shell.Settle();
            Assert.Equal(1, Line().GetVisualDescendants().OfType<VariableSource>().Single().Opacity);
        }

        SourcedValue Line() => shell.Window.GetVisualDescendants().OfType<SourcedValue>().Single(found => found is { IsEffectivelyVisible: true, DataContext: EnvVariableRow { Key: "RESEND_API_KEY" } });
    });

    /// <summary>Items that hold a variable with different values give it no one value to show, so the row has no Reveal and its warning always stands.</summary>
    [Fact]
    public Task A_row_whose_items_disagree_cant_be_revealed_and_keeps_its_warning() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variable-clash-", Seed);
        shell.OpenProject().SelectedProfile = "prod";
        shell.Settle();
        var line = shell.Window.GetVisualDescendants().OfType<SourcedValue>().Single(found => found is { IsEffectivelyVisible: true, DataContext: EnvKeyRow { Key: "RESEND_API_KEY" } });
        var row = line.FindAncestorOfType<FieldRow>()!;
        shell.Hover(row);
        shell.Frame();

        Assert.DoesNotContain(row.GetVisualDescendants().OfType<RevealButton>(), button => button.IsEffectivelyVisible);
        var value = line.GetVisualDescendants().OfType<RevealedValue>().Single();
        value.BeginReveal();
        shell.Frame();
        Assert.False(value.IsRevealed);
        Assert.Equal(1, line.GetVisualDescendants().OfType<VariableSource>().Single().Opacity);
    });

    [Fact]
    public Task Taking_an_item_out_happens_at_once_and_undo_puts_it_back() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-", Seed);
        var project = shell.OpenProject();

        await TakeOut(project);
        shell.Settle();

        Assert.Equal(["env:billing:prod"], Tags(shell.Session));
        Assert.DoesNotContain(project.Rows, row => row.Key == "RESEND_API_KEY" && row.HasValue);
        var toast = shell.Shell.Toasts.Shown.Single(shown => shown.Message == "Took Resend out of dev. The item and its fields stay.");
        toast.ActCommand.Execute(null);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        Assert.Equal(["env:billing", "env:billing:prod"], Tags(shell.Session).Order(StringComparer.Ordinal));
        Assert.True(Row(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!, "RESEND_API_KEY").HasValue);
        using var reopened = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Contains("env:billing", reopened.Tags(_resend)!);
    });

    /// <summary>An item taken out on purpose is no change made in another app, so the project's record says nothing of it.</summary>
    [Fact]
    public Task Taking_an_item_out_of_a_project_with_a_record_shows_no_unmatched_notice() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-record-", vault =>
        {
            Seed(vault);
            Assert.True(vault.RemoveTags(_resend, ["env:billing:prod"]));
            Assert.True(ProjectRecords.Ensure(vault, "billing").Changed);
        });
        var project = shell.OpenProject();
        Assert.Null(project.RecordNotice);

        await TakeOut(project);
        shell.Settle();

        Assert.Empty(Tags(shell.Session));
        Assert.Null(project.RecordNotice);
    });

    /// <summary>Taken out of its last protected stage, an item says what that changes for agents, and Undo protects it again.</summary>
    [Fact]
    public Task Taken_out_of_its_last_protected_stage_the_toast_says_what_agents_may_do() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-protected-", SeedWithoutClash);
        var project = shell.OpenProject();
        project.SelectedProfile = "prod";

        await TakeOut(project);
        shell.Settle();

        Assert.False(EnvProfileNames.RequiresLiveApproval(Tags(shell.Session)));
        var toast = shell.Shell.Toasts.Shown.Single(shown => shown.Message == "Took Resend out of prod. Agents may no longer have to ask for it.");
        toast.ActCommand.Execute(null);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        Assert.True(EnvProfileNames.RequiresLiveApproval(Tags(shell.Session)));
    });

    /// <summary>The notice outlasts Projects, so its Undo pressed over the item's own page shows there too, in its project line and the sidebar's count.</summary>
    [Fact]
    public Task Undo_pressed_over_the_items_page_shows_on_that_page() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-page-", Seed);
        var project = shell.OpenProject();
        var count = shell.Shell.ProjectRowNamed("billing")!.CountText;
        await TakeOut(project);
        shell.Settle();
        shell.Shell.OpenEntry(_resend with { Uuid = shell.Session.Unlocked!.EntryUuid(_resend) }, shell.Session);
        shell.Settle();
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        Assert.Equal(["billing \u203a prod"], Lines(items));

        shell.Shell.Toasts.Shown.Single(shown => shown.Message.StartsWith("Took Resend", StringComparison.Ordinal)).ActCommand.Execute(null);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        Assert.Same(items, shell.Shell.Content);
        Assert.Equal(2, items.Detail!.Environments.Count);
        Assert.Equal(count, shell.Shell.ProjectRowNamed("billing")!.CountText);

        static List<string> Lines(EntriesViewModel items) => [.. items.Detail!.ProjectLines.OfType<EnvironmentRow>().Select(line => line.Stage)];
    });

    /// <summary>An Undo no save could write changes nothing, says so and leaves the item out, so a later save can't put it back.</summary>
    [Fact]
    public Task An_undo_that_cant_be_saved_leaves_the_item_out() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-undo-fails-", Seed);
        await TakeOut(shell.OpenProject());
        shell.Settle();
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        shell.Shell.Toasts.Shown.Single(shown => shown.Message.StartsWith("Took Resend", StringComparison.Ordinal)).ActCommand.Execute(null);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        Assert.Equal(["env:billing:prod"], Tags(shell.Session));
        Assert.Contains(shell.Shell.Toasts.Shown, shown => shown.Tone == ToastTone.Warning);
    });

    /// <summary>An item another protected stage still holds is asked about as before, so the toast says nothing of agents.</summary>
    [Fact]
    public Task Still_protected_elsewhere_the_toast_says_nothing_of_agents() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-still-", vault =>
        {
            SeedWithoutClash(vault);
            Assert.True(vault.AddTag(_resend, "env:shop:prod"));
        });
        var project = shell.OpenProject();
        project.SelectedProfile = "prod";

        await TakeOut(project);
        shell.Settle();

        Assert.Contains(shell.Shell.Toasts.Shown, shown => shown.Message == "Took Resend out of prod. The item and its fields stay.");
    });

    /// <summary>A change still waiting its turn at a lock writes nothing, and what it was about is named for the notice after the unlock.</summary>
    [Theory]
    [InlineData("take out", "Resend")]
    [InlineData("undo", "Resend")]
    [InlineData("add", "Spare")]
    [InlineData("rename stage", "billing")]
    [InlineData("remove stage", "billing")]
    [InlineData("delete", "billing")]
    public Task A_change_waiting_at_a_lock_writes_nothing_and_is_named(string change, string named) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-project-lock-", vault =>
        {
            Seed(vault);
            vault.AddEntry(new VaultEntry { Title = "Spare" });
        });
        var project = shell.OpenProject();
        var path = shell.Session.VaultPath!;

        if (change == "undo")
        {
            await TakeOut(project);
            shell.Settle();
        }

        var before = Held(shell.Session.Unlocked!);
        List<string?> lost = [];
        shell.Session.NotSavedAtLock += (_, dropped) =>
        {
            lock (lost)
            {
                lost.Add(dropped.Item);
            }
        };
        using var held = LockDuringASaveTests.Held.At(shell.Session.Unlocked!, "writing");
        var saving = shell.Session.WriteAsync(vault => vault.AddTag(_backup, "first"), added => added);
        held.WaitUntilReached();
        var waiting = Start();

        var locking = shell.Session.LockAsync(VaultLockReason.Manual);
        held.Release();
        await locking;
        await saving;
        await waiting;
        await shell.Session.WritingAsync(() => true);

        Assert.Equal([named], lost);
        using var reopened = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Contains("first", reopened.Tags(_backup)!);
        Assert.Equal(before, Held(reopened));

        Task Start()
        {
            switch (change)
            {
                case "take out":
                    return TakeOut(project);
                case "undo":
                    shell.Shell.Toasts.Shown.Single(shown => shown.HasOffer).ActCommand.Execute(null);
                    return Task.CompletedTask;
                case "add":
                    project.BeginAddEntryToStageCommand.Execute(null);
                    return project.AddItemCommand.ExecuteAsync(project.EntryCandidates.Single(candidate => candidate.Display == "Spare"));
                case "rename stage":
                    project.BeginRenameStage("prod");
                    project.StageRenameTo = "release";
                    project.ConfirmRenameStageCommand.Execute(null);
                    Assert.True(project.IsConfirmingLoosening);
                    return project.ConfirmRenameStageCommand.ExecuteAsync(null);
                case "remove stage":
                    project.BeginRemoveStage("dev");
                    return project.ConfirmRemovalCommand.ExecuteAsync(null);
                default:
                    project.BeginDeleteCommand.Execute(null);
                    return project.ConfirmRemovalCommand.ExecuteAsync(null);
            }
        }

        static List<string> Held(Vault vault) =>
            [.. ProjectCatalog.Read(vault).Find("billing")!.Environments.SelectMany(stage => stage.Members.Select(item => $"{stage.Name}: {item.Title}"))];
    });

    [Fact]
    public Task Undo_after_the_item_is_gone_says_so_and_makes_nothing() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-gone-", Seed);
        await TakeOut(shell.OpenProject());
        var toast = shell.Shell.Toasts.Shown.Single(shown => shown.HasOffer);
        Assert.Equal(WriteOutcome.Saved, shell.Session.Write(vault => vault.RemoveEntry(_resend), removed => removed != DeletionOutcome.NothingMatched).Outcome);

        toast.ActCommand.Execute(null);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        Assert.Contains(shell.Shell.Toasts.Shown, shown => shown.Message == "Resend changed since, so nothing was undone.");
        Assert.Null(shell.Session.Read(vault => vault.Tags(_resend), []));
    });

    [Fact]
    public Task A_failed_save_leaves_the_item_in_the_stage() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-fails-", Seed);
        var project = shell.OpenProject();
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        await TakeOut(project);
        shell.Settle();

        Assert.Equal(["env:billing", "env:billing:prod"], Tags(shell.Session).Order(StringComparer.Ordinal));
        Assert.True(Row(project, "RESEND_API_KEY").HasValue);
        Assert.NotNull(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).Error);
        Assert.DoesNotContain(shell.Shell.Toasts.Shown, shown => shown.HasOffer);
    });

    [Fact]
    public Task Two_vaults_keep_apart_and_a_lock_before_undo_writes_nothing() => ImportWithTwoVaultsTests.WithAcmeInView(async (shell, acme, _) =>
    {
        foreach (var session in (AppVaultSession[])[shell.Session, acme.Session])
        {
            Assert.Equal(WriteOutcome.Saved, session.Write(vault => { Seed(vault); return true; }, changed => changed).Outcome);
        }

        var project = shell.OpenProject();
        await TakeOut(project);
        shell.Settle();
        Assert.Equal(["env:billing:prod"], Tags(acme.Session));
        Assert.Equal(2, Tags(shell.Session).Count);

        var toast = shell.Shell.Toasts.Shown.Single(shown => shown.HasOffer);
        var path = acme.Session.VaultPath!;
        shell.Shell.Vaults!.LockAlone(acme);
        shell.Shell.CountWhenAVaultChanged();
        shell.Settle();
        toast.ActCommand.Execute(null);
        shell.Settle();

        Assert.Equal(2, Tags(shell.Session).Count);
        using var reopened = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Equal(["env:billing:prod"], reopened.Tags(_resend));
    });

    /// <summary>What the row says of the value's source goes as the keyboard shows the value while the pointer rests on the source.</summary>
    [Fact]
    public Task The_sources_tooltip_is_closed_over_a_value_just_shown() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-shown-tip-", vault => SeedShown(vault, _shown));
        shell.OpenProject();
        shell.Settle();
        var line = ShownLine(shell);
        var cell = line.FindAncestorOfType<CopyableValue>()!;
        var source = line.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("value-source"));
        var tips = source.GetSelfAndVisualAncestors().OfType<Control>().TakeWhile(control => control is not FieldRow).Where(control => ToolTip.GetTip(control) is not null).ToList();

        foreach (var tipped in tips)
        {
            ToolTip.SetShowDelay(tipped, 0);
        }

        shell.Hover(source);
        shell.Settle();
        Assert.Contains(tips, ToolTip.GetIsOpen);

        Assert.True(cell.RevealToggle.Focus());
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.True(line.GetVisualDescendants().OfType<RevealedValue>().Single().IsRevealed);
        Assert.DoesNotContain(tips, ToolTip.GetIsOpen);
    });

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(720, 520)]
    public Task A_shown_row_draws_and_copies_the_value_and_not_its_source(double width, double height) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-shown-source-", vault => SeedShown(vault, _shown));
        shell.OpenProject();
        (shell.Window.Width, shell.Window.Height) = (width, height);
        shell.Settle();
        var line = ShownLine(shell);
        var cell = line.FindAncestorOfType<CopyableValue>()!;
        var value = line.GetVisualDescendants().OfType<RevealedValue>().Single();
        var source = line.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("value-source"));
        Assert.Equal("Resend", source.Text);
        var sourceStyle = TextStyle.Of(source);
        var masked = shell.Frame();
        Assert.True(masked.Shows("Resend", sourceStyle, masked.Of(line, shell.Window)), "the source isn't drawn at rest");

        shell.Hover(cell);
        shell.Tap(cell.RevealToggle);
        shell.Settle();
        var frame = shell.Frame();
        var style = TextStyle.Of(value) with { Size = value.RenderedFontSize };
        var within = frame.Of(line, shell.Window);
        var (drawn, name, nameAsValue) = (frame.Score(_shown, style, within), frame.Score("Resend", sourceStyle, within), frame.Score("Resend", style, within));
        Assert.Equal(_shown, value.Rendered);
        Assert.True(drawn >= DrawnFrame.Threshold, $"the value isn't drawn: {drawn}");
        Assert.True(name < DrawnFrame.Threshold && nameAsValue < DrawnFrame.Threshold, $"the source is drawn: {name}, {nameAsValue}");

        shell.Tap(cell.CopyButton);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();
        Assert.Equal(_shown, shell.Clipboard.Content);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);

        shell.Tap(cell.RevealToggle);
        shell.Settle();
        var hidden = shell.Frame();
        Assert.True(hidden.Score(_shown, style, hidden.Of(line, shell.Window)) < DrawnFrame.Threshold, "the value stays drawn");
        Assert.True(hidden.Shows("Resend", sourceStyle, hidden.Of(line, shell.Window)), "the source isn't back");
    });

    [Theory]
    [InlineData("hide")]
    [InlineData("time")]
    [InlineData("another row")]
    [InlineData("lock")]
    public Task A_cut_values_tooltip_goes_with_it_and_nothing_names_the_value(string way) => HeadlessSession.On(() =>
    {
        var text = string.Concat(Enumerable.Repeat("wqk7Hd2mZ", 30));
        using var shell = new RenderedShell("keypaste-shown-cut-", vault => SeedShown(vault, text));
        shell.Window.SetValue(CopyableValue.ClockProperty, shell.Clock);
        shell.OpenProject();
        shell.Settle();
        var line = ShownLine(shell);
        var cell = line.FindAncestorOfType<CopyableValue>()!;
        var value = line.GetVisualDescendants().OfType<RevealedValue>().Single();
        shell.Hover(cell);
        cell.RevealToggle.Toggle();
        shell.Frame();
        Assert.True(value.IsCut);
        ToolTip.SetIsOpen(value, true);
        shell.Settle();
        Assert.NotNull(ToolTip.GetTip(value));
        AssertUnnamed(shell.Window);

        switch (way)
        {
            case "hide":
                cell.RevealToggle.Toggle();
                break;
            case "time":
                shell.Clock.Advance(Mask.HideRevealedAfter);
                RenderedShell.Drain();
                break;
            case "another row":
                shell.Window.GetVisualDescendants().OfType<RevealedValue>().First(found => found.IsEffectivelyVisible && !ReferenceEquals(found, value) && found.Source is EnvVariableRow { Key: "PORT" }).BeginReveal();
                break;
            default:
                shell.PressLock();
                break;
        }

        RenderedShell.Drain();
        Assert.False(value.IsRevealed);
        Assert.Null(ToolTip.GetTip(value));
        Assert.False(ToolTip.GetIsOpen(value));
        Assert.DoesNotContain("wqk", value.Rendered, StringComparison.Ordinal);
        AssertUnnamed(shell.Window);

        static void AssertUnnamed(Window window)
        {
            var named = window.GetVisualDescendants().OfType<Control>().Where(control =>
            {
                var peer = ControlAutomationPeer.CreatePeerForElement(control);
                return peer.GetName()?.Contains("wqk7", StringComparison.Ordinal) == true || peer.GetHelpText()?.Contains("wqk7", StringComparison.Ordinal) == true;
            });
            Assert.Empty(named);
        }
    });

    [Theory]
    [InlineData("tag", "Resend")]
    [InlineData("rename", "billing")]
    public Task A_tag_fix_or_project_rename_waiting_at_a_lock_is_named(string change, string named) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-lost-more-", vault =>
        {
            SeedShown(vault, _shown);
            Assert.True(vault.AddTag(_resend, "env:billing:Prod"));
        });
        var project = shell.OpenProject();
        shell.Settle();
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
        var path = shell.Session.VaultPath!;
        var before = shell.Session.Unlocked!.Tags(_resend)!.Order(StringComparer.Ordinal).ToList();
        List<string?> lost = [];
        shell.Session.NotSavedAtLock += (_, dropped) =>
        {
            lock (lost)
            {
                lost.Add(dropped.Item);
            }
        };

        if (change == "rename")
        {
            project.BeginRenameCommand.Execute(null);
            project.RenameTo = "payments";
        }

        using var held = LockDuringASaveTests.Held.At(shell.Session.Unlocked!, "writing");
        var saving = shell.Session.WriteAsync(vault => { ProjectVariables.Set(vault, "other", "dev", "FIRST", "1"); return true; }, added => added);
        held.WaitUntilReached();
        var waiting = change == "tag" ? screen.IgnoredTag!.Change.ExecuteAsync(null) : project.ConfirmRenameCommand.ExecuteAsync(null);
        var locking = shell.Session.LockAsync(VaultLockReason.Manual);
        held.Release();
        await locking;
        await saving;
        await waiting;
        await shell.Session.LockFinished;

        Assert.Equal([named], lost);
        using var reopened = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Equal(before, reopened.Tags(_resend)!.Order(StringComparer.Ordinal));
        Assert.Contains("billing", ProjectCatalog.Read(reopened).Names);
        Assert.DoesNotContain("payments", ProjectCatalog.Read(reopened).Names);
    });

    /// <summary>A rename, stage removal or delete over two items of one name that can't be saved puts all of it back, and a later save carries none of it.</summary>
    [Theory]
    [InlineData("rename")]
    [InlineData("remove stage")]
    [InlineData("delete")]
    public Task A_failed_save_over_two_of_one_name_puts_everything_back(string change) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-twins-fail-", vault =>
        {
            SeedShown(vault, _shown);
            ProjectVariables.Set(vault, "billing", "prod", "HOME_KEY", "home");
            ProjectVariables.AddTwin(vault, "billing", "prod", "TWIN_KEY", "twin");
            Assert.True(ProjectRecords.Ensure(vault, "billing").Changed);
        });
        var project = shell.OpenProject();
        shell.Settle();
        var path = shell.Session.VaultPath!;
        var before = Held(shell.Session.Unlocked!);
        var good = File.ReadAllBytes(path);
        File.WriteAllText(path, "not a vault");

        switch (change)
        {
            case "rename":
                project.BeginRenameCommand.Execute(null);
                project.RenameTo = "payments";
                await project.ConfirmRenameCommand.ExecuteAsync(null);
                break;
            case "remove stage":
                project.BeginRemoveStage("prod");
                await project.ConfirmRemovalCommand.ExecuteAsync(null);
                break;
            default:
                project.BeginDeleteCommand.Execute(null);
                await project.ConfirmRemovalCommand.ExecuteAsync(null);
                break;
        }

        shell.Settle();
        Assert.Equal(before, Held(shell.Session.Unlocked!));

        File.WriteAllBytes(path, good);
        Assert.Equal(WriteOutcome.Saved, (await shell.Session.WriteAsync(vault => vault.AddTag(_resend, "later"), added => added)).Outcome);
        using var reopened = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Equal([.. before.Select(line => line.StartsWith("services/Resend", StringComparison.Ordinal) ? line + ",later" : line)], Held(reopened));

        static List<string> Held(Vault vault)
        {
            var tags = vault.ReadTags().ToDictionary(tagged => tagged.Name.Uuid!, tagged => string.Join(',', tagged.Tags.Order(StringComparer.Ordinal)));
            return [.. vault.ReadEntries().Select(entry => $"{entry.GroupPath}/{entry.Title} {entry.Uuid} {tags.GetValueOrDefault(entry.Uuid!)}").Order(StringComparer.Ordinal), $"trash {vault.ReadRecycled().Count}"];
        }
    });

    private static Task TakeOut(EnvProjectViewModel project) => Row(project, "RESEND_API_KEY").TakeOut!.ExecuteAsync(null);

    private static EnvKeyRow Row(EnvProjectViewModel project, string key) => project.Rows.Single(row => row.Key == key);

    private static List<string> Offered(RenderedShell shell, string key)
    {
        shell.Settle();
        var button = shell.Window.GetVisualDescendants().OfType<VariableMenu>().Single(menu => menu.IsVisible && menu.DataContext is EnvKeyRow row && row.Key == key).FindControl<Button>("VariableMore")!;
        Assert.Equal($"More actions for {key}", Avalonia.Automation.AutomationProperties.GetName(button));
        var menu = Assert.IsType<ButtonMenu>(button.Flyout);
        menu.ShowAt(button);
        shell.Settle();
        var offered = menu.Items.OfType<MenuItem>().Where(item => item.IsVisible).Select(item => $"{item.Header}").ToList();
        menu.Hide();
        shell.Settle();
        return offered;
    }

    private static List<string> Tags(AppVaultSession session) => session.Read(vault => vault.Tags(_resend)?.ToList() ?? [], []);

    private static void SeedWithoutClash(Vault vault)
    {
        Seed(vault);
        Assert.True(vault.RemoveTags(_backup, ["env:billing:prod"]));
    }

    private static void Seed(Vault vault)
    {
        foreach (var (name, value) in ((EntryName, string)[])[(_resend, "re_1"), (_backup, "re_2")])
        {
            vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title });
            Assert.True(vault.SetFields(name, [new FieldWrite("RESEND_API_KEY", value)]));
            Assert.True(vault.AddTag(name, "env:billing:prod"));
        }

        Assert.True(vault.AddTag(_resend, "env:billing"));
        ProjectVariables.Set(vault, "billing", "dev", "PORT", "80");
        ProjectVariables.Set(vault, "billing", "dev", "MAIL_KEY", FieldReferences.To(_resend with { Uuid = vault.EntryUuid(_resend) }, "RESEND_API_KEY"));
    }

    private static SourcedValue ShownLine(RenderedShell shell) =>
        shell.Window.GetVisualDescendants().OfType<SourcedValue>().Single(found => found is { IsEffectivelyVisible: true, DataContext: EnvVariableRow { Key: "RESEND_API_KEY" } });

    private static void SeedShown(Vault vault, string value)
    {
        vault.AddEntry(new VaultEntry { GroupPath = _resend.GroupPath, Title = _resend.Title });
        Assert.True(vault.SetFields(_resend, [new FieldWrite("RESEND_API_KEY", value)]));
        Assert.True(vault.AddTag(_resend, "env:billing"));
        ProjectVariables.Set(vault, "billing", "dev", "PORT", "80");
    }
}
