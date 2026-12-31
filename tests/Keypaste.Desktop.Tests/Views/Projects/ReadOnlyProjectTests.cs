using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.Views.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A project whose vault can't be written: its values show and copy, what would change it is off with the reason said once, and no file in its folders changes.</summary>
[Trait("Level", "UI")]
public sealed class ReadOnlyProjectTests : IDisposable
{
    private const string _note = "Read-only: this vault's file can't be written.";

    private readonly string _place = Directory.CreateTempSubdirectory("keypaste-read-only-project-").FullName;
    private readonly FakeVaultFilePicker _picker = new();

    public ReadOnlyProjectTests()
    {
        Directory.CreateDirectory(Folder);
        _picker.DotEnvFolder = Folder;
    }

    private string Folder => Path.Combine(_place, "shop");

    private string EnvPath => Path.Combine(Folder, ".env");

    public void Dispose() => Directory.Delete(_place, recursive: true);

    [Fact]
    public Task Every_page_says_why_in_one_line_until_the_vault_can_be_written() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Assert.Null(Note());

        using (Marked(shell))
        {
            foreach (var page in Enum.GetValues<ProjectPage>())
            {
                project.ShowPage(page);
                shell.Settle();
                Assert.Equal(_note, Note()?.Text);
                Assert.Contains(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == _note && text.Classes.Contains("live"));
            }
        }

        Look(shell);
        Assert.Null(Note());

