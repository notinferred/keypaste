using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.Views.Projects;
using Xunit;
using Xunit.Sdk;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A secret in a project's table never reaches a screen reader: a box says its key and environment, whatever is typed, saved or shown in it.</summary>
[Trait("Level", "UI")]
public sealed class TableSecretsTests
{
    private const string _secret = "zq-made-up-7f3";

    [Fact]
    public Task A_cell_tells_its_key_and_environment_and_never_its_secret() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        var table = project.Table;

        table.BeginEdit(table.Find("SESSION_SECRET")!["dev"]);
        shell.Settle();
        var editor = shell.Named<SecretEditor>("CellEditor");
        editor.SelectAll();
        WindowInput.Type(shell.Window, _secret);
        Assert.Equal(_secret, table.EditText!.Compose());
        Assert.Equal("SESSION_SECRET in dev", ControlAutomationPeer.CreatePeerForElement(editor).GetName());
        AutomationSurface.AssertNothingExposes(shell.Window, _secret);

        table.EndEdit();
        shell.Settle();
        TellsNothing(shell);

        table.SaveAllAsync().Finish();
        shell.Settle();
        Assert.False(table.HasChanges);
        TellsNothing(shell);
    });

    [Fact]
    public Task A_new_keys_values_tell_the_key_and_environment_and_never_the_secret() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        project.Table.AddKey("NEW_SECRET");
        shell.Settle();

        var box = Assert.Single(shell.Window.GetVisualDescendants().OfType<SecretEditor>(), editor => ControlAutomationPeer.CreatePeerForElement(editor).GetName() == "Value of NEW_SECRET");
        box.Focus();
        WindowInput.Type(shell.Window, _secret);
        Assert.Equal(_secret, project.Table.NewKey!.Value.Compose());
        Assert.True(box.ShowsValue);

        // Dots once the keyboard leaves it.
        shell.Named<TextBox>("NewKeyName").Focus();
        shell.Settle();
        Assert.False(box.ShowsValue);
        AutomationSurface.AssertNothingExposes(shell.Window, _secret);
    });

    [Fact]
    public Task The_changes_draw_a_revealed_secret_and_never_tell_it() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        project.Table.Type("SESSION_SECRET", "dev", _secret);
        project.Table.ShowsChanges = true;
        RenderedShell.Drain();
        project.Table.RevealChanges();
        RenderedShell.Drain();

        var list = shell.Named<Popup>("ChangesList").Child!;
        Assert.Contains(list.GetVisualDescendants().OfType<RevealedValue>(), value => value.IsEffectivelyVisible && value.Rendered == _secret);
        AutomationSurface.AssertNothingExposes(list, _secret);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Values_shown_beside_one_another_hide_after_their_time_or_as_the_window_is_left(bool leaves) => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        var table = project.Table;
        table.Type("SESSION_SECRET", "dev", _secret);
        table.ShowsChanges = true;
        shell.Settle();
        using var earlier = new ValueChoicesViewModel(table, Strings.EarlierValues, table.Find("SESSION_SECRET")!["dev"], [new ValueChoice("made-up-old", "Monday", () => { }, Shows: true)], () => { });
        using var byHand = new HandEditsViewModel(table, "shop", new HandChanges([]), null, new AsyncRelayCommand(() => Task.CompletedTask), new AsyncRelayCommand(() => Task.CompletedTask), () => { });
        table.RevealChangesCommand.Execute(null);
        earlier.ToggleRevealCommand.Execute(null);
        byHand.RevealCommand.Execute(null);

        shell.SessionClock.Advance(Mask.HideRevealedAfter - TimeSpan.FromSeconds(1));
        shell.Settle();
        Assert.Equal(_secret, Changed().After.Text);
        Assert.True(earlier.Reveals && byHand.Reveals);

        if (leaves)
        {
            WindowInput.Deactivate(shell.Window);
        }
        else
        {
            shell.SessionClock.Advance(TimeSpan.FromSeconds(1));
        }

        shell.Settle();
        Assert.False(table.RevealsChanges);

        // The list closes as the window is left, so it is opened again.
        table.ShowsChanges = true;
        shell.Settle();
        Assert.True(Changed() is { Before.IsMasked: true, After.IsMasked: true });
        Assert.True(earlier.Rows[0].Value.IsMasked);
        Assert.False(byHand.Reveals);

        TableChangeLine Changed() => Assert.Single(Assert.Single(table.Changes).Lines);
    });

    [Fact]
    public Task The_menu_of_a_key_just_saved_offers_to_mark_it_before_the_table_is_read_again() => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project);
        var table = project.Table;
        table.AddKey("PORT");
        table.NewKey!.Value.TypeOver("8080");
        Assert.True(table.FinishNewKey());
        using ManualResetEventSlim held = new();
        table.Session.WriteEnded += (_, _) => held.Wait(TimeSpan.FromSeconds(30));
        var saving = table.SaveAllAsync();

        try
        {
            await table.WriteEnded;
            Assert.False(saving.IsCompleted);
            shell.Window.UpdateLayout();

            Assert.True(Port().Cell!.Row.IsNew);

            Port().OpenMenu();

            var menu = Port().Menu!;
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => item.Name == "KeyMarkNotSecret");
            menu.Hide();
        }
        finally
        {
            held.Set();
        }

        Assert.True(await saving);

        // Not by what settles the window first, which waits for the readings held here.
        TableCellView Port() => shell.Window.GetVisualDescendants().OfType<TableCellView>().Single(view => view.Cell is { Row.Name: "PORT", Environment: "dev" });
    });

    [Theory]
    [InlineData("time")]
    [InlineData("window")]
    [InlineData("page")]
    [InlineData("lock")]
    public Task The_box_of_earlier_values_hides_them(string how) => HeadlessSession.On(() =>
    {
        using var shell = Open(out _);
        var cell = shell.Window.TableCell("SESSION_SECRET", "dev");
        cell.OpenMenu();
        shell.Settle();
        var menu = cell.Menu!;
        menu.Items.OfType<MenuItem>().Single(item => item.Name == "CellHistory").Command!.Execute(null);
        menu.Hide();
        shell.Settle();
        var box = Menus.Presenter(cell.Opened!);
        var values = Assert.IsType<ValueChoicesViewModel>(box.GetVisualDescendants().OfType<ValueChoicesView>().Single().DataContext);
        values.ToggleRevealCommand.Execute(null);
        shell.Settle();
        Assert.Contains(box.GetVisualDescendants().OfType<RevealedValue>(), Shows);

        switch (how)
        {
            case "time":
                shell.SessionClock.Advance(Mask.HideRevealedAfter);
                break;
            case "window":
                WindowInput.Deactivate(shell.Window);
                break;
            case "page":
                shell.Shell.Current = Destinations.All.Single(each => each.Kind == DestinationKind.Settings);
                break;
            default:
                shell.Session.Lock(VaultLockReason.Idle);
                shell.UntilLocked();
                break;
        }

        RenderedShell.Drain();
        Assert.True(cell.Opened is null || !values.Reveals);
        Assert.DoesNotContain(box.GetVisualDescendants().OfType<RevealedValue>(), value => value.IsAttachedToVisualTree() && Shows(value));

        static bool Shows(RevealedValue value) => value.IsEffectivelyVisible && value.IsRevealed;
    });

    /// <summary>The search the other tests rely on finds a value that a name, a help text or a list's words hold.</summary>
    [Theory]
    [InlineData("name")]
    [InlineData("help")]
    [InlineData("editor")]
    [InlineData("listed")]
    public Task A_secret_put_where_a_screen_reader_looks_is_found(string place) => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        project.Table.Type("SESSION_SECRET", "dev", _secret);
        shell.Settle();
        var cell = Cell(shell);
        AutomationSurface.AssertNothingExposes(shell.Window, _secret);

        switch (place)
        {
            case "name":
                AutomationProperties.SetName(cell, $"SESSION_SECRET in dev, {_secret}");
                break;

            case "help":
                AutomationProperties.SetHelpText(cell, _secret);
                break;

            case "editor":
                project.Table.BeginEdit(cell.Cell!);
                shell.Settle();
                AutomationProperties.SetName(shell.Named<SecretEditor>("CellEditor"), _secret);
                break;

            default:
                var listed = new TableValueView { DataContext = TableValue.Of(_secret, isSecret: false, reveals: true) };
                ((Panel)cell.GetVisualDescendants().OfType<RevealedValue>().Single().Parent!).Children.Add(listed);
                shell.Settle();
                break;
        }

        Assert.ThrowsAny<XunitException>(() => AutomationSurface.AssertNothingExposes(shell.Window, _secret));
    });

    // At rest, then revealed.
    private static void TellsNothing(RenderedShell shell)
    {
        var cell = Cell(shell);
        AutomationSurface.AssertNothingExposes(shell.Window, _secret);

        cell.Focus(NavigationMethod.Directional);
        shell.Settle();
        WindowInput.Tap(shell.Window, cell.GetVisualDescendants().OfType<RevealButton>().Single());
        shell.Settle();
        var value = cell.GetVisualDescendants().OfType<RevealedValue>().Single();
        Assert.Equal(_secret, value.Rendered);
        Assert.StartsWith("SESSION_SECRET, dev, ", ControlAutomationPeer.CreatePeerForElement(cell).GetName(), StringComparison.Ordinal);
        AutomationSurface.AssertNothingExposes(shell.Window, _secret);
        value.EndReveal();
    }

    private static TableCellView Cell(RenderedShell shell) =>
        shell.Window.TableCell("SESSION_SECRET", "dev");

    private static RenderedShell Open(out EnvProjectViewModel project)
    {
        var shell = new RenderedShell("keypaste-table-secrets-", ProjectTableSample.Fill);
        shell.Window.Width = 1240;
        shell.Window.Height = 800;
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        projects.OpenCommand.Execute(ProjectTableSample.Shopfront);
        shell.Settle();
        project = projects.OpenProject!;
        return shell;
    }
}
