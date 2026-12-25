using Keypaste.Core.Projects;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>What the screens ask of the kept .env files, the disk aside: the page On this computer and what agents can read.</summary>
[Trait("Level", "UI")]
public sealed class ProjectFilesViewModelTests : IDisposable
{
    private readonly TableFixture _on = new();
    private readonly string _folder;

    public ProjectFilesViewModelTests() => _folder = Path.Combine(_on.Home, "shopfront");

    private ProjectFilesViewModel Files => _on.Project.Files;

    public void Dispose() => _on.Dispose();

    [Fact]
    public async Task One_click_has_the_file_hold_another_environment_and_names_what_it_lacks()
    {
        Keep(EnvFileStop.None);
        Assert.Equal("dev", Holds);

        Files.Rows[0].Choices.Single(choice => choice.Name == "staging").Choose.Execute(null);
        await _on.UndoAsync(() => Holds == "dev");

        await Files.HoldAsync(Files.Folders[0], "staging");
        Assert.Equal("staging", Holds);
        Assert.Contains("STRIPE_WEBHOOK_SECRET", _on.Said[^1].Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_change_made_by_hand_is_settled_before_the_file_changes()
    {
        Keep(EnvFileStop.ChangedByHand);

        await Files.HoldAsync(Files.Folders[0], "staging");

        var asked = Assert.IsType<HandEditsViewModel>(Files.Question);
        Assert.Equal("dev", Holds);
        asked.PutBack.Execute(null);
        Assert.Null(Files.Question);
        Assert.Equal(("staging", EnvFileStop.None), (Holds, Files.Folders[0].Stop));
    }

    [Fact]
    public async Task A_save_says_what_it_did_to_the_file()
    {
        Keep(EnvFileStop.None);
        Assert.True(await _on.Project.SaveAsync("dev", "SESSION_SECRET", "made-up-1"));
        Assert.NotNull(_on.Said[^1].Details);

        Assert.True(await _on.Project.SaveAsync("prod", "SESSION_SECRET", "made-up-2"));
        Assert.Null(_on.Said[^1].Details);

        Keep(EnvFileStop.ChangedByHand);
        Assert.True(await _on.Project.SaveAsync("dev", "SESSION_SECRET", "made-up-3"));
        Assert.Contains(Desktop.Resources.Strings.EnvWaitsForHandEdit, _on.Warned[^1].Details, StringComparison.Ordinal);

        _on.Warned[^1].Action!.Run();
        Assert.IsType<HandEditsViewModel>(Files.Question);
    }

    [Fact]
    public async Task A_save_that_reaches_files_in_several_folders_names_the_folders()
    {
        _on.Files.Set("shopfront", Folder(EnvFileStop.None), new ProjectFolder(Path.Combine(_on.Home, "shopfront-emails"), "dev") { KeepsFile = true });

        Assert.True(await _on.Project.SaveAsync("dev", "SESSION_SECRET", "made-up-1"));

        Assert.Contains("shopfront and shopfront-emails", _on.Said[^1].Details, StringComparison.Ordinal);
    }

    [Fact]
    public void The_pages_tab_says_when_a_folder_needs_the_person_and_nothing_when_all_is_well()
    {
        foreach (var stop in Enum.GetValues<EnvFileStop>())
        {
            Keep(stop);
            var follows = stop is EnvFileStop.None or EnvFileStop.Waiting;
            Assert.Equal(!follows, Files.NeedsYou);
            Assert.Equal(follows ? "On this computer" : "On this computer, needs you", Files.PageLabel);
        }
    }

    [Fact]
    public async Task No_question_about_a_file_closes_while_its_answer_is_written()
    {
        var writing = new TaskCompletionSource();
        _on.Files.Writing = writing.Task;

        Keep(EnvFileStop.None);
        Files.Rows[0].Stop.Execute(null);
        var stop = Assert.IsType<StopFileViewModel>(Files.Question);
        var leaving = stop.Leave.ExecuteAsync(null);
        Assert.False(stop.Cancel.CanExecute(null));
        writing.SetResult();
        await leaving;
        Assert.True(stop.Cancel.CanExecute(null));

        writing = new TaskCompletionSource();
        _on.Files.Writing = writing.Task;
        Files.Rows[0].Act!.Execute(null);
        var keep = Assert.IsType<KeepFileViewModel>(Files.Question);
        var keeping = ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)keep.Keep).ExecuteAsync(null);
        Assert.False(keep.Without.CanExecute(null));
        writing.SetResult();
        await keeping;

        writing = new TaskCompletionSource();
        Keep(EnvFileStop.ChangedByHand);
        await Files.HoldAsync(Files.Folders[0], "staging");
        _on.Files.Writing = writing.Task;
        var edits = Assert.IsType<HandEditsViewModel>(Files.Question);
        var taking = ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)edits.Take).ExecuteAsync(null);
        Assert.False(edits.Cancel.CanExecute(null));
        writing.SetResult();
        await taking;
    }

    [Fact]
    public void Each_thing_that_stops_a_file_is_said_with_what_settles_it()
    {
        foreach (var stop in Enum.GetValues<EnvFileStop>())
        {
            Keep(stop);
            var row = Assert.Single(Files.Rows);
            Assert.Equal(stop is not (EnvFileStop.None or EnvFileStop.Waiting), row.NeedsYou);
            Assert.True(!row.NeedsYou || row.HasAction || row.OffersChoices, $"{stop} has nothing that settles it");
            Assert.Equal(stop == EnvFileStop.None, row.IsUpToDate);
            Assert.False(string.IsNullOrWhiteSpace(row.State));
        }
    }

    [Fact]
    public async Task A_restored_vaults_file_asks_which_environment_and_an_unknown_one_whether_to_go_on()
    {
        var file = new KeptEnvState(_folder, ".env", "shopfront", "dev", KeptEnvStatus.NotConfirmed);
        _on.Files.Set("shopfront", Folder(EnvFileStop.NotConfirmed) with { File = file with { Doubt = KeptEnvDoubt.OtherStage, FileStage = "prod" } });
        Files.Rows[0].Act!.Execute(null);
        var asked = Assert.IsType<AskAboutFileViewModel>(Files.Question);
        Assert.Equal(["Use dev", "Use prod"], asked.Answers.Select(answer => answer.Words));
        await asked.Answers[1].Give.PressAsync();
        Assert.Equal("prod", Holds);

        _on.Files.Set("shopfront", Folder(EnvFileStop.NotConfirmed) with { File = file with { Doubt = KeptEnvDoubt.NoRecord } });
        Files.Rows[0].Act!.Execute(null);
        await Assert.IsType<AskAboutFileViewModel>(Files.Question).Answers.Single(answer => answer.Words == Desktop.Resources.Strings.StopUpdatingIt).Give.PressAsync();
        Assert.False(Assert.Single(Files.Folders).KeepsFile);
    }

    [Fact]
    public void Stopping_asks_what_becomes_of_the_file()
    {
        Keep(EnvFileStop.None);

        Files.Rows[0].Stop.Execute(null);

        Assert.IsType<StopFileViewModel>(Files.Question);
        Assert.True(Files.Folders[0].KeepsFile);
    }

    [Fact]
    public async Task Unlinking_a_folder_takes_it_off_the_page_until_undo()
    {
        _on.Files.Set("shopfront", new ProjectFolder(_folder, "dev"));
        _on.Project.ShowPage(ProjectPage.Here);
        var row = Assert.Single(Files.Rows);

        await row.Unlink.PressAsync();

        Assert.Empty(Files.Rows);
        await _on.UndoAsync(() => Files.Rows.Count == 1);
        Assert.False(Assert.Single(Files.Folders).KeepsFile);
    }

    [Fact]
    public async Task Unlinking_a_folder_that_keeps_a_file_asks_what_becomes_of_the_file_first()
    {
        Keep(EnvFileStop.None);
        _on.Project.ShowPage(ProjectPage.Here);

        await Files.Rows[0].Unlink.PressAsync();
        Assert.True(Assert.Single(Files.Folders).KeepsFile);
        var asked = Assert.IsType<StopFileViewModel>(Files.Question);
        await asked.Leave.PressAsync();

        Assert.Empty(Files.Folders);
    }

    [Fact]
    public async Task A_folder_turned_off_says_so_and_offers_to_keep_its_file_again()
    {
        Keep(EnvFileStop.None);
        Files.Rows[0].Stop.Execute(null);
        await Assert.IsType<StopFileViewModel>(Files.Question).Leave.PressAsync();

        var row = Assert.Single(Files.Rows);
        Assert.Equal((Desktop.Resources.Strings.EnvIsntKept, Desktop.Resources.Strings.KeepItUpToDate), (row.State, row.ActionWords));
        Assert.False(row.OffersChoices);

        row.Act!.Execute(null);
        Assert.IsType<KeepFileViewModel>(Files.Question).Keep.Execute(null);
        Assert.True(Assert.Single(Files.Folders).KeepsFile);
    }

    [Fact]
    public void Agents_are_shown_with_what_each_environment_gives_them()
    {
        _on.Project.ShowPage(ProjectPage.Agents);

        Assert.True(_on.Project.ShowsAgents);
        Assert.Equal(["dev", "staging", "prod"], _on.Project.Agents.Environments);
        Assert.NotEmpty(_on.Project.Agents.Rows);
    }

    private string Holds => Files.Rows[0].Environment;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_that_came_back_says_so_in_its_line(bool wasKept)
    {
        var folder = new ProjectFolder(_folder, "dev") { IsBack = true, Copies = wasKept ? [] : [Path.Combine(_folder, ".env.keypaste-0011")] };
        _on.Files.Set("shopfront", !wasKept ? folder : folder with { KeepsFile = true, Stop = EnvFileStop.NotKept, File = new KeptEnvState(_folder, ".env", "shopfront", "dev", KeptEnvStatus.NotKept) });

        var notes = Assert.Single(Files.Rows).Notes;

        Assert.Equal(Desktop.Resources.Strings.EnvIsStillThere, notes[0].Text);
        Assert.Equal(!wasKept, notes.Any(note => note.Text.Contains(".env.keypaste-0011", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(true, false, "That couldn’t be done: it could not be removed. .env is still there.")]
    [InlineData(true, true, "That couldn’t be done: it could not be removed. .env is still there. Stopped updating .env.")]
    public void A_removal_that_failed_says_how_the_file_was_left(bool isStillThere, bool stopped, string said) =>
        Assert.Equal(said, KeptProjectFiles.Said(new KeptEnvResult(false, KeptEnvFiles.Words(KeptEnvDiskProblem.NotRemoved), null) { IsStillThere = isStillThere, StoppedUpdating = stopped }));

    private ProjectFolder Folder(EnvFileStop stop) => new(_folder, "dev") { KeepsFile = true, Stop = stop };

    private void Keep(EnvFileStop stop) => _on.Files.Set("shopfront", Folder(stop));
}