        TextBlock? Note() => shell.Window.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(text => text.Text == _note && text.IsEffectivelyVisible && !text.Classes.Contains("live"));
    });

    [Fact]
    public Task No_cell_opens_and_a_value_still_shows_and_copies() => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project);
        var table = project.Table;

        using (Marked(shell))
        {
            var cell = table.Find("API_KEY")!["dev"];
            table.BeginEdit(cell);
            Assert.Null(table.Editing);
            table.BeginEdit(table.Find("PORT")!["prod"]);
            Assert.Null(table.Editing);
            table.Clear(cell);
            table.RemoveKey(cell.Row);
            Assert.False(table.HasChanges);

            Assert.Equal(Pointers.Arrow, Pointers.Over(shell.Window, shell.Window.TableCell("API_KEY", "dev")));
            Assert.Equal("made-up-dev", cell.Reveal());
            await table.CopyAsync(cell);
            Assert.Equal("made-up-dev", shell.Clipboard.Content);
        }

        Look(shell);
        Assert.Equal(Pointers.Beam, Pointers.Over(shell.Window, shell.Window.TableCell("API_KEY", "dev")));
        table.BeginEdit(table.Find("PORT")!["prod"]);
        Assert.NotNull(table.Editing);
    });

    [Fact]
    public Task A_cells_menu_keeps_its_rows_with_those_that_change_it_off() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Assert.True(project.SaveAsync("dev", "API_KEY", "made-up-later").Finish());
        shell.Settle();
        string[] changing = ["CellGenerate", "CellFromLogin", "KeyMarkNotSecret", "CellClear", "KeyRemove"];

        using (Marked(shell))
        {
            var menu = Menu();
            Assert.Equal(changing, menu.Where(item => !item.Command!.CanExecute(null)).Select(item => item.Name));
            menu.Single(item => item.Name == "CellHistory").Command!.Press();
            shell.Settle();
            var earlier = Assert.IsType<ValueChoicesViewModel>(Assert.IsAssignableFrom<Control>(View().Opened!.Content).DataContext);
            Assert.True(earlier.CanUse);
            Assert.All(earlier.Rows, row => Assert.False(row.Use.CanExecute(null)));
            View().Opened!.Hide();
            shell.Settle();
        }

        Look(shell);
        Assert.All(Menu(), item => Assert.True(item.Command!.CanExecute(null), item.Name));

        TableCellView View() => shell.Window.TableCell("API_KEY", "dev");

        List<MenuItem> Menu()
        {
            View().OpenMenu();
            shell.Settle();
            var items = View().Menu!.ItemsSource!.OfType<MenuItem>().ToList();
            View().Menu!.Hide();
            shell.Settle();
            return items;
        }
    });

    [Fact]
    public Task Changes_typed_before_the_mark_wait_with_Save_saying_why() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        project.Table.Type("PORT", "dev", "9090");

        using (Marked(shell))
        {
            Assert.True(project.Table.SaveCommand.CanExecute(null));
            Assert.False(project.Table.SaveAllAsync().Finish());
            Assert.Contains(ReadOnlyMark.Why(ReadOnlyMark.File), project.Table.SaveProblem, StringComparison.Ordinal);
            Assert.Equal("9090", project.Table.Find("PORT")!["dev"].Read());
            Assert.True(project.Table.HasChanges);
        }

        Look(shell);
        Assert.True(project.Table.SaveAllAsync().Finish());
        Assert.Equal("9090", project.Table.Find("PORT")!["dev"].Read());
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_keys_not_secret_mark_stays_as_it_is(bool notSecret) => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);

        if (!notSecret)
        {
            project.Table.SetNotSecretAsync(project.Table.Find("PORT")!, true).Finish();
        }

        Assert.Equal(!notSecret, project.Table.Find("PORT")!.IsNotSecret);
        var said = shell.Shell.Toasts.Shown.Count;

        using (Marked(shell))
        {
            project.Table.SetNotSecretAsync(project.Table.Find("PORT")!, notSecret).Finish();
            Assert.Equal(!notSecret, project.Table.Find("PORT")!.IsNotSecret);
            Assert.Equal(said, shell.Shell.Toasts.Shown.Count);
            Assert.Null(Problem(shell));
        }
    });

    [Fact]
    public Task A_file_or_text_to_import_opens_nothing_and_the_reason_is_said() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        File.WriteAllText(EnvPath, "PORT=8081\nNEW=made-up\n");

        using (Marked(shell))
        {
            project.CheckFileAsync(EnvPath).Finish();
            Assert.Null(project.Import);
            Assert.Equal(_note, shell.Shell.Toasts.Shown[^1].Message);
        }

        Look(shell);
        project.CheckFileAsync(EnvPath).Finish();
        Assert.NotNull(project.Import);
    });

    [Fact]
    public Task A_kept_file_stays_with_its_environment_and_its_choices_are_off_with_the_reason() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Keep(project);
        shell.Settle();
        var before = File.ReadAllText(EnvPath);

        using (Marked(shell))
        {
            var row = Row(project);
            Assert.NotEmpty(row.Choices);
            Assert.All(row.Choices, choice => Assert.False(choice.Choose.CanExecute(null)));
            Assert.False(row.Stop.CanExecute(null));
            Assert.False(row.Unlink.CanExecute(null));

            var button = shell.Window.GetVisualDescendants().OfType<Button>().Single(shown => AutomationProperties.GetName(shown) == row.ChoicesLabel);
            Assert.True(button.IsEffectivelyEnabled);
            Assert.Equal(_note, AutomationProperties.GetHelpText(button));
            Assert.Equal(_note, ToolTip.GetTip(button));
            Assert.Equal(before, File.ReadAllText(EnvPath));
            Assert.Equal("dev", row.Environment);
        }

        Look(shell);
        Assert.Null(Row(project).ReadOnlyReason);
        Row(project).Choices.Single(choice => choice.Name == "prod").Choose.Press();
        Eventually.Holds(() => Settled(shell) && Row(project).Environment == "prod", TimeSpan.FromSeconds(20), "it never changed");
    });

    [Fact]
    public Task Hand_edits_can_be_put_back_and_not_taken() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Keep(project);
        var before = File.ReadAllText(EnvPath);
        File.WriteAllText(EnvPath, before.Replace("PORT=8080", "PORT=1234", StringComparison.Ordinal));
        shell.SessionClock.Advance(EnvFileKeeper.Poll);
        Eventually.Holds(() => Settled(shell) && Row(project).State == Strings.ChangedByHand, TimeSpan.FromSeconds(20), "it never said so");

        using (Marked(shell))
        {
            Assert.IsAssignableFrom<IAsyncRelayCommand>(Row(project).Act).Press();
            var edits = Assert.IsType<HandEditsViewModel>(project.Files.Question);
            Assert.True(edits.CanTake);
            Assert.False(edits.Take.CanExecute(null));
            edits.PutBack.Press();
            Assert.Equal(before, File.ReadAllText(EnvPath));
        }
    });

    /// <summary>A question that was open when the vault was marked keeps its answers, which change no file once the vault refuses.</summary>
    [Fact]
    public Task Git_is_told_nothing_for_a_file_the_vault_would_not_have_kept() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        using var repository = new GitFolder().Init();
        _picker.DotEnvFolder = repository.Path_;
        project.ShowPage(ProjectPage.Here);
        project.Files.LinkCommand.Press();
        var asked = Assert.IsType<KeepFileViewModel>(project.Files.Question);
        Assert.True(asked is { OffersIgnore: true, IgnoresFirst: true });

        using (Marked(shell))
        {
            Assert.IsAssignableFrom<IAsyncRelayCommand>(asked.Keep).Press();
            Assert.Same(asked, project.Files.Question);
            Assert.False(File.Exists(repository.File_(".gitignore")));
            Assert.False(File.Exists(repository.File_(".env")));
            Assert.Contains(ReadOnlyMark.Why(ReadOnlyMark.File), Problem(shell), StringComparison.Ordinal);
        }

        Look(shell);
        Assert.IsAssignableFrom<IAsyncRelayCommand>(asked.Keep).Press();
        Assert.True(File.Exists(repository.File_(".gitignore")));
        Assert.True(File.Exists(repository.File_(".env")));

        // The pass after a save asks git, which holds the folder on Windows while it runs.
        Assert.True(RenderedShell.RunUntil(project.Files.UpdateAsync([]), TimeSpan.FromSeconds(20)));
    });

    [Fact]
    public Task A_file_asked_to_go_stays_when_the_vault_refuses() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Keep(project);
        Row(project).Stop.Press();
        var asked = Assert.IsType<StopFileViewModel>(project.Files.Question);

        using (Marked(shell))
        {
            asked.Remove.Press();
            Assert.Same(asked, project.Files.Question);
            Assert.True(File.Exists(EnvPath));
            Assert.True(Row(project).IsUpToDate);
            Assert.Contains(ReadOnlyMark.Why(ReadOnlyMark.File), Problem(shell), StringComparison.Ordinal);
        }
    });

    private RenderedShell Open(out EnvProjectViewModel project)
    {
        var shell = new RenderedShell("keypaste-read-only-project-", vault =>
        {
            ProjectVariables.Set(vault, "shop", "PORT", "8080");
            ProjectVariables.Set(vault, "shop", "API_KEY", "made-up-dev");
            ProjectVariables.Set(vault, "shop", "prod", "API_KEY", "made-up-prod");
        }, secondVault: "Other", picker: _picker, keepsFiles: true);
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        projects.OpenCommand.Press("shop");
        shell.Settle();
        project = projects.OpenProject!;
        return shell;
    }

    private static void Keep(EnvProjectViewModel project)
    {
        project.ShowPage(ProjectPage.Here);
        project.Files.LinkCommand.Press();
        Assert.IsAssignableFrom<IAsyncRelayCommand>(Assert.IsType<KeepFileViewModel>(project.Files.Question).Keep).Press();
        Assert.Equal(Strings.UpToDate, Row(project).State);
    }

    private static ProjectFolderRow Row(EnvProjectViewModel project) => Assert.Single(project.Files.Rows);

    private static string? Problem(RenderedShell shell) => Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).Error;

    private static bool Settled(RenderedShell shell)
    {
        shell.Settle();
        return true;
    }

    private static ReadOnlyMark Marked(RenderedShell shell)
    {
        var mark = ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!);
        Look(shell);
        return mark;
    }

    // The file watch's own poll, which is what notices a mark put on or taken off outside the app.
    private static void Look(RenderedShell shell)
    {
        shell.SessionClock.Advance(VaultFileWatch.Poll);
        shell.Settle();
    }
}
