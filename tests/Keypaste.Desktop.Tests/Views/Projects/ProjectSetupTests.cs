using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

[Trait("Level", "UI")]
public sealed class ProjectSetupTests
{
    private static Task OnBlank(Action<MainWindow, ShellViewModel, FakeClipboard, string> inspect) => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        }

        var folder = Directory.CreateDirectory(Path.Combine(fixture.Home, "repository")).FullName;
        var picker = new FakeVaultFilePicker { DotEnvFolder = folder };
        var clipboard = new FakeClipboard();
        using var shell = new ShellViewModel(session, fixture.Home, null, clipboard: clipboard, clock: clock, picker: picker);
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
        window.Show();
        shell.NewProjectCommand.Execute(null);
        WindowInput.Drain();
        WindowInput.Type(window, "billing-api");
        WindowInput.Tap(window, window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "StartBlank"));
        inspect(window, shell, clipboard, folder);
        window.Close();
    });

    [Fact]
    public Task A_dotenv_dropped_onto_a_pending_Blank_project_enters_its_existing_review() => OnBlank((window, shell, _, folder) =>
    {
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Content);
        var project = Assert.IsType<EnvProjectViewModel>(screen.OpenProject);
        project.Setup.ChooseCommand.Press();
        WindowInput.Drain();
        Assert.True(project.Setup.IsPending, screen.Error);
        var source = Directory.CreateDirectory(Path.Combine(folder, "source")).FullName;
        var file = Path.Combine(source, ".env");
        File.WriteAllText(file, "PORT=8080\n");
        var area = window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ContentArea");
        var at = WindowDrag.Centre(window, area);

        WindowDrag.Over(window, at, WindowDrag.Files(file));
        WindowDrag.Drop(window, at, WindowDrag.Files(file));

        Assert.False(shell.HasDiscardPrompt);
        Assert.Same(project, screen.OpenProject);
        Assert.True(project.Folder.IsReviewingMove, screen.Error);
        var caption = window.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == Strings.ConvertCaption);
        Assert.True(caption.IsEffectivelyVisible);
        Assert.Contains(Strings.MoveWritesReferences, project.Folder.MoveNotes);
        Assert.Contains(UseText.ImportLinksFolder(project.Setup.Link!.Shown, false), project.Folder.MoveNotes);
        Assert.Contains(UseText.ConversionLinksFolder(ProjectFolderViewModel.ShownPath(PathIdentity.Canonical(source)), true), project.Folder.MoveNotes);
        project.Folder.CancelMoveCommand.Press();
        Assert.True(project.Setup.IsPending);
        Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));

        File.WriteAllText(Path.Combine(source, EnvReferenceFile.FileName), "OTHER=kp://other/dev/OTHER\n");
        project.Folder.ReviewFile(file);
        WindowInput.Drain();
        Assert.True(project.Folder.ImportKeepCommand.CanExecute(null));
        Assert.False(project.Folder.ConfirmMoveCommand.CanExecute(null));
        Assert.False(caption.IsEffectivelyVisible);
        Assert.DoesNotContain(Strings.MoveKeepsReferences, project.Folder.MoveNotes);
        Assert.Contains(UseText.ImportLinksFolder(project.Setup.Link!.Shown, false), project.Folder.MoveNotes);
        project.Folder.CancelMoveCommand.Press();

        project.Folder.ReviewFile(Path.Combine(source, ".env.missing"));
        WindowInput.Drain();
        Assert.True(project.Folder.HasMoveRefusal);
        Assert.False(project.Folder.ImportKeepCommand.CanExecute(null));
        Assert.False(project.Folder.ConfirmMoveCommand.CanExecute(null));
        Assert.False(caption.IsEffectivelyVisible);
        Assert.Empty(project.Folder.MoveNotes);
        project.Folder.CancelMoveCommand.Press();

        var stale = Assert.IsType<FileDrop>(shell.OfferFile(file));
        Assert.Same(project.Setup.Pending, stale.Draft);
        project.Setup.CancelCommand.Press();
        project.Setup.ChooseCommand.Press();
        Assert.NotSame(stale.Draft, project.Setup.Pending);
        stale.Take();
        Assert.False(project.Folder.IsReviewingMove);
        project.Paste.NewName = "PORT";
        Assert.IsType<FileDrop>(shell.OfferFile(file)).Take();
        Assert.True(shell.HasDiscardPrompt);
        Assert.Equal("PORT", project.Paste.NewName);
        Assert.True(project.Setup.IsPending);
        Assert.False(project.Folder.IsReviewingMove);
    });

    [Fact]
    public Task Review_requires_a_stage_name_and_uses_the_file_chosen_in_the_window() => OnBlank((window, shell, _, folder) =>
    {
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Content);
        var review = screen.OpenProject!.Folder;
        var first = Path.Combine(folder, ".env");
        var selected = Path.Combine(folder, ".env.local");
        var staging = Path.Combine(folder, ".env.staging");
        File.WriteAllText(first, "ORIGINAL_PORT=8000\n");
        File.WriteAllText(selected, "SELECTED_PORT=8001\n");
        File.WriteAllText(staging, "STAGING_PORT=8002\n");
        review.ReviewFolder(folder, [first, selected, staging]);
        WindowInput.Drain();
        var file = Named<ComboBox>("ReviewFile");
        var stage = Named<ComboBox>("ReviewStage");
        file.SelectedItem = null;
        WindowInput.Drain();
        Assert.Null(review.ReviewFileName);
        AssertNoPlan(Strings.ChooseReviewFile);
        file.SelectedItem = ".env.staging";
        WindowInput.Drain();
        Assert.Equal("staging", stage.SelectedItem);
        Assert.Equal("STAGING_PORT", Assert.Single(review.MoveRows).Key);
        stage.SelectedItem = null;
        WindowInput.Drain();
        Assert.Null(review.ReviewStage);
        AssertNoPlan(Strings.ChooseReviewStage);
        stage.SelectedItem = "dev";
        WindowInput.Drain();
        Assert.Equal("dev", review.ReviewStage);
        file.SelectedItem = ".env.local";
        WindowInput.Drain();
        Assert.Equal("dev", stage.SelectedItem);
        Assert.Equal("SELECTED_PORT", Assert.Single(review.MoveRows).Key);
        stage.SelectedItem = Strings.NewStageLabel;
        WindowInput.Drain();
        Assert.Equal(Strings.NewStageLabel, stage.SelectedItem);
        var input = Named<TextBox>("NewReviewStage");
        var error = Named<TextBlock>("NewReviewStageProblem");
        var keep = Named<Button>("ImportKeep");
        var convert = Named<Button>("ConfirmMove");
        Assert.False(error.IsEffectivelyVisible);
        Assert.Equal(Strings.ItsFirstVariableSavesIt, AutomationProperties.GetHelpText(input));
        Assert.False(keep.IsEffectivelyEnabled);
        Assert.False(convert.IsEffectivelyEnabled);

        WindowInput.Click(window, input);
        WindowInput.Type(window, "qa");
        Assert.False(error.IsEffectivelyVisible);
        Assert.True(keep.IsEffectivelyEnabled);
        Assert.True(convert.IsEffectivelyEnabled);
        WindowInput.Backspace(window, 2);
        Assert.False(keep.IsEffectivelyEnabled);
        Assert.False(convert.IsEffectivelyEnabled);
        WindowInput.Enter(window);
        Assert.True(review.IsReviewingMove);
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(selected));
        Assert.True(File.Exists(staging));
        Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));

        void AssertNoPlan(string message)
        {
            Assert.Equal(message, review.MoveRefusal);
            Assert.Empty(review.MoveRows);
            Assert.False(Named<Button>("ImportKeep").IsEffectivelyEnabled);
            Assert.False(Named<Button>("ConfirmMove").IsEffectivelyEnabled);
            WindowInput.Enter(window);
            Assert.True(review.IsReviewingMove);
        }

        T Named<T>(string name)
            where T : Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    });

    [Theory]
    [InlineData("ImportKeep")]
    [InlineData("ConfirmMove")]
    [InlineData("Return")]
    public Task An_invalid_visible_stage_cannot_write_to_prod(string action) => OnBlank((window, shell, _, folder) =>
    {
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Content);
        var project = screen.OpenProject!;
        var review = project.Folder;
        var first = Path.Combine(folder, ".env");
        File.WriteAllText(first, "RPM=8000\n");
        review.ReviewFile(first);
        WindowInput.Drain();
        Named<ComboBox>("ReviewStage").SelectedItem = Strings.NewStageLabel;
        WindowInput.Drain();
        var text = Named<TextBox>("NewReviewStage");
        WindowInput.Click(window, text);
        WindowInput.Type(window, "prod");
        Assert.Equal("prod", review.NewReviewStage);
        var button = Named<Button>(action == "Return" ? "ConfirmMove" : action);
        Assert.True(button.IsEffectivelyEnabled);
        WindowInput.Type(window, "!");
        WindowInput.Drain();
        Assert.Equal("prod!", text.Text);
        Assert.Equal(text.Text, review.NewReviewStage);
        Assert.True(review.HasNewReviewStageProblem);
        Assert.Equal(review.NewReviewStageProblem, AutomationProperties.GetHelpText(text));
        Assert.False(Named<Button>("ImportKeep").IsEffectivelyEnabled);
        Assert.False(Named<Button>("ConfirmMove").IsEffectivelyEnabled);
        Submit();

        Assert.True(review.IsReviewingMove);
        Assert.DoesNotContain(project.Columns, column => column.Name == "prod");
        Assert.Equal("RPM=8000\n", File.ReadAllText(first));
        Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
        WindowInput.Click(window, text);
        text.CaretIndex = text.Text!.Length;
        WindowInput.Backspace(window, 1);
        Assert.Equal("prod", text.Text);
        Assert.False(review.HasNewReviewStageProblem);
        Assert.True(Named<Button>("ImportKeep").IsEffectivelyEnabled);
        Assert.True(Named<Button>("ConfirmMove").IsEffectivelyEnabled);
        Submit();

        Assert.Null(screen.Error);
        Assert.Contains(EnvResolution.List(shell.Anchor.Unlocked!, project.Name, "prod").Variables, variable => variable.Key == "RPM");
        Assert.Equal(action == "ImportKeep", File.Exists(first));
        Assert.Equal(action != "ImportKeep", File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
        Assert.False(review.IsReviewingMove);
        Assert.Null(review.ReviewFileName);
        Assert.Empty(review.ReviewFiles);

        void Submit()
        {
            if (action == "Return")
            {
                button.Focus(NavigationMethod.Tab);
                WindowInput.Enter(window);
            }
            else
            {
                WindowInput.Reveal(window, button);
                WindowInput.Tap(window, button);
            }
        }

        T Named<T>(string name)
            where T : Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    });

    [Fact]
    public Task A_stage_edit_preserves_the_caret_and_only_the_visible_stage_controls_the_import() => OnBlank((window, shell, _, folder) =>
    {
        var review = Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject!.Folder;
        var first = Path.Combine(folder, ".env");
        var next = Path.Combine(folder, ".env.qa");
        File.WriteAllText(first, "PORT=8000\n");
        File.WriteAllText(next, "QA_PORT=8001\n");
        review.ReviewFolder(folder, [first, next]);
        WindowInput.Drain();
        var stages = Named<ComboBox>("ReviewStage");
        var field = Named<TextBox>("NewReviewStage");
        var keep = Named<Button>("ImportKeep");
        var convert = Named<Button>("ConfirmMove");
        stages.SelectedItem = Strings.NewStageLabel;
        WindowInput.Drain();
        Assert.Equal(typeof(TextBox), field.StyleKey);
        Assert.Equal(stages.FindAncestorOfType<BoxedTable>()!.Bounds.Width, field.Bounds.Width);
        WindowInput.Click(window, field);
        WindowInput.Type(window, "EU");
        Assert.Equal("eu", field.Text);
        field.CaretIndex = 0;
        window.KeyTextInput("LIVE_");
        WindowInput.Drain();
        Assert.Equal("live-eu", field.Text);
        Assert.Equal(5, field.CaretIndex);
        field.SelectionStart = 0;
        field.SelectionEnd = 4;
        window.KeyTextInput("LIVE");
        WindowInput.Drain();
        Assert.Equal("live-eu", field.Text);
        Assert.Equal(4, field.CaretIndex);
        Assert.Equal(field.Text, review.NewReviewStage);

        foreach (var invalid in new[] { "prod!", "-live-eu", "LIVE_EU!", new string('a', EnvProfileNames.MaximumLength + 1) })
        {
            field.SelectAll();
            Assert.True(new AvaloniaClipboard(window).TrySetPlainAsync(invalid).Finish());
            field.Paste();
            WindowInput.Drain();
            Assert.Equal(invalid, field.Text);
            Assert.Equal(field.Text, review.NewReviewStage);
            Assert.True(review.HasNewReviewStageProblem);
            Assert.False(keep.IsEffectivelyEnabled);
            Assert.False(convert.IsEffectivelyEnabled);
            WindowInput.Enter(window);
            Assert.True(review.IsReviewingMove);
            Assert.Equal("PORT=8000\n", File.ReadAllText(first));
            Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
        }

        stages.SelectedItem = "dev";
        WindowInput.Drain();
        Assert.False(field.IsEffectivelyVisible);
        Assert.False(review.HasNewReviewStageProblem);
        Assert.Equal("PORT", Assert.Single(review.MoveRows).Key);
        Assert.True(keep.IsEffectivelyEnabled);
        Named<ComboBox>("ReviewFile").SelectedItem = ".env.qa";
        WindowInput.Drain();
        Assert.Equal("qa", stages.SelectedItem);
        Assert.Equal("QA_PORT", Assert.Single(review.MoveRows).Key);
        stages.SelectedItem = Strings.NewStageLabel;
        WindowInput.Drain();
        Assert.Equal(field.Text, review.NewReviewStage);
        Assert.True(review.HasNewReviewStageProblem);
        Assert.False(convert.IsEffectivelyEnabled);
        review.CancelMoveCommand.Press();
        WindowInput.Drain();
        Assert.True(string.IsNullOrEmpty(field.Text));
        Assert.False(review.HasNewReviewStageProblem);
        Assert.False(review.IsReviewingMove);

        T Named<T>(string name)
            where T : Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    });

    [Theory]
    [InlineData("prod", "PROD", "prod", "ConfirmMove", false)]
    [InlineData("prod", "PROD", "prod", "ImportKeep", false)]
    [InlineData("prod", "PROD", "prod", "Return", false)]
    [InlineData("live-eu", "LIVE_EU", "live-eu", "Return", false)]
    [InlineData("live-eu", "live eu", "live-eu", "ImportKeep", false)]
    [InlineData("prod", "LIVE_EU", "live-eu", "Return", false)]
    [InlineData("prod", "PROD", "prod", "ImportKeep", true)]
    [InlineData("prod", "LIVE_EU", "live-eu", "ConfirmMove", true)]
    [InlineData("live-eu", "live eu", "live-eu", "Return", true)]
    public Task Replacing_a_stage_shows_the_actual_import_destination_before_submission(
        string start, string replacement, string destination, string action, bool paste) => OnBlank((window, shell, _, folder) =>
    {
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Content);
        var project = screen.OpenProject!;
        var review = project.Folder;
        var source = Path.Combine(folder, ".env");
        File.WriteAllText(source, "PORT=8000\n");
        review.ReviewFile(source);
        WindowInput.Drain();
        Named<ComboBox>("ReviewStage").SelectedItem = Strings.NewStageLabel;
        WindowInput.Drain();
        var field = Named<TextBox>("NewReviewStage");
        WindowInput.Click(window, field);
        WindowInput.Type(window, start);
        Assert.Equal(start, field.Text);
        field.SelectAll();
        if (paste)
        {
            Assert.True(new AvaloniaClipboard(window).TrySetPlainAsync(replacement).Finish());
            field.Paste();
        }
        else
        {
            window.KeyTextInput(replacement);
        }

        WindowInput.Drain();
        Assert.Equal(destination, field.Text);
        Assert.Equal(field.Text, review.NewReviewStage);
        Assert.Equal(destination.Length, field.CaretIndex);
        Assert.False(review.HasNewReviewStageProblem);
        Assert.True(Named<Button>("ImportKeep").IsEffectivelyEnabled);
        Assert.True(Named<Button>("ConfirmMove").IsEffectivelyEnabled);
        if (action == "Return")
        {
            // Converting deletes the file, so Return in the field does nothing and on the button converts.
            WindowInput.Enter(window);
            Assert.True(review.IsReviewingMove);
            Assert.True(File.Exists(source));
            Assert.True(Named<Button>("ConfirmMove").Focus(NavigationMethod.Tab));
            WindowInput.Enter(window);
        }
        else
        {
            var button = Named<Button>(action);
            WindowInput.Reveal(window, button);
            WindowInput.Tap(window, button);
        }

        Assert.Null(screen.Error);
        Assert.False(review.IsReviewingMove);
        Assert.Contains(EnvResolution.List(shell.Anchor.Unlocked!, project.Name, destination).Variables, variable => variable.Key == "PORT");
        Assert.Equal(action == "ImportKeep", File.Exists(source));
        Assert.Equal(action != "ImportKeep", File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));

        T Named<T>(string name)
            where T : Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    });

    [Fact]
    public Task Creating_a_stage_keeps_the_newer_file_and_stage_selected_in_the_window() => OnBlank((window, shell, _, folder) =>
    {
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Content);
        var review = screen.OpenProject!.Folder;
        var first = Path.Combine(folder, ".env.qa");
        var next = Path.Combine(folder, ".env.staging");
        File.WriteAllText(first, "QA_PORT=8000\n");
        File.WriteAllText(next, "STAGING_PORT=8001\n");
        review.ReviewFolder(folder, [first, next]);
        WindowInput.Drain();
        var file = Named<ComboBox>("ReviewFile");
        var stage = Named<ComboBox>("ReviewStage");
        Assert.Equal("qa", stage.SelectedItem);
        shell.Anchor.WritingChanged += SelectNext;
        var convert = Named<Button>("ConfirmMove");
        WindowInput.Reveal(window, convert);
        WindowInput.Tap(window, convert);

        Assert.Null(screen.Error);
        Assert.False(File.Exists(first));
        Assert.True(File.Exists(next));
        Assert.True(review.IsReviewingMove);
        Assert.Equal(".env.staging", file.SelectedItem);
        Assert.Equal("staging", stage.SelectedItem);
        Assert.Equal("STAGING_PORT", Assert.Single(review.MoveRows).Key);
        Assert.True(Named<Button>("ImportKeep").IsEffectivelyEnabled);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), block => block.IsEffectivelyVisible && block.Text == UseText.ImportedIntoStage(".env.qa", "qa"));

        void SelectNext(object? sender, EventArgs args)
        {
            if (!shell.Anchor.IsWriting)
            {
                shell.Anchor.WritingChanged -= SelectNext;
                file.SelectedItem = ".env.staging";
            }
        }

        T Named<T>(string name)
            where T : Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    });

    [Fact]
    public Task A_failed_hidden_folder_choice_reopens_the_button_and_leaves_the_choice_to_the_person() => OnBlank((window, shell, _, folder) =>
    {
        var projects = Assert.IsType<EnvSetsViewModel>(shell.Content);
        var choose = Named<Button>("ChooseProjectFolder");
        WindowInput.Tap(window, choose);
        WindowInput.Tap(window, Named<Button>("HideProjectSetup"));
        Directory.Move(folder, folder + "-old");
        WindowInput.Tap(window, Named<Button>("EmptyAddVariable"));
        WindowInput.Type(window, "PORT");
        WindowInput.Tap(window, Named<SecretEditor>("NewVariableValue"));
        WindowInput.Type(window, "8080");
        WindowInput.Enter(window);

        Assert.Equal(Strings.FolderLinkChanged, projects.Error);
        Assert.Empty(projects.OpenProject!.Seal.AllowedFolders);
        Assert.True(choose.IsEffectivelyVisible);
        Assert.True(choose.IsEffectivelyEnabled);
        Assert.False(File.Exists(Path.Combine(folder + "-old", EnvReferenceFile.FileName)));
        Directory.CreateDirectory(folder);
        WindowInput.Tap(window, choose);
        Assert.Null(projects.Error);
        Assert.True(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
        Assert.False(Assert.Single(projects.OpenProject.Seal.AllowedFolders).AutomaticLoading);

        T Named<T>(string name)
            where T : Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    });

    [Fact]
    public Task Blank_reaches_the_setup_box_and_the_same_folder_switch_after_hiding_and_saving() => OnBlank((window, shell, clipboard, folder) =>
    {
        var projects = Assert.IsType<EnvSetsViewModel>(shell.Content);
        var setup = Named<StackPanel>("ProjectSetup");
        Assert.True(setup.IsEffectivelyVisible);
        var table = Assert.Single(setup.Children.OfType<BoxedTable>());
        var steps = Assert.IsType<StackPanel>(table.Content);
        Assert.Equal([44d, 44d, 44d], steps.Children.Select(row => row.Bounds.Height));
        Assert.Equal(132, table.Bounds.Height);
        var heading = Assert.IsType<Grid>(setup.Children[0]);
        Assert.Equal(16, Assert.Single(heading.Children.OfType<TextBlock>()).Bounds.Height);
        Assert.Equal(22, table.Bounds.Top);
        var hide = Named<Button>("HideProjectSetup");
        Assert.Equal(20, hide.Bounds.Height);
        Assert.True(hide.Bounds.Top >= 0 && hide.Bounds.Bottom <= heading.Bounds.Height);
        Assert.Equal(11.5, hide.FontSize);
        var numbers = steps.GetVisualDescendants().OfType<Border>().Where(border => border.Classes.Contains("step-number")).ToArray();
        Assert.Equal([11d, 11d, 11d], numbers.Select(number => Assert.IsType<TextBlock>(number.Child).FontSize));
        Assert.Equal("dev", Named<TextBlock>("StageTitle").Text);
        Assert.Equal("billing-api", Named<TextBlock>("StageSubtitle").Text);
        var stages = Named<ListBox>("StageRows");
        Assert.Equal("dev, default", stages.SelectedItem!.ToString());
        var selected = Assert.IsType<ListBoxItem>(stages.ContainerFromItem(stages.SelectedItem));
        Assert.Equal("dev, default", ControlAutomationPeer.CreatePeerForElement(selected).GetName());
        var state = Assert.Single(stages.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == Strings.DefaultWord && block.IsEffectivelyVisible);
        Assert.Equal("dev, default", AutomationProperties.GetName(state.GetVisualParent()!));
        Assert.Equal(0, RowHairlines());
        Assert.True(Named<Button>("AddStage").IsEffectivelyEnabled);
        Assert.False(Named<Button>("CopyAsDotEnv").IsEffectivelyVisible);
        Assert.Equal("keypaste run -- npm run dev", Named<TextBlock>("ProjectRunExample").Text);
        var toggle = Named<ToggleSwitch>("SetupAutomaticLoading");
        Assert.False(toggle.IsEffectivelyEnabled);
        Assert.False(toggle.IsChecked);
        Assert.Equal(Strings.LoadAutomatically, AutomationProperties.GetName(toggle));
        WindowInput.Tap(window, Named<Button>("CopyProjectExample"));
        Assert.Equal("keypaste run -- npm run dev", clipboard.Content);

        WindowInput.Tap(window, Named<Button>("ChooseProjectFolder"));
        Assert.True(toggle.IsEffectivelyEnabled, projects.Error);
        Assert.False(toggle.IsChecked);
        WindowInput.Tap(window, toggle);
        Assert.True(toggle.IsChecked);
        Assert.True(Named<Button>("CancelProjectFolder").IsEffectivelyVisible);
        WindowInput.Tap(window, Named<Button>("HideProjectSetup"));
        Assert.False(Named<StackPanel>("ProjectSetup").IsEffectivelyVisible);
        Assert.True(Named<Button>("CancelProjectFolder").IsEffectivelyVisible);
        Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));

        WindowInput.Tap(window, Named<Button>("EmptyAddVariable"));
        Assert.True(Named<TextBox>("NewVariableName").IsFocused);
        WindowInput.Type(window, "PORT");
        WindowInput.Tap(window, Named<SecretEditor>("NewVariableValue"));
        WindowInput.Type(window, "8080");
        WindowInput.Enter(window);
        Assert.Null(projects.Error);
        Assert.True(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
        DrawnFrame.AssertDrawn(window);
        Assert.Same(projects, shell.Content);
        Assert.Equal("dev", projects.OpenProject!.SelectedStageRow?.ToString());
        Assert.Same(projects.OpenProject.SelectedStageRow, stages.SelectedItem);
        Assert.Equal(1, RowHairlines());
        Assert.False(Named<Button>("CancelProjectFolder").IsEffectivelyVisible);
        var rows = Named<StackPanel>("AllowedFolders");
        var linked = Assert.Single(rows.GetVisualDescendants().OfType<ToggleSwitch>());
        Assert.True(linked.IsEffectivelyVisible);
        Assert.True(linked.IsChecked);
        Assert.Contains("repository", AutomationProperties.GetName(linked), StringComparison.Ordinal);
        WindowInput.Tap(window, linked);
        Assert.False(linked.IsChecked);
        Assert.False(Assert.Single(projects.OpenProject!.Seal.AllowedFolders).AutomaticLoading);

        WindowInput.Tap(window, Named<Button>("AddStage"));
        projects.OpenProject.NewProfile = "qa";
        projects.OpenProject.ConfirmAddProfileCommand.Press();
        WindowInput.Drain();
        Assert.Equal("qa", Assert.IsType<EnvProfileColumn>(stages.SelectedItem).Name);
        var dev = stages.Items.OfType<EnvProfileColumn>().Single(row => row.Name == "dev");
        WindowInput.Tap(window, Assert.IsType<ListBoxItem>(stages.ContainerFromItem(dev)));
        Assert.Equal("dev", projects.OpenProject.SelectedProfile);
        Assert.Same(projects.OpenProject.SelectedStageRow, stages.SelectedItem);

        int RowHairlines() => Named<Border>("VariablesCard").GetVisualDescendants().OfType<Border>().Count(border => border.Name == "Rule" && border.IsEffectivelyVisible);

        T Named<T>(string name)
            where T : Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    });
}
