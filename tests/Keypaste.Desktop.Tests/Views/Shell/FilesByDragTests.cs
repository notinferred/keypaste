using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// A file dropped on the window goes where a picker's would, and is drawn as accepted only when it is. The drags are the headless platform's, hit-tested through the window as a real one is;
/// the platforms' own drag sources are not reachable from here.
/// </summary>
[Trait("Level", "Process")]
public sealed class FilesByDragTests
{
    private const string _bitwardenExport = """{"encrypted":false,"folders":[],"items":[{"type":1,"name":"from bitwarden","login":{"username":"me","password":"p"}}]}""";

    private static RenderedShell Shell(string name, double width = 1100)
    {
        var shell = new RenderedShell(name, vault =>
        {
            vault.CreateGroup(string.Empty, "servers", out _);
            vault.AddEntry(new VaultEntry { Title = "db", Username = "root", Password = "SENTINEL-DB" });
            vault.Relocate(new EntryName(string.Empty, "db"), new EntryName("servers", "db"), out _);
        });
        shell.Window.Width = width;
        shell.Frame();
        return shell;
    }

    private static string FileIn(string directory, string name, string content)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static DropCue Cue(TopLevel window) => window.GetVisualDescendants().OfType<DropCue>().First();

    // The caption the cue draws: a whole window's by the pointer, any other's in its toast.
    private static string Caption(DropCue cue) =>
        cue.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible).Text!;

    private static (UnlockViewModel Model, Window Window, TempVault Vault, AppVaultSession Session) Unlock(bool remembered = true)
    {
        var fixture = new TempVault();

        if (remembered)
        {
            fixture.RememberSelf();
        }

        var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = new MainWindow { Width = 900, Height = 700 };
        window.FindControl<ContentControl>("Root")!.Content = new UnlockView { DataContext = model };
        window.Show();
        WindowInput.Drain();
        return (model, window, fixture, session);
    }

    private static UnlockViewModel Creating((UnlockViewModel Model, Window Window, TempVault Vault, AppVaultSession Session) screen)
    {
        var creating = new UnlockViewModel(screen.Session, screen.Vault.Home, new FakeVaultFilePicker(), () => { });
        creating.BeginCreate(Path.Combine(screen.Vault.Home, "new.kdbx"));
        Assert.True(creating.IsCreating);
        return creating;
    }

    private static string AnotherVault(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        using var vault = ClaimedVault.Create(path, "another password");
        vault.Save();
        return path;
    }

    private static void BackupBeside(string vaultPath)
    {
        var kept = Directory.CreateDirectory(VaultBackups.DirectoryFor(vaultPath)).FullName;
        var backup = Path.Combine(kept, $"{Path.GetFileNameWithoutExtension(vaultPath)}.20260101T000000Z.kdbx");
        using var vault = ClaimedVault.Create(backup, "another password");
        vault.Save();
    }

    // The file is read off the UI thread, whose work a headless window does only when told.
    private static void Until(Func<bool> holds) => Eventually.Holds(
        () =>
        {
            WindowInput.Drain();
            return holds();
        },
        TimeSpan.FromSeconds(30),
        "the dropped .env was not read");

    private static void Finish((UnlockViewModel Model, Window Window, TempVault Vault, AppVaultSession Session) screen)
    {
        screen.Window.Hide();
        screen.Model.Dispose();
        screen.Session.Dispose();
        screen.Vault.Dispose();
    }

    [Fact]
    public Task A_vault_lights_the_unlock_screen_and_is_selected_with_the_password_typed_for_another_gone() => HeadlessSession.On(() =>
    {
        var screen = Unlock();
        var other = AnotherVault(screen.Vault.Home, "other.kdbx");
        var at = WindowDrag.Centre(screen.Window, screen.Window.GetVisualDescendants().OfType<UnlockView>().Single());
        screen.Model.Type('x');

        WindowDrag.Over(screen.Window, at, WindowDrag.Files(other));
        Assert.True(Cue(screen.Window).IsVisible);
        Assert.Equal("Open other.kdbx", Caption(Cue(screen.Window)));

        // Over a whole window, the caption stands by the pointer, 12 right of it and under it (A01).
        var byPointer = Cue(screen.Window).GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "PointerCaption");
        var stands = byPointer.TranslatePoint(default, screen.Window)!.Value;
        Assert.Equal((at.X + 12, at.Y + 12), (Math.Round(stands.X), Math.Round(stands.Y)));

        WindowDrag.Drop(screen.Window, at, WindowDrag.Files(other));
        Assert.False(Cue(screen.Window).IsVisible);
        Assert.Equal(other, screen.Model.SelectedPath);
        Assert.Equal(0, screen.Model.MaskedLength);
        // The column names the dropped vault, and the one it replaced stays in Open another vault….
        Assert.Equal("other", screen.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "UnlockHeading").Text);
        Assert.Equal(other, screen.Model.SelectedRecent?.Path);
        Assert.Contains(screen.Model.OtherVaults, vault => vault.Path == screen.Vault.Path_);
        Assert.False(screen.Session.IsUnlocked);
        Finish(screen);
    });

    [Fact]
    public Task Anything_else_is_not_lit_on_the_unlock_screen_and_selects_nothing() => HeadlessSession.On(() =>
    {
        var screen = Unlock();
        var selected = screen.Model.SelectedPath;
        var notes = FileIn(screen.Vault.Home, "notes.txt", "hello");
        var at = WindowDrag.Centre(screen.Window, screen.Window.GetVisualDescendants().OfType<UnlockView>().Single());

        WindowDrag.Over(screen.Window, at, WindowDrag.Files(notes));
        Assert.False(Cue(screen.Window).IsVisible);

        WindowDrag.Over(screen.Window, at, WindowDrag.Files(notes, notes));
        Assert.False(Cue(screen.Window).IsVisible);

        WindowDrag.Drop(screen.Window, at, WindowDrag.Files(notes));
        Assert.Equal(selected, screen.Model.SelectedPath);
        Finish(screen);
    });

    [Fact]
    public Task A_file_dropped_on_a_form_or_a_busy_unlock_changes_nothing() => HeadlessSession.On(async () =>
    {
        var screen = Unlock();
        var other = AnotherVault(screen.Vault.Home, "other.kdbx");
        var selected = screen.Model.SelectedPath;
        var at = WindowDrag.Centre(screen.Window, screen.Window.GetVisualDescendants().OfType<UnlockView>().Single());
        var picker = new FakeVaultFilePicker { NewPath = Path.Combine(screen.Vault.Home, "new.kdbx") };
        var creating = new UnlockViewModel(screen.Session, screen.Vault.Home, picker, () => { });
        screen.Window.FindControl<ContentControl>("Root")!.Content = new UnlockView { DataContext = creating };
        WindowInput.Drain();
        await creating.StartCreateAsync();
        Assert.True(creating.IsCreating);
        DrawnFrame.Capture(screen.Window);

        WindowDrag.Over(screen.Window, at, WindowDrag.Files(other));
        Assert.False(Cue(screen.Window).IsVisible);

        WindowDrag.Drop(screen.Window, at, WindowDrag.Files(other));
        Assert.True(creating.IsCreating);
        Assert.Equal(selected, creating.SelectedPath);
        creating.Dispose();
        Finish(screen);
    });

    [Fact]
    public Task A_handed_file_is_only_selected_and_says_where_it_is_when_it_is_new() => HeadlessSession.On(() =>
    {
        var screen = Unlock();
        var other = AnotherVault(screen.Vault.Home, "other.kdbx");

        screen.Model.TakeHanded(other);

        Assert.Equal(other, screen.Model.SelectedPath);
        Assert.False(screen.Session.IsUnlocked);
        Assert.Equal(other, screen.Model.NewFileLocation);

        // Focus is in the password field by now, and the first character typed must not take away how to tell this file from another.
        screen.Model.Type('x');
        Assert.Equal(other, screen.Model.NewFileLocation);
        screen.Model.ClearPassword();

        screen.Model.SelectedPath = screen.Vault.Path_;
        Assert.Null(screen.Model.NewFileLocation);
        Finish(screen);
    });

    [Fact]
    public Task A_handed_file_only_a_backup_can_bring_back_also_says_where_it_is() => HeadlessSession.On(() =>
    {
        var screen = Unlock();
        var gone = Path.Combine(screen.Vault.Home, "gone.kdbx");
        BackupBeside(gone);

        screen.Model.TakeHanded(gone);

        Assert.Equal(gone, screen.Model.SelectedPath);
        Assert.True(screen.Model.IsRestoreOnly);
        Assert.Equal(gone, screen.Model.NewFileLocation);
        Finish(screen);
    });

    [Fact]
    public Task A_fifo_with_a_backup_beside_it_does_not_hold_the_window() => HeadlessSession.On(async () =>
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows has no FIFO in its file system");
        }

        var screen = Unlock();
        var fifo = Path.Combine(screen.Vault.Home, "fifo.kdbx");
        using (var made = System.Diagnostics.Process.Start("mkfifo", [fifo]))
        {
            await made.WaitForExitAsync(TestContext.Current.CancellationToken);
        }

        BackupBeside(fifo);
        using var stop = new CancellationTokenSource();
        var released = false;

        // Lets a read that wrongly opened the FIFO go on, so this fails rather than hanging the run.
        var release = Task.Delay(TimeSpan.FromSeconds(10), stop.Token).ContinueWith(
            waited =>
            {
                if (waited.IsCompletedSuccessfully)
                {
                    released = true;
                    using var writer = File.OpenWrite(fifo);
                }
            },
            TaskScheduler.Default);

        screen.Model.TakeHanded(fifo);
        Assert.True(screen.Model.TakesDrop(fifo));
        await stop.CancelAsync();
        await release;

        Assert.False(released, "the screen opened the FIFO, and waited for a writer");
        Assert.True(screen.Model.IsRestoreOnly);
        Finish(screen);
    });

    [Fact]
    public Task A_handed_file_never_takes_the_place_of_a_typed_password() => HeadlessSession.On(() =>
    {
        var screen = Unlock();
        var other = AnotherVault(screen.Vault.Home, "other.kdbx");
        var selected = screen.Model.SelectedPath;
        screen.Model.Type('x');

        screen.Model.TakeHanded(other);

        Assert.Equal(selected, screen.Model.SelectedPath);
        Assert.Equal(1, screen.Model.MaskedLength);
        Assert.Equal("other.kdbx was left unopened.", screen.Model.Message);
        Finish(screen);
    });

    [Fact]
    public Task A_handed_vault_replaces_an_untouched_create_form_with_its_unlock_form() => HeadlessSession.On(() =>
    {
        var screen = Unlock();
        var other = AnotherVault(screen.Vault.Home, "other.kdbx");
        using var creating = Creating(screen);

        creating.TakeHanded(other);

        Assert.False(creating.IsCreating, "the create form stayed in front of the vault handed to the app");
        Assert.True(creating.IsOpening);
        Assert.Equal(other, creating.SelectedPath);
        Assert.False(creating.AsksDiscardForHanded);
        Finish(screen);
    });

    [Fact]
    public Task A_handed_vault_over_a_typed_create_form_asks_once_and_Cancel_keeps_what_was_typed() => HeadlessSession.On(() =>
    {
        var screen = Unlock();
        var other = AnotherVault(screen.Vault.Home, "other.kdbx");
        using var creating = Creating(screen);
        creating.TypeNew('n');
        creating.TypeConfirm('n');

        creating.TakeHanded(other);

        Assert.True(creating.IsCreating);
        Assert.Equal("Discard the vault you started and open other.kdbx?", creating.HandedDiscardAsk);
        Assert.False(creating.CreatesOnReturn, "Return would create the vault while the line asks about discarding it");

        creating.KeepCreatingCommand.Execute(null);

        Assert.True(creating.IsCreating);
        Assert.False(creating.AsksDiscardForHanded);
        Assert.Equal(1, creating.NewMaskedLength);
        Assert.Equal(1, creating.ConfirmMaskedLength);
        Assert.NotEqual(other, creating.SelectedPath);
        Finish(screen);
    });

    [Fact]
    public Task Discard_zeroes_the_typed_passwords_and_opens_the_handed_vaults_unlock_form() => HeadlessSession.On(() =>
    {
        var screen = Unlock();
        var other = AnotherVault(screen.Vault.Home, "other.kdbx");
        using var creating = Creating(screen);
        creating.TypeNew('n');
        creating.TakeHanded(other);

        creating.DiscardForHandedCommand.Execute(null);

        Assert.False(creating.IsCreating);
        Assert.False(creating.AsksDiscardForHanded);
        Assert.Equal(0, creating.NewMaskedLength);
        Assert.Equal(0, creating.ConfirmMaskedLength);
        Assert.Equal(other, creating.SelectedPath);
        Finish(screen);
    });

    [Fact]
    public Task A_name_typed_on_the_create_form_counts_as_typed_and_a_handed_file_that_is_no_vault_leaves_the_form() => HeadlessSession.On(() =>
    {
        var screen = Unlock();
        using var creating = Creating(screen);

        creating.TakeHanded(FileIn(screen.Vault.Home, "notes.txt", "hello"));
        Assert.True(creating.IsCreating, "a handed file that is no vault took the create form's place");
        Assert.False(creating.AsksDiscardForHanded);
        Assert.True(creating.IsError);

        creating.NewVaultTitle = "Work";
        creating.TakeHanded(AnotherVault(screen.Vault.Home, "other.kdbx"));
        Assert.True(creating.AsksDiscardForHanded, "a typed name was dropped without asking");
        Finish(screen);
    });

    [Fact]
    public Task A_handed_file_that_is_no_vault_or_a_name_built_to_mislead_selects_nothing_or_reads_clean() => HeadlessSession.On(() =>
    {
        var screen = Unlock();
        var selected = screen.Model.SelectedPath;

        screen.Model.TakeHanded(FileIn(screen.Vault.Home, "notes.txt", "hello"));
        Assert.Equal(selected, screen.Model.SelectedPath);
        Assert.True(screen.Model.IsError);

        var bent = AnotherVault(screen.Vault.Home, "safe‮xcod.kdbx");
        screen.Model.TakeHanded(bent);
        Assert.Equal(bent, screen.Model.SelectedPath);
        Assert.DoesNotContain('‮', screen.Model.SelectedName);
        Assert.DoesNotContain('‮', screen.Model.Heading);
        Assert.DoesNotContain('‮', screen.Model.Message);

        // The location hides nothing: it is what tells a name with an invisible character from the name it looks like.
        Assert.Contains(@"\u202E", screen.Model.NewFileLocation, StringComparison.Ordinal);
        Assert.DoesNotContain('‮', screen.Model.NewFileLocation!);
        Assert.Contains(@"\u202E", screen.Model.SelectedLocation, StringComparison.Ordinal);
        Finish(screen);
    });

    [Fact]
    public Task An_export_lights_the_content_and_opens_the_import_preview_without_writing() => HeadlessSession.On(() =>
    {
        using var shell = Shell("keypaste-drop-export-");
        var export = FileIn(shell.Home, "bitwarden.json", _bitwardenExport);
        var at = WindowDrag.Centre(shell.Window, shell.Named<Border>("ContentArea"));
        var titles = shell.Session.Unlocked!.ReadEntries().Count;

        WindowDrag.Over(shell.Window, at, WindowDrag.Files(export));
        Assert.True(Cue(shell.Window).IsVisible);
        Assert.Equal("Import bitwarden.json", Caption(Cue(shell.Window)));

        WindowDrag.Drop(shell.Window, at, WindowDrag.Files(export));
        Assert.False(Cue(shell.Window).IsVisible);
        Assert.True(shell.Shell.HasExportImport);
        Assert.Equal(titles, shell.Session.Unlocked!.ReadEntries().Count);

        // Over an import nothing else is taken.
        WindowDrag.Over(shell.Window, at, WindowDrag.Files(export));
        Assert.False(Cue(shell.Window).IsVisible);
    });

    [Fact]
    public Task A_vault_opens_the_import_dialog_where_a_vault_is_open() => HeadlessSession.On(() =>
    {
        using var shell = Shell("keypaste-drop-kdbx-");
        var other = AnotherVault(shell.Home, "other.kdbx");
        var at = WindowDrag.Centre(shell.Window, shell.Named<Border>("ContentArea"));

        WindowDrag.Drop(shell.Window, at, WindowDrag.Files(other));

        Assert.True(shell.Shell.HasKdbxImport);
        Assert.True(shell.Session.IsUnlocked);
    });

    [Fact]
    public Task A_dotenv_goes_to_the_projects_import_check_and_past_the_discard_ask() => HeadlessSession.On(() =>
    {
        using var shell = Shell("keypaste-drop-env-");
        var env = FileIn(shell.Home, ".env", "ADDED_KEY=value\n");
        shell.Shell.OpenProjectCommand.Execute("billing");
        shell.Settle();
        var at = WindowDrag.Centre(shell.Window, shell.Named<Border>("ContentArea"));

        WindowDrag.Over(shell.Window, at, WindowDrag.Files(env));
        Assert.Equal("Import .env into billing", Caption(Cue(shell.Window)));

        WindowDrag.Drop(shell.Window, at, WindowDrag.Files(env));

        var project = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!;
        Assert.Equal("billing", project.Name);
        Until(() => project.IsImporting);
        Assert.Null(shell.Session.Unlocked!.Find(new EntryName(string.Empty, "ADDED_KEY")));
    });

    [Fact]
    public Task A_dotenv_drop_on_New_project_waits_for_a_valid_name_and_is_checked_in_that_project() => HeadlessSession.On(() =>
    {
        using var shell = Shell("keypaste-drop-new-project-");
        var env = FileIn(shell.Home, ".env", "PORT=8023\n");
        shell.Shell.NewProjectCommand.Press();
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
        Assert.Null(shell.Shell.OfferFile(env));
        screen.NewProject = "billing";
        Assert.Null(shell.Shell.OfferFile(env));
        screen.NewProject = "newproject";
        shell.Settle();
        var at = WindowDrag.Centre(shell.Window, shell.Named<Border>("ContentArea"));
        WindowDrag.Over(shell.Window, at, WindowDrag.Files(env));
        Assert.Equal("Import .env into newproject", Caption(Cue(shell.Window)));

        WindowDrag.Drop(shell.Window, at, WindowDrag.Files(env));

        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.False(screen.IsAdding);
        var opened = Assert.IsType<EnvProjectViewModel>(screen.OpenProject);
        Assert.Equal("newproject", opened.Name);
        Until(() => opened.IsImporting);
        Assert.Equal(".env", Path.GetFileName(opened.Import?.File));
        Assert.Null(ProjectCatalog.Read(shell.Session.Unlocked!).Find("newproject"));
    });

    [Fact]
    public Task A_drag_that_outlives_New_project_does_not_go_to_the_previously_open_project() => HeadlessSession.On(() =>
    {
        using var shell = Shell("keypaste-drop-cancelled-project-");
        var env = FileIn(shell.Home, ".env", "PORT=8023\n");
        shell.Shell.NewProjectCommand.Press();
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
        screen.NewProject = "newproject";
        shell.Settle();
        var at = WindowDrag.Centre(shell.Window, shell.Named<Border>("ContentArea"));
        WindowDrag.Over(shell.Window, at, WindowDrag.Files(env));
        Assert.Equal("Import .env into newproject", Caption(Cue(shell.Window)));
        screen.CancelAddCommand.Press();
        shell.Settle();

        WindowDrag.Drop(shell.Window, at, WindowDrag.Files(env));

        var previous = Assert.IsType<EnvProjectViewModel>(screen.OpenProject);
        Assert.Equal("billing", previous.Name);
        Assert.Null(previous.Import);
    });

    [Fact]
    public Task Another_file_attaches_to_the_open_item_and_the_cap_still_holds() => HeadlessSession.On(() =>
    {
        using var shell = Shell("keypaste-drop-attach-");
        var detail = shell.OpenPane();
        var photo = FileIn(shell.Home, "photo.png", "not much");
        var at = WindowDrag.Centre(shell.Window, shell.Named<Border>("ContentArea"));

        WindowDrag.Over(shell.Window, at, WindowDrag.Files(photo));
        Assert.True(Cue(shell.Window).IsVisible);
        Assert.Equal("Attach photo.png to github", Caption(Cue(shell.Window)));
        var caption = Cue(shell.Window).GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible);
        Assert.Contains(caption.Inlines!.OfType<Run>(), run => run.Text!.Contains("photo.png", StringComparison.Ordinal) && Equals(run.FontFamily, Application.Current!.FindResource("KpMono")));

        WindowDrag.Drop(shell.Window, at, WindowDrag.Files(photo));
        Assert.Contains(detail.Attachments.Rows, row => row.Name == "photo.png");

        // Over the cap, or under a name the item already has, it is not lit, and the drop says why.
        var big = Path.Combine(shell.Home, "big.bin");
        File.WriteAllBytes(big, new byte[EntryAttachment.MaximumSize + 1]);
        WindowDrag.Over(shell.Window, at, WindowDrag.Files(big));
        Assert.False(Cue(shell.Window).IsVisible);
        WindowDrag.Drop(shell.Window, at, WindowDrag.Files(big));
        Assert.DoesNotContain(detail.Attachments.Rows, row => row.Name == "big.bin");
        Assert.Contains(shell.Shell.Toasts.Shown, toast => toast.Message.Contains("big.bin is larger than 5 MiB", StringComparison.Ordinal));

        WindowDrag.Over(shell.Window, at, WindowDrag.Files(photo));
        Assert.False(Cue(shell.Window).IsVisible);
        WindowDrag.Drop(shell.Window, at, WindowDrag.Files(photo));
        Assert.Contains(shell.Shell.Toasts.Shown, toast => toast.Message.Contains("already has an attachment called photo.png", StringComparison.Ordinal));
        Assert.Single(detail.Attachments.Rows, row => row.Name == "photo.png");

        // The write still holds the cap for a file that grew after it was judged.
        detail.Attachments.AddDroppedAsync(big).Finish();
        Assert.DoesNotContain(detail.Attachments.Rows, row => row.Name == "big.bin");
        Assert.NotNull(Assert.IsType<EntriesViewModel>(shell.Shell.Content).Error);
    });

    [Fact]
    public Task Another_file_with_no_item_open_is_not_lit_and_says_so_if_it_lands() => HeadlessSession.On(() =>
    {
        using var shell = Shell("keypaste-drop-nothing-");
        var photo = FileIn(shell.Home, "photo.png", "not much");
        var at = WindowDrag.Centre(shell.Window, shell.Named<Border>("ContentArea"));

        WindowDrag.Over(shell.Window, at, WindowDrag.Files(photo));
        Assert.False(Cue(shell.Window).IsVisible);

        WindowDrag.Drop(shell.Window, at, WindowDrag.Files(photo));
        Assert.Contains(shell.Shell.Toasts.Shown, toast => toast.Message.Contains("can't take photo.png", StringComparison.Ordinal));
    });

    [Fact]
    public Task An_edit_in_progress_takes_no_attachment() => HeadlessSession.On(() =>
    {
        using var shell = Shell("keypaste-drop-editing-");
        var detail = shell.OpenPane();
        detail.EditCommand.Press();
        WindowInput.Drain();
        var photo = FileIn(shell.Home, "photo.png", "not much");
        var at = WindowDrag.Centre(shell.Window, shell.Named<Border>("ContentArea"));

        WindowDrag.Over(shell.Window, at, WindowDrag.Files(photo));
        Assert.False(Cue(shell.Window).IsVisible);
        Assert.Empty(detail.Attachments.Rows);
    });

    [Fact]
    public Task A_handed_file_with_a_vault_open_asks_and_only_the_answer_acts() => HeadlessSession.On(() =>
    {
        using var shell = Shell("keypaste-handed-open-");
        var other = AnotherVault(shell.Home, "other.kdbx");
        var opened = 0;

        shell.Shell.AskOpenHanded(other, () => opened++);
        WindowInput.Drain();
        shell.Frame();

        Assert.Equal("Lock vault.kdbx and open other.kdbx?", shell.Shell.HandedPrompt);
        Assert.True(shell.Session.IsUnlocked);
        Assert.Equal(0, opened);
        Assert.True(shell.Named<Button>("KeepVault").IsFocused);

        // Return on the focused Cancel, and Escape, leave the vault as it was.
        WindowInput.Escape(shell.Window);
        Assert.False(shell.Shell.HasHandedPrompt);
        Assert.Equal(0, opened);

        shell.Shell.AskOpenHanded(other, () => opened++);
        shell.Shell.LockAndOpenCommand.Press();
        Assert.Equal(1, opened);
    });

    [Fact]
    public Task A_handed_file_the_unlock_screen_would_refuse_never_asks_to_lock() => HeadlessSession.On(() =>
    {
        using var shell = Shell("keypaste-handed-refused-");
        var opened = 0;

        foreach (var (path, says) in new[]
        {
            (FileIn(shell.Home, "notes.txt", "hello"), "can't open notes.txt"),
            (Path.Combine(shell.Home, "missing.kdbx"), "can't open missing.kdbx"),
            (shell.Session.VaultPath!, "vault.kdbx is already open"),
        })
        {
            shell.Shell.AskOpenHanded(path, () => opened++);

            Assert.False(shell.Shell.HasHandedPrompt);
            Assert.Contains(shell.Shell.Toasts.Shown, toast => toast.Message.Contains(says, StringComparison.Ordinal));
        }

        Assert.Equal(0, opened);
        Assert.True(shell.Session.IsUnlocked);
    });

    [Fact]
    public Task A_handed_file_does_not_rise_over_another_dialog() => HeadlessSession.On(() =>
    {
        using var shell = Shell("keypaste-handed-over-");
        var other = AnotherVault(shell.Home, "other.kdbx");
        shell.Shell.OpenGeneratorCommand.Press();
        WindowInput.Drain();
        Assert.True(shell.Shell.HasGeneratorPopover);

        shell.Shell.AskOpenHanded(other, () => { });

        Assert.False(shell.Shell.HasHandedPrompt);
        Assert.Empty(shell.Shell.Toasts.Shown);

        shell.Shell.GeneratorPopover!.CancelCommand.Press();
        Assert.Contains(shell.Shell.Toasts.Shown, toast => toast.Message.Contains("left other.kdbx unopened", StringComparison.Ordinal));
    });

    [Fact]
    public Task Cancelling_a_handed_file_gives_focus_back_to_where_it_was() => HeadlessSession.On(() =>
    {
        using var shell = Shell("keypaste-handed-focus-");
        var other = AnotherVault(shell.Home, "other.kdbx");
        var lockButton = shell.Named<Button>("LockButton");
        lockButton.Focus();
        WindowInput.Drain();
        Assert.True(lockButton.IsFocused);

        shell.Shell.AskOpenHanded(other, () => { });
        WindowInput.Drain();
        Assert.True(shell.Named<Button>("KeepVault").IsFocused);

        WindowInput.Escape(shell.Window);
        WindowInput.Drain();
        Assert.True(lockButton.IsFocused);
    });

    [Fact]
    public Task A_vault_whose_name_is_built_to_mislead_reads_clean_in_the_shell() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        var bent = AnotherVault(fixture.Home, "safe‮xcod.kdbx");
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using (var master = TempVault.Secret("another password"))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(bent, master.Value));
        }

        using var shell = new ShellViewModel(session, fixture.Home, null, clipboard: new Clipboard.FakeClipboard(), clock: new ManualClock(AppClock.Start));

        Assert.DoesNotContain('‮', shell.VaultName);
    });

    [Fact]
    public Task A_handed_file_past_a_draft_goes_through_the_discard_ask() => HeadlessSession.On(() =>
    {
        using var shell = Shell("keypaste-handed-draft-");
        var other = AnotherVault(shell.Home, "other.kdbx");
        var entries = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        entries.BeginAddCommand.Press();
        WindowInput.Drain();
        entries.NewItem!.Title = "typed";
        var opened = 0;

        shell.Shell.AskOpenHanded(other, () => opened++);
        shell.Shell.LockAndOpenCommand.Press();

        Assert.True(shell.Shell.HasDiscardPrompt);
        Assert.Equal(0, opened);

        // A second file while that is asked leaves it asked, and says so.
        shell.Shell.AskOpenHanded(other, () => opened++);
        Assert.False(shell.Shell.HasHandedPrompt);
        Assert.Empty(shell.Shell.Toasts.Shown);

        shell.Shell.KeepDraftCommand.Press();
        Assert.Contains(shell.Shell.Toasts.Shown, toast => toast.Message.Contains("left other.kdbx unopened", StringComparison.Ordinal));
        Assert.Equal(0, opened);
        Assert.Equal("typed", entries.NewItem!.Title);
    });
}
