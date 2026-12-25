using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.Views.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A project's sheets over the window: the page behind waits, and none closes over a write that still happens.</summary>
[Trait("Level", "UI")]
public sealed class ProjectSheetsTests
{
    private static readonly string[] _behind = [Desktop.Resources.Strings.Delete, Desktop.Resources.Strings.Duplicate, Desktop.Resources.Strings.NewItemLabel];

    [Fact]
    public Task Nothing_behind_a_sheet_of_a_project_acts_while_it_shows() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Assert.False(shell.Shell.IsCovered);

        Wait(project.CheckAsync("SEARCH_LIMIT=20\nSEARCH_ENABLED=true", null));
        shell.Settle();
        AssertCovered(shell);
        project.Import!.CancelCommand.Press();
        shell.Settle();
        Assert.False(shell.Shell.IsCovered);

        project.BeginDeleteCommand.Press();
        shell.Settle();
        AssertCovered(shell);
        project.CancelRemovalCommand.Press();
        shell.Settle();
        Assert.False(shell.Shell.IsCovered);
    });

    [Fact]
    public Task Nothing_behind_a_sheet_of_the_agents_page_acts_while_it_shows() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-sheets-", ProjectTableSample.Fill);
        var agents = shell.Show<AgentActivityViewModel>(DestinationKind.AgentActivity);
        shell.Settle();
        Assert.False(shell.Shell.IsCovered);

        agents.StartConnect();
        shell.Settle();
        Assert.True(agents.HasSheet);
        AssertCovered(shell);
    });

    [Fact]
    public Task Deleting_to_the_start_in_a_cell_deletes_text_and_never_an_item() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        var table = project.Table;
        table.BeginEdit(table.Find("EMAIL_FROM")!["dev"]);
        shell.Settle();
        var items = shell.Session.Read(vault => vault.ReadVariableItems().Count, 0);

        Assert.True(shell.Named<SecretEditor>("CellEditor").IsFocused);
        Assert.False(Command(shell, Desktop.Resources.Strings.Delete).CanRun());
        shell.Window.KeyPressQwerty(PhysicalKey.Backspace, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        shell.Settle();

        Assert.True(table.EditText!.Length < "shop@acme.dev".Length);
        Assert.NotNull(table.Find("EMAIL_FROM"));
        Assert.Equal(items, shell.Session.Read(vault => vault.ReadVariableItems().Count, 0));
    });

    [Fact]
    public Task Nothing_takes_a_change_back_while_Save_writes_it() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        var table = project.Table;
        table.BeginEdit(table.Find("SESSION_SECRET")!["dev"]);
        table.EditText!.Load("made-up-saved");
        table.EndEdit();
        table.ShowsChanges = true;

        var saving = table.SaveAllAsync();
        Assert.True(table.IsSaving);
        Assert.False(table.DiscardCommand.CanExecute(null));
        Assert.False(table.AddKeyCommand.CanExecute(null));
        Assert.All(table.Changes, change => Assert.False(change.Undo.CanExecute(null)));

        // Leaving waits for the save and then goes, with nothing to ask.
        var left = false;
        Assert.True(shell.Shell.AsksBeforeDroppingTable(() => left = true));
        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.False(left);

        Wait(saving);
        shell.Settle();
        Assert.True(left);
        Assert.False(table.HasChanges);
        Assert.Equal("made-up-saved", table.Find("SESSION_SECRET")!["dev"].Read());
    });

    [Fact]
    public Task No_sheet_that_writes_the_vault_closes_before_it_is_written() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);

        Wait(project.CheckAsync("SEARCH_LIMIT=20", null));
        var import = project.Import!;
        var importing = import.ImportCommand.ExecuteAsync(null);
        Assert.Same(import, project.Import);
        Assert.False(import.CancelCommand.CanExecute(null));
        Wait(importing);
        Assert.Null(project.Import);

        project.BeginRemoveEnvironment("staging");
        var removing = project.ConfirmRemovalCommand.ExecuteAsync(null);
        Assert.True(project.IsConfirmingRemoval);
        Assert.False(project.CancelRemovalCommand.CanExecute(null));
        Wait(removing);
        Assert.False(project.IsConfirmingRemoval);

        project.BeginRenameEnvironment("prod");
        project.EnvironmentRenameTo = "live";
        var renaming = project.ConfirmRenameEnvironmentCommand.ExecuteAsync(null);
        Assert.True(project.IsRenamingEnvironment);
        Assert.False(project.CancelRenameEnvironmentCommand.CanExecute(null));
        Wait(renaming);
        Assert.False(project.IsRenamingEnvironment);

        project.Seal.BeginRotateCommand.Press();
        var rotating = project.Seal.RotateCommand.ExecuteAsync(null);
        Assert.True(project.Seal.IsConfirmingRotate);
        Assert.False(project.Seal.CancelRotateCommand.CanExecute(null));
        Wait(rotating);
        Assert.False(project.Seal.IsConfirmingRotate);
    });

    [Fact]
    public Task Each_sheet_of_a_project_takes_the_keyboard_and_gives_it_back_where_it_was() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        var files = (ProjectFilesStandIn)shell.Shell.ProjectFiles;
        var folder = new ProjectFolder(Path.Combine(shell.Home, "shopfront"), "dev") { KeepsFile = true };
        var waiting = folder with { Stop = EnvFileStop.ChangedByHand };
        (string Sheet, Action Open)[] sheets =
        [
            ("ImportSheet", () => Wait(project.CheckAsync("SEARCH_LIMIT=20", null))),
            ("RemovalSheet", () => project.BeginDeleteCommand.Press()),
            ("RenameSheet", () => project.BeginRenameEnvironment("prod")),
            ("RotateSheet", () => project.Seal.BeginRotateCommand.Press()),
            ("CopySheet", () => Wait(project.Copy.CopyAsync("prod"))),
            ("FileSheet", () => Stand(folder, () => project.Files.Rows[0].Stop.Execute(null))),
            ("FileSheet", () => Stand(folder with { KeepsFile = false }, () => project.Files.Rows[0].Act!.Execute(null))),
            ("FileSheet", () => Stand(waiting, () => project.Files.Rows[0].Act!.Execute(null))),
        ];

        Assert.Equal(DeclaredSheets(shell), sheets.Select(each => each.Sheet).Distinct().Order(StringComparer.Ordinal));

        foreach (var (name, open) in sheets)
        {
            var before = shell.Named<Avalonia.Controls.Control>("NewKey");
            before.Focus(NavigationMethod.Tab);
            open();
            shell.Settle();
            var sheet = shell.Named<Avalonia.Controls.Border>(name);
            Assert.True(sheet.IsVisible, name);
            Assert.True(sheet.IsKeyboardFocusWithin, $"{name} opened without the keyboard");

            WindowInput.Escape(shell.Window);
            shell.Settle();
            Assert.False(sheet.IsVisible, name);
            Assert.True(before.IsFocused, $"{name} closed and the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
        }

        void Stand(ProjectFolder held, Action ask)
        {
            files.Set(ProjectTableSample.Shopfront, held);
            ask();
        }
    });

    // Every sheet the page declares, so a new one fails the test until it is listed there.
    private static IEnumerable<string> DeclaredSheets(RenderedShell shell) =>
        shell.Window.GetVisualDescendants().OfType<EnvSetsView>().Single().GetVisualDescendants().OfType<WindowSheet>().Select(sheet => sheet.Name!).Order(StringComparer.Ordinal);

    private static void AssertCovered(RenderedShell shell)
    {
        Assert.True(shell.Shell.IsCovered);
        Assert.All(_behind, name => Assert.False(Command(shell, name).CanRun(), name));
    }

    private static AppCommand Command(RenderedShell shell, string header) =>
        shell.Commands.Menus.SelectMany(group => group.Entries).OfType<AppCommand>().First(command => command.Header == header);

    private static void Wait(Task done)
    {
        Eventually.Holds(() =>
        {
            RenderedShell.Drain();
            return done.IsCompleted;
        }, TimeSpan.FromSeconds(10), "it never finished");
        done.GetAwaiter().GetResult();
    }

    private static RenderedShell Open(out EnvProjectViewModel project)
    {
        var shell = new RenderedShell("keypaste-sheets-", ProjectTableSample.Fill);
        shell.Window.Width = 1240;
        shell.Window.Height = 800;
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        projects.OpenCommand.Execute(ProjectTableSample.Shopfront);
        shell.Settle();
        project = projects.OpenProject!;
        return shell;
    }
}
