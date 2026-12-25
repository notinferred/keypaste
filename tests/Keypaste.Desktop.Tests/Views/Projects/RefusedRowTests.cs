using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>What a row says of a refused value is what a run does, in each stage, and putting a link right says what else it changes.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class RefusedRowTests
{
    private static readonly EntryName _live = new("services", "Live");
    private static readonly EntryName _test = new("services", "Test");
    private static readonly EntryName _shared = new("services", "Shared");
    private static readonly EntryName _second = new("services", "Second");

    [Theory]
    [InlineData("fine")]
    [InlineData("deleted")]
    [InlineData("source expired")]
    [InlineData("holder expired")]
    [InlineData("holder expired and link broken")]
    [InlineData("private key")]
    [InlineData("source holds a placeholder")]
    [InlineData("case")]
    [InlineData("clash")]
    [InlineData("clash with one broken")]
    [InlineData("clash with one expired")]
    [InlineData("two broken alike")]
    [InlineData("empty file")]
    [InlineData("through another")]
    public Task Every_stage_counts_what_its_run_refuses(string cause) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-refused-parity-", vault => Seed(vault, cause));
        var project = shell.OpenProject();

        foreach (var stage in (string[])["dev", "prod"])
        {
            project.SelectedProfile = stage;
            shell.Settle();
            var run = shell.Session.Read(vault => EnvResolution.Resolve(vault, "billing", stage, shell.Clock), null)!;
            var refused = run.Outcome == EnvOutcome.Unusable && !run.LacksOnlyPicks;
            var keys = run.Problems.Where(problem => !run.AsksWhichItem(problem.Key)).Select(problem => problem.Key).Distinct().Order(StringComparer.Ordinal).ToList();

            Assert.Equal(refused, project.HasRefused);
            Assert.Equal(keys, project.Rows.Where(row => row.IsRefused).Select(row => row.Key).Order(StringComparer.Ordinal));
        }
    });

    /// <summary>A run asks which of two items to use though one gives no value, so its row offers the pick, and the one that works starts the run.</summary>
    [Theory]
    [InlineData("clash with one broken")]
    [InlineData("clash with one expired")]
    public Task A_working_item_can_be_picked_beside_one_that_gives_no_value(string cause) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-refused-pick-", vault => Seed(vault, cause));
        var project = shell.OpenProject();
        shell.Settle();
        Assert.True(Row(project).HasPicker);
        Assert.Equal("2 items hold it with different values", Row(project).Source);
        Assert.DoesNotContain("refuses", Row(project).Tip, StringComparison.Ordinal);

        // The one that gives nothing stops the run once it is picked, and the pick can still be changed.
        await Pick("Shared");
        Assert.True(Row(project).IsRefused);
        Assert.True(project.HasRefused);
        Assert.True(Row(project).HasPicker);

        await Pick("Second");
        Assert.False(project.HasRefused);
        Assert.Equal("another-value", shell.Session.Read(vault => EnvResolution.Resolve(vault, "billing", "dev", shell.Clock), null)!.VariableOf("API_KEY")!.Value);

        async Task Pick(string title)
        {
            await ((IAsyncRelayCommand)Row(project).Holders.Single(holder => holder.Title == title).Pick).ExecuteAsync(null);
            shell.Settle();
        }
    });

    /// <summary>As the replace form names each stage that reads the item, the picker does.</summary>
    [Fact]
    public Task Linking_a_value_other_stages_read_names_them() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-refused-shared-", vault => Seed(vault, "deleted"));
        var project = shell.OpenProject();
        shell.Settle();
        Row(project).Variable!.ReplaceCommand.Execute(null);
        Assert.Contains("prod", project.ReplacePrompt, StringComparison.Ordinal);
        project.CancelReplaceCommand.Execute(null);
        shell.Settle();

        Row(project).Broken!.Link.Execute(null);
        shell.Settle();
        Assert.Equal("Links API_KEY on services/Shared, which billing/dev and billing/prod read.", project.Link.Reaches);
        var picker = shell.Window.GetVisualDescendants().OfType<Popup>().Single(popup => popup.Name == "LinkPicker").Child!;
        var said = string.Join('|', picker.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text));
        await project.Link.ChooseCommand.ExecuteAsync(project.Link.PickOptions.Single(pick => pick.Item.Title == "Test" && pick.Field == "KEY"));
        shell.Settle();
        var prod = shell.Session.Read(vault => EnvResolution.Resolve(vault, "billing", "prod", shell.Clock), null)!;
        Assert.Equal("test-value", prod.Variables.Single(variable => variable.Key == "API_KEY").Value);
        Assert.Contains("billing/prod", said, StringComparison.Ordinal);
    });

    /// <summary>Whatever a run refuses a value for, its tooltip is whole sentences, each naming the item.</summary>
    [Theory]
    [InlineData("deleted", "API_KEY is a reference to an item the vault no longer has (services/Shared). An agent's run refuses it.")]
    [InlineData("holder expired", "API_KEY expired 2020-01-02 03:04:05Z (services/Shared). An agent's run refuses it.")]
    [InlineData("case", "API_KEY differs only in case from api_key (services/Shared). An agent's run refuses it.")]
    [InlineData("holder expired and link broken", "API_KEY expired 2020-01-02 03:04:05Z (services/Shared). It is a reference to an item the vault no longer has (services/Shared). An agent's run refuses it.")]
    public Task The_tooltip_says_why_in_sentences(string cause, string said) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-refused-tip-", vault => Seed(vault, cause));

        Assert.Equal(said, Row(shell.OpenProject()).Selected.Tip);
    });

    [Theory]
    [InlineData("source holds a placeholder")]
    [InlineData("private key")]
    [InlineData("empty file")]
    public Task Any_other_reason_reads_on_from_the_name(string cause) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-refused-tip-", vault => Seed(vault, cause));
        var refused = shell.OpenProject().Rows.Where(row => row.IsRefused).ToList();

        Assert.NotEmpty(refused);
        Assert.All(refused, row => Assert.Matches($@"^{row.Key} (is|holds) [^.]*\(services/Shared\)\. An agent's run refuses it\.$", row.Selected.Tip));
    });

    [Fact]
    public Task A_lock_closes_the_picker_and_reads_nothing_more() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-refused-lock-", vault => Seed(vault, "deleted"));
        var project = shell.OpenProject();
        shell.Settle();
        Row(project).Broken!.Link.Execute(null);
        shell.Settle();
        Assert.NotEmpty(project.Link.PickOptions);

        shell.PressLock();
        RenderedShell.Drain();

        Assert.Empty(project.Link.PickOptions);
        Assert.Empty(project.Rows);
        Assert.False(project.HasRefused);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Control>(), control => ControlAutomationPeer.CreatePeerForElement(control).GetName()?.Contains("API_KEY", StringComparison.Ordinal) == true);
    });

    [Theory]
    [InlineData("restore")]
    [InlineData("link")]
    [InlineData("tag")]
    public Task A_project_left_while_it_saves_reads_nothing_back(string change) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-refused-left-", vault => Seed(vault, "deleted"));
        var project = shell.OpenProject();
        shell.Settle();
        var broken = Row(project).Broken!;
        using var held = LockDuringASaveTests.Held.At(shell.Session.Unlocked!, "writing");
        var saving = shell.Session.WriteAsync(vault => vault.AddTag(_test, "first"), added => added);
        held.WaitUntilReached();
        Task waiting;

        if (change == "restore")
        {
            waiting = broken.Restore!.ExecuteAsync(null);
        }
        else if (change == "tag")
        {
            project.Environments.Single(stage => stage.Name == "dev").AddEntry.Execute(null);
            waiting = project.AddItemCommand.ExecuteAsync(project.EntryCandidates.Single(item => item.Display == "Test"));
        }
        else
        {
            broken.Link.Execute(null);
            waiting = project.Link.ChooseCommand.ExecuteAsync(project.Link.PickOptions.Single(pick => pick.Item.Title == "Test" && pick.Field == "KEY"));
        }

        shell.Shell.Current = Destinations.Of(DestinationKind.Entries);
        held.Release();
        await saving;
        await waiting;
        shell.Settle();

        Assert.Equal(change == "tag", shell.Session.Read(vault => vault.Tags(_test)!.Contains("env:billing"), false));
        Assert.Equal(change != "tag", shell.Session.Read(vault => EnvResolution.Resolve(vault, "billing", "dev", shell.Clock).Outcome, default) == EnvOutcome.Resolved);
        Assert.Empty(project.Rows);
        Assert.Null(project.Matrix);
    });

    /// <summary>A long name gives way, never the reason, and the tooltip has both whole.</summary>
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(720, 520)]
    public Task A_long_name_leaves_the_reason_readable(double width, double height) => HeadlessSession.On(() =>
    {
        const string title = "Error tracker for the storefront, the warehouse and the returns desk";
        using var shell = new RenderedShell("keypaste-refused-long-", vault =>
        {
            Seed(vault, "fine");
            Assert.Equal(OrganizeOutcome.Renamed, vault.RenameEntry(_live, title, out var renamed));
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(renamed!));
        });
        var project = shell.OpenProject();
        (shell.Window.Width, shell.Window.Height) = (width, height);
        shell.Settle();
        var parts = ((Grid)shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text is { Name: "BrokenWords", IsEffectivelyVisible: true }).Parent!).Children.Cast<TextBlock>().ToList();
        var cell = parts[0].FindAncestorOfType<FieldCell>()!;

        Assert.Equal(["Missing: ", $"{title} › KEY", " was deleted"], parts.Select(part => part.Text));
        Assert.Equal([false, true, false], parts.Select(part => part.TextLayout.TextLines[0].HasCollapsed));
        Assert.InRange(parts[2].TranslatePoint(new Point(parts[2].Bounds.Width, 0), cell)!.Value.X, 0, cell.Bounds.Width);
        Assert.Equal($"Missing: {title} › KEY was deleted", AutomationProperties.GetName(parts[0]));
        Assert.StartsWith($"Missing: {title} › KEY was deleted\n", Row(project).Tip, StringComparison.Ordinal);
    });

    private static EnvKeyRow Row(EnvProjectViewModel project) => project.Rows.Single(row => row.Key == "API_KEY");

    private static void Seed(Vault vault, string cause)
    {
        foreach (var (name, value) in ((EntryName, string)[])[(_live, "live-value"), (_test, "test-value")])
        {
            vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title });
            Assert.True(vault.SetFields(name, [new FieldWrite("KEY", cause == "source holds a placeholder" && name == _live ? "{TOTP}" : value, Type: cause == "private key" && name == _live ? FieldType.PrivateKey : FieldType.Secret)]));
        }

        var link = FieldReferences.To(_live with { Uuid = vault.EntryUuid(_live) }, "KEY");
        var held = cause switch { "case" or "clash" or "empty file" => "own-value", "through another" => FieldReferences.To(_test with { Uuid = vault.EntryUuid(_test) }, "STEP"), _ => link };
        Hold(_shared, held);
        Assert.True(vault.AddTag(_shared, "env:billing:prod"));
        ProjectVariables.Set(vault, "billing", "dev", "PORT", "80");

        switch (cause)
        {
            case "deleted":
                Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_live));
                break;
            case "source expired":
                vault.SetExpiryUnchecked(_live, new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
                break;
            case "holder expired and link broken":
                Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_live));
                vault.SetExpiryUnchecked(_shared, new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
                break;
            case "holder expired":
                vault.SetExpiryUnchecked(_shared, new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
                break;
            case "case":
                Hold(new EntryName("env/billing", "api_key"), "1", "api_key");
                break;
            case "clash":
                Hold(_second, "another-value");
                break;
            case "clash with one broken":
                Hold(_second, "another-value");
                Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_live));
                break;
            case "clash with one expired":
                Hold(_second, "another-value");
                vault.SetExpiryUnchecked(_shared, new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
                break;
            case "two broken alike":
                Hold(_second, link);
                Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_live));
                break;
            case "empty file":
                Assert.True(vault.AddAttachment(_shared, "CERT_FILE", new MemoryStream(), out _));
                break;
            case "through another":
                Assert.True(vault.SetFields(_test, [new FieldWrite("STEP", link)]));
                Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_live));
                break;
        }

        void Hold(EntryName item, string value, string key = "API_KEY")
        {
            vault.AddEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title });
            Assert.True(vault.SetFields(item, [new FieldWrite(key, value)]));
            Assert.True(vault.AddTag(item, "env:billing"));
        }
    }
}
