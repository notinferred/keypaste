using System.Reflection;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Core.Recommendations;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// The window over a vault whose file is marked read-only while it is open: what would change the vault goes off and says why, what only
/// reads it stays on, and all of it comes back once the mark is off, with no lock in between.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ReadOnlyVaultTests
{
    private const string _note = "Read-only: this vault's file can't be written.";

    private static readonly EntryName _item = new("Work", "sample");
    private static readonly EntryName _certificate = new(string.Empty, "api.acme.dev");

    [Fact]
    public Task Items_controls_go_off_and_come_back() => BothWays(DestinationKind.Entries, shell =>
    {
        var entries = Select(shell);
        var detail = entries.Detail!;
        var field = detail.Fields.Single(row => row.Name == "Token");
        var tick = detail.Fields.Single(row => row.Name == "Active");
        return (
        [
            ("New item", entries.BeginAddCommand, null), ("New of a kind", entries.BeginAddOfKindCommand, ItemTemplate.Login), ("Duplicate", entries.DuplicateCommand, null),
            ("Delete", entries.DeleteCommand, null), ("Move to…", entries.BeginMoveCommand, null), ("a folder in Move to", entries.MoveToCommand, string.Empty), ("New folder for chosen", entries.NewFolderForChosenItemsCommand, null),
            ("Edit", detail.EditCommand, null), ("Star", detail.ToggleFavoriteCommand, null), ("Checks", detail.ToggleChecksCommand, null), ("Browser fill", detail.ToggleBrowserFillCommand, null),
            ("Add field", detail.BeginAddFieldCommand, null), ("Delete field", detail.DeleteFieldCommand, field), ("Delete the username", detail.UsernameField.RemoveCommand!, null), ("Add a note", detail.AddNoteCommand, null), ("Rotate", detail.RotateCommand, null),
            ("Generate a password", detail.GeneratePasswordCommand, null), ("Set a code", detail.BeginSetTotpCommand, null), ("Change kind", detail.ChangeKindCommand, TemplateChoice.Kept[0]), ("Add attachment", detail.Attachments.AddCommand, null),
            ("Remove a field", field.RemoveCommand!, null), ("Generate a value", field.GenerateCommand, null), ("Tick", tick.ToggleCommand, null),
        ],
        [
            ("Copy a username", detail.CopyUsernameCommand, null), ("Copy a password", detail.CopyPasswordCommand, null), ("Copy a value", field.CopyValueCommand, null), ("History", detail.History.ToggleCommand, null), ("Copy reference", detail.CopyReferenceCommand, null),
        ]);
    });

    [Fact]
    public Task Replacing_a_key_or_a_certificate_goes_off_and_comes_back() => BothWays(DestinationKind.Entries, shell =>
    {
        var detail = SelectCertificate(shell);
        var key = detail.Fields.Single(row => row.Name == "Private key");
        return ([("Paste a private key", key.PasteKeyCommand!, null), ("Import a file…", key.ImportKeyCommand!, null), ("Replace…", detail.ReplaceCertificateCommand, null)], []);
    });

    /// <summary>An address that lost its encryption is still said, without the button that couldn't put it back.</summary>
    [Fact]
    public Task The_secure_address_button_goes_and_comes_back_while_its_note_stays() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        Assert.Equal(WriteOutcome.Saved, shell.Session.Write(
            vault =>
            {
                vault.CreateEntry(
                    new VaultEntry { Title = "cache", Kind = ItemKind.Database },
                    [
                        new FieldWrite(DatabaseEngines.EngineField, "Redis", Protect: false), new FieldWrite(DatabaseEngines.UrlField, "redis://cache.example.com", Protect: true),
                        new FieldWrite(DatabaseEngines.ConnectionStringField, "rediss://cache.example.com", Protect: true),
                    ],
                    []);
                return true;
            },
            made => made).Outcome);
        shell.Shell.Current = Destinations.Of(DestinationKind.Settings);
        shell.Shell.Current = Destinations.Of(DestinationKind.Entries);
        shell.Settle();
        var entries = shell.Shell.EntriesInView!;
        entries.Selected = entries.Rows.Single(row => row.Title == "cache");
        shell.Settle();
        var note = shell.Named<Control>("AddressNotEncrypted");
        var button = shell.Named<Button>("UseSecureAddress");
        var words = note.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "This address isn't encrypted, but the original one is.");
        Assert.True(note.IsEffectivelyVisible && button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
        Assert.Equal("Use the secure address", button.Content);
        Assert.True(words.Bounds.Right <= button.Bounds.Left, "the words run under the button");

        using (Marked(shell))
        {
            shell.Settle();
            Assert.True(note.IsEffectivelyVisible);
            Assert.False(button.IsEffectivelyVisible);
        }

        Look(shell);
        shell.Settle();
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
    });

    /// <summary>Replace… goes off where it stands, so the header doesn't move as the file is marked.</summary>
    [Fact]
    public Task Replace_stays_in_place_while_it_is_off() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        SelectCertificate(shell);
        var replace = shell.Named<Button>("ReplaceCertificate");
        var before = replace.Bounds;
        Assert.True(replace.IsEffectivelyVisible && replace.IsEffectivelyEnabled);

        using (Marked(shell))
        {
            Assert.True(replace.IsEffectivelyVisible);
            Assert.False(replace.IsEffectivelyEnabled);
            Assert.Equal(before, replace.Bounds);
        }

        Look(shell);
        Assert.True(replace.IsEffectivelyEnabled);
    });

    /// <summary>A file marked while the person chooses a key or a certificate refuses it and says why, whether or not the app has seen the mark yet.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task A_key_chosen_as_the_file_is_marked_replaces_nothing(bool certificate, bool noticed) => HeadlessSession.On(() =>
    {
        FakeVaultFilePicker picker = new();
        using var shell = Shell(picker);
        var detail = SelectCertificate(shell);
        var written = File.ReadAllBytes(shell.Session.VaultPath!);
        var chosen = Path.Combine(Path.GetDirectoryName(shell.Session.VaultPath!)!, "chosen.pem");
        File.WriteAllText(chosen, certificate ? FieldScreensExport.DemoCertificate("new.acme.dev", DateTimeOffset.UtcNow.AddDays(90), "new.acme.dev") : DemoKeys.Pem("EC P-256"));
        picker.KeyFilePath = chosen;
        ReadOnlyMark? mark = null;
        picker.WhileKeyFilePickerOpen = () =>
        {
            mark = ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!);

            if (noticed)
            {
                detail.Changes.Look();
            }
        };
        var command = certificate ? detail.ReplaceCertificateCommand : detail.Fields.Single(row => row.Name == "Private key").ImportKeyCommand!;

        command.Press();
        Assert.True(RenderedShell.RunUntil(command.ExecutionTask!, TimeSpan.FromSeconds(30)));
        shell.Settle();

        using (mark)
        {
            Assert.Equal(noticed ? _note : "Couldn't save: the vault file is read-only.", shell.Shell.EntriesInView!.Error);
            Assert.Null(shell.Shell.EntriesInView.Notice);
            Assert.Equal(written, File.ReadAllBytes(shell.Session.VaultPath!));
            Assert.False(shell.Session.HasUnsaved);
        }
    });

    private static EntryDetailViewModel SelectCertificate(RenderedShell shell)
    {
        var entries = shell.Shell.EntriesInView!;
        entries.Selected = entries.Rows.Single(row => row.Title == _certificate.Title);
        shell.Settle();
        return entries.Detail!;
    }

    [Fact]
    public Task The_windows_commands_go_off_and_come_back() => BothWays(DestinationKind.Entries, shell =>
    {
        Select(shell);
        return (
        [
            ("New project", shell.Shell.NewProjectCommand, null), ("New folder", shell.Shell.NewFolderCommand, null), ("New saved search", shell.Shell.NewSmartGroupCommand, null), ("New of a kind", shell.Shell.NewItemOfKindCommand, ItemTemplate.Login),
            ("Import", shell.Shell.ImportCommand, null), ("Import .env", shell.Shell.ImportEnvCommand, null), ("Share", shell.Shell.ShareCommand, _item),
        ],
        [("Export", shell.Shell.ExportCommand, null), ("Lock", shell.Shell.LockCommand, null), ("Generator", shell.Shell.OpenGeneratorCommand, null)]);
    });

    [Fact]
    public Task A_projects_controls_go_off_and_come_back() => BothWays(DestinationKind.EnvSets, shell =>
    {
        var project = shell.OpenProject();
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
        return (
        [
            ("New project", screen.BeginAddCommand, null), ("Rename", project.BeginRenameCommand, null), ("Delete", project.BeginDeleteCommand, null),
            ("Import", project.ImportFileCommand, null), ("New key", project.Table.AddKeyCommand, null), ("Remove key", project.Table.RemoveKeyCommand, null),
            ("Clear", project.Table.ClearCommand, null), ("Generate", project.Table.GenerateCommand, null), ("Paste", project.Table.PasteCommand, null),
            ("New environment", project.Table.NameEnvironmentCommand, null), ("Link a folder", project.Files.LinkCommand, null),
            .. project.Table.EnvironmentMenu("prod").Skip(1).Select(choice => (choice.Words, (ICommand)choice.Run, (object?)null)),
        ],
        [("Copy a value", project.Table.CopyCommand, null)]);
    });

    [Fact]
    public Task Settings_and_Trash_go_off_and_come_back() => BothWays(DestinationKind.Settings, shell =>
    {
        var settings = Assert.IsType<SettingsViewModel>(shell.Shell.Content);
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        trash.Selected = trash.Rows.Single();
        return (
        [("Change the password", settings.Access.ChangeMethodCommand, UnlockMethod.Password), ("Restore", trash.RestoreCommand, null), ("Delete forever", trash.PurgeCommand, null), ("Empty Trash", trash.EmptyCommand, null)],
        [("Export a copy", settings.ExportCommand, null)]);
    });

    /// <summary>
    /// A reused password's dismissal is kept on this computer, so it needs the vault only for the first one, which makes the key it is kept
    /// under; a weak one's leaves the item out of the checks in the vault, so it always does.
    /// </summary>
    [Fact]
    public Task Only_a_dismissal_kept_on_this_computer_stays_on_once_the_vault_holds_its_key() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        Assert.Equal(WriteOutcome.Saved, shell.Session.Write(
            vault =>
            {
                vault.AddEntry(new VaultEntry { Title = "one", Password = "vK7#qRz!92mLw$Tx" });
                vault.AddEntry(new VaultEntry { Title = "two", Password = "vK7#qRz!92mLw$Tx" });
                return true;
            },
            added => added).Outcome);
        shell.Settle();
        var security = shell.Show<RecommendationsViewModel>(DestinationKind.Recommendations);
        security.Check();
        Assert.True(RenderedShell.RunUntil(security.Checking, TimeSpan.FromSeconds(30)));
        var weak = security.Passwords.First(row => row.Finding is { Problem: PasswordProblem.Weak } && row.NeedsReview);
        var reused = security.Passwords.First(row => row.Finding is { Problem: PasswordProblem.Reused } && row.NeedsReview);
        Assert.True(weak.DismissCommand.CanExecute(null));
        Assert.True(reused.DismissCommand.CanExecute(null));
        using var mark = Marked(shell);

        Assert.False(weak.DismissCommand.CanExecute(null));
        Assert.False(reused.DismissCommand.CanExecute(null));
        Assert.False(weak.ChangePasswordCommand.CanExecute(null));

        mark.Dispose();
        Assert.Equal(WriteOutcome.Saved, shell.Session.Write(RecommendationDismissals.WriteKey, made => made).Outcome);
        using var again = Marked(shell);

        Assert.False(weak.DismissCommand.CanExecute(null));
        Assert.True(reused.DismissCommand.CanExecute(null));
        Assert.False(weak.ChangePasswordCommand.CanExecute(null));
    });

    /// <summary>A star that is off is as dim as Share beside it, whether or not the item is a favorite.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_star_looks_off_while_it_is(bool starred) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var detail = Select(shell).Detail!;

        if (starred)
        {
            detail.ToggleFavoriteCommand.Execute(null);
            shell.Settle();
        }

        Assert.Equal(starred, detail.IsFavorite);
        var on = Drawn("FavoriteItem");
        Assert.True(on.On);

        using (Marked(shell))
        {
            var off = Drawn("FavoriteItem");
            Assert.False(off.On);
            Assert.NotEqual(on.Icon, off.Icon);
            Assert.Equal(Drawn("ShareItem"), off);
        }

        Look(shell);
        Assert.Equal(on, Drawn("FavoriteItem"));

        (bool On, Avalonia.Media.Color Icon) Drawn(string name)
        {
            var button = shell.Named<Button>(name);
            var icon = button.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.KpIcon>().Single();
            return (button.IsEffectivelyEnabled, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(icon.Foreground).Color);
        }
    });

    /// <summary>
    /// An earlier version's own Restore shows where the pointer or Tab is on its row and is off there, so neither a click nor Return
    /// brings the version back; it works again once the mark is off.
    /// </summary>
    [Fact]
    public Task A_versions_own_Restore_shows_by_pointer_and_Tab_and_is_off() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var restore = OpenHistory(shell);
        var row = restore.FindAncestorOfType<ListBoxItem>()!;
        var actions = restore.FindAncestorOfType<Keypaste.Desktop.Controls.HoverActions>()!;
        Assert.True(restore.IsEffectivelyEnabled);
        Assert.False(Shows());

        using (Marked(shell))
        {
            var written = File.ReadAllBytes(shell.Session.VaultPath!);

            shell.Hover(row);
            shell.Frame();
            Assert.True(Shows(), "the pointer on its row doesn't show Restore");
            Assert.False(restore.IsEffectivelyEnabled);
            shell.Tap(restore);
            NothingRestored();

            // The click gave the row the keyboard too, so both leave it before Tab brings the keyboard back.
            shell.Hover(shell.Named<TextBlock>("HistoryHeading"));
            shell.Named<ListBox>("Revisions").SelectedItem = null;
            Assert.True(shell.Named<Button>("BackToFields").Focus());
            shell.Settle();
            shell.Frame();
            Assert.False(Shows());

            for (var stops = 0; stops < 60 && !row.IsKeyboardFocusWithin; stops++)
            {
                shell.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                shell.Settle();
            }

            Assert.True(row.IsKeyboardFocusWithin, "Tab doesn't reach the version");
            shell.Frame();
            Assert.True(Shows(), "Tab on its row doesn't show Restore");
            Assert.False(restore.Focus(NavigationMethod.Tab), "the keyboard went into a Restore that is off");
            WindowInput.Enter(shell.Window);
            NothingRestored();

            void NothingRestored()
            {
                shell.Settle();
                Assert.Equal("newer", Token(shell));
                Assert.Equal(written, File.ReadAllBytes(shell.Session.VaultPath!));
                Assert.False(shell.Shell.EntriesInView!.HasError);
            }
        }

        Look(shell);
        Assert.True(restore.IsEffectivelyEnabled);
        Assert.True(restore.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.Equal("kept", Token(shell));

        bool Shows() => actions is { Opacity: 1, Bounds.Width: > 0 };
    });

    /// <summary>
    /// A click on an earlier version's Restore changes neither the file nor the open item, whether the mark was seen yet or not, and no later
    /// save brings the version back. Only a mark not seen yet lets the click through, to be refused with the reason.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_versions_own_Restore_changes_nothing_in_the_file_or_the_open_item(bool seen) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var restore = OpenHistory(shell);
        var written = File.ReadAllBytes(shell.Session.VaultPath!);
        var versions = Versions();

        using (ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!))
        {
            if (seen)
            {
                Look(shell);
            }

            // Only now, since the note a noticed mark shows can move the row from under the pointer.
            shell.Hover(restore.FindAncestorOfType<ListBoxItem>()!);
            shell.Frame();
            Assert.Equal(1, restore.FindAncestorOfType<Keypaste.Desktop.Controls.HoverActions>()!.Opacity);
            shell.Tap(restore);
            shell.Settle();
            Assert.Equal(written, File.ReadAllBytes(shell.Session.VaultPath!));
            Assert.Equal("newer", Token(shell));
            Assert.Equal(versions, Versions());
            Assert.Equal(!seen, shell.Shell.EntriesInView!.HasError);
        }

        Look(shell);
        Assert.Equal(WriteOutcome.Saved, shell.Session.Write(vault => vault.SetFields(_item, [new FieldWrite("Active", "false", Type: FieldType.Checkbox)]), saved => saved).Outcome);
        Assert.Equal("newer", Token(shell));

        int Versions() => shell.Session.Read(vault => vault.ReadHistory(_item)!.Count, -1);
    });

    // The item's History, over a version whose Token was "kept" where the item's is "newer" now; answers that version's own Restore.
    private static Button OpenHistory(RenderedShell shell)
    {
        Select(shell);
        Assert.Equal(WriteOutcome.Saved, shell.Session.Write(vault => vault.SetFields(_item, [new FieldWrite("Token", "newer", Type: FieldType.Secret)]), saved => saved).Outcome);
        shell.Settle();
        shell.Shell.EntriesInView!.Detail!.History.ToggleCommand.Execute(null);
        shell.Settle();
        shell.Frame();
        var row = Assert.IsType<ListBoxItem>(shell.Named<ListBox>("Revisions").ContainerFromIndex(0));
        return row.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "RestoreRow");
    }

    private static string? Token(RenderedShell shell) => shell.Session.Read(vault => vault.ReadField(_item, "Token"), null);

    /// <summary>What adds a field or a note goes off where it stands, so nothing moves under the person as the file is marked.</summary>
    [Fact]
    public Task Add_field_and_Add_a_note_stay_in_place_while_they_are_off() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        Select(shell);
        var before = Offered();
        Assert.Equal(2, before.Count);
        Assert.All(before, button => Assert.True(button.On));

        using (Marked(shell))
        {
            Assert.Equal(before.Select(button => button with { On = false }), Offered());
        }

        Look(shell);
        Assert.Equal(before, Offered());

        List<(string? Name, bool On)> Offered() =>
        [
            .. shell.Window.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(button) is { } name && (name == Desktop.Resources.Strings.AddANote || name == Desktop.Resources.Strings.AddField))
                .Select(button => (Avalonia.Automation.AutomationProperties.GetName(button), button.IsEffectivelyEnabled)),
        ];
    });

    /// <summary>New says why it is off where the person points at it, and neither its keys nor the menu bar go around it.</summary>
    [Fact]
    public Task New_is_off_with_the_reason_in_its_tooltip() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var button = shell.Named<Button>("NewButton");
        var newItem = shell.Commands.All.Single(command => command.Header == "New item…");
        Assert.True(button.IsEffectivelyEnabled);
        Assert.StartsWith("New in ", Assert.IsType<string>(ToolTip.GetTip(button)), StringComparison.Ordinal);

        using (Marked(shell))
        {
            Assert.False(button.IsEffectivelyEnabled);
            Assert.Equal(_note, ToolTip.GetTip(button));
            Assert.True(ToolTip.GetShowOnDisabled(button));
            Assert.False(newItem.CanRun());
        }

        Look(shell);
        Assert.True(button.IsEffectivelyEnabled);
        Assert.StartsWith("New in ", Assert.IsType<string>(ToolTip.GetTip(button)), StringComparison.Ordinal);
        Assert.True(newItem.CanRun());
    });

    /// <summary>Save in a form already open stays on: it says why under the field that was changed, keeps what is typed, and works once the mark is off.</summary>
    [Theory]
    [InlineData("Token", "EditedFieldProblem")]
    [InlineData("Username", "UsernameSaveProblem")]
    public Task An_edit_open_when_the_file_is_marked_keeps_its_draft_and_says_why_under_the_field(string field, string line) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var detail = Select(shell).Detail!;
        shell.Tap(shell.Named<Button>("EditItem"));
        var row = detail.AllEditedFields.Single(edited => edited.Name == "Token");

        if (field == "Token")
        {
            row.Value.Replace("typed");
        }
        else
        {
            detail.DraftUsername = "typed";
        }

        shell.Settle();

        using (Marked(shell))
        {
            Assert.True(detail.ShowsReadOnlyNote);
            Assert.True(detail.SaveCommand.CanExecute(null));
            detail.SaveCommand.Press();
            shell.Settle();

            Assert.True(detail.IsEditing);
            Assert.False(detail.ShowsReadOnlyNote);
            Assert.False(shell.Shell.EntriesInView!.HasError);
            var said = shell.Window.GetVisualDescendants().OfType<ContentControl>().Single(found => found.Name == line && found.IsEffectivelyVisible);
            Assert.Equal("Couldn't save: the vault file is read-only.", said.Content);
            Assert.True(field == "Token" ? row.Value.HasValue : detail.DraftUsername == "typed");
        }

        Look(shell);
        Assert.False(detail.HasSaveProblem);
        detail.SaveCommand.Press();
        Assert.False(detail.IsEditing);
        Assert.Equal("typed", shell.Session.Read(vault => field == "Token" ? vault.ReadField(_item, "Token") : vault.Find(_item)!.Username, null));
    });

    /// <summary>With several fields changed, the reason stands under the one changed last, whichever comes first on the page.</summary>
    [Theory]
    [InlineData("Username", "Title")]
    [InlineData("Username", "Expires")]
    [InlineData("Username", "Tags")]
    [InlineData("Username", "Token")]
    [InlineData("Title", "Username")]
    [InlineData("Token", "Password")]
    [InlineData("Tags", "Notes")]
    public Task A_refused_save_says_why_under_the_field_changed_last(string first, string last) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var detail = Select(shell).Detail!;
        shell.Tap(shell.Named<Button>("EditItem"));
        var token = detail.AllEditedFields.Single(edited => edited.Name == "Token");
        Change(first);
        Change(last);
        shell.Settle();

        using (Marked(shell))
        {
            detail.SaveCommand.Press();
            shell.Settle();
            var said = new Dictionary<string, string?>
            {
                ["Title"] = detail.TitleSaveProblem,
                ["Username"] = detail.UsernameField.SaveProblem,
                ["Password"] = detail.PasswordField.SaveProblem,
                ["Notes"] = detail.NotesField.SaveProblem,
                ["Expires"] = detail.ExpiresSaveProblem,
                ["Tags"] = detail.TagsSaveProblem,
                ["Token"] = token.SaveProblem,
            };
            Assert.Equal((last, "Couldn't save: the vault file is read-only."), Assert.Single(said.Where(line => line.Value is not null).Select(line => (line.Key, line.Value!))));
        }

        void Change(string field)
        {
            Action change = field switch
            {
                "Title" => () => detail.DraftTitle = "renamed",
                "Username" => () => detail.DraftUsername = "typed",
                "Password" => () => detail.NewPassword.Replace("typed"),
                "Notes" => () => detail.NewNotes.Replace("typed"),
                "Expires" => () => detail.DraftExpires = new DateTime(2031, 5, 4),
                "Tags" => AddTag,
                _ => () => token.Value.Replace("typed"),
            };
            change();
        }

        void AddTag()
        {
            detail.DraftTag = "typed";
            detail.AddTagCommand.Execute(null);
        }
    });

    /// <summary>A vault's watch answers on its own thread, so it can answer at the moment the window adds a vault to its list or takes one off.</summary>
    [Fact]
    public Task A_watch_answers_while_the_windows_list_of_vaults_changes() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-watch-answers-", secondVault: "Second");
        var open = shell.Shell.Vaults!.All;
        var watch = open.Single(vault => ReferenceEquals(vault.Session, shell.Session)).Watch;
        var second = open.Single(vault => !ReferenceEquals(vault.Session, shell.Session)).Session;
        var follow = Private<Action>("FollowVaults");
        var unfollow = Private<Action<AppVaultSession>>("Unfollow");

        var answering = Task.Run(() =>
        {
            for (var answers = 0; answers < 3000; answers++)
            {
                watch.Check();
            }
        }, TestContext.Current.CancellationToken);

        while (!answering.IsCompleted)
        {
            unfollow(second);
            follow();
        }

        Assert.Null(answering.Exception);

        T Private<T>(string name)
            where T : Delegate => typeof(ShellViewModel).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<T>(shell.Shell);
    });

    /// <summary>The words a save shows beside Save give their room back when it is refused, and the reason stands under the field.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_save_that_took_a_moment_and_was_refused_leaves_Save_where_it_was(bool marked) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var detail = Select(shell).Detail!;
        shell.Tap(shell.Named<Button>("EditItem"));
        detail.DraftUsername = "typed";
        shell.Settle();
        var save = shell.Named<Button>("SaveEdit");
        var place = save.TranslatePoint(default, shell.Window);
        using var release = new ManualResetEventSlim();
        using var refused = marked ? Marked(shell) : null;

        if (!marked)
        {
            ChangeOnAnotherDevice(shell);
        }

        var holding = shell.Session.WritingAsync(() => release.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        var saving = detail.SaveCommand.PressAsync();
        // Not Settle, which waits for the save.
        Dispatcher.UIThread.RunJobs();
        Assert.True(detail.IsSaving);
        release.Set();
        holding.Finish();
        saving.Finish();
        shell.Settle();

        Assert.Equal(marked ? "Couldn't save: the vault file is read-only."
            : "Not saved. vault.kdbx changed on disk. Review the conflicted copy first.", detail.UsernameField.SaveProblem);
        Assert.Equal(place, save.TranslatePoint(default, shell.Window));
    });

    // A sync tool leaves another device's copy beside the vault and half a file in the vault's place, a change keypaste can't merge.
    private static void ChangeOnAnotherDevice(RenderedShell shell)
    {
        var path = shell.Session.VaultPath!;
        File.Copy(path, Path.Combine(Path.GetDirectoryName(path)!, "vault (conflicted copy 2026-12-13 100000).kdbx"));
        Assert.True(shell.Session.Read(
            vault =>
            {
                shell.Session.ConflictedCopies.Look(vault);
                return shell.Session.ConflictedCopies.Found.Count == 1;
            },
            false));
        var whole = File.ReadAllBytes(path);
        File.WriteAllBytes(path, whole[..(whole.Length / 2)]);
    }

    [Fact]
    public Task A_new_item_typed_before_the_mark_keeps_its_draft_and_is_saved_after_it() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var entries = shell.Shell.EntriesInView!;
        var form = NewItemForm.Open(entries, "typed");

        using (Marked(shell))
        {
            entries.ConfirmAddCommand.Press();
            Assert.Same(form, entries.OpenForm);
            Assert.Equal("typed", form.Title);
            Assert.Null(shell.Session.Read(vault => vault.Find(new EntryName(form.Folder, "typed")), null));
        }

        Look(shell);
        entries.ConfirmAddCommand.Press();
        Assert.Null(entries.OpenForm);
        Assert.Contains(entries.Rows, row => row.Title == "typed");
    });

    /// <summary>Delete on a field of a vault that can't be written opens no question, and takes neither the field nor its item.</summary>
    [Fact]
    public Task Delete_asks_nothing_while_the_vault_is_read_only() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var entries = Select(shell);
        var items = entries.Rows.Count;

        using (Marked(shell))
        {
            PressDeleteOnToken(shell);
            Assert.False(entries.Detail!.IsRemovingField);
            Assert.Equal(items, entries.Rows.Count);
            Assert.Equal("kept", Token(shell));
        }

        Look(shell);
        PressDeleteOnToken(shell);
        Assert.True(entries.Detail!.IsRemovingField);
    });

    /// <summary>
    /// A file marked read-only while a field's delete question is open, or while the deletion it confirmed waits to be saved, refuses the
    /// deletion: the reason is said, the question stays with the keyboard on Cancel, the file is as it was, and Delete works once the mark is off.
    /// </summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public Task A_field_is_not_deleted_once_the_file_is_marked(bool saving, bool noticed) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var entries = Select(shell);
        var detail = entries.Detail!;
        PressDeleteOnToken(shell);
        Assert.True(detail.IsRemovingField, "Delete did not ask");
        var written = File.ReadAllBytes(shell.Session.VaultPath!);
        ReadOnlyMark mark;

        if (saving)
        {
            using (new HeldSave(shell))
            {
                // Not Tap, which waits for the save this keeps waiting.
                shell.Named<Button>("ConfirmDeleteField").Focus(NavigationMethod.Tab);
                shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                Assert.True(detail.IsDeletingField);
                mark = Mark();
                Assert.True(detail.IsRemovingField, "the mark closed the question while its field was being deleted");
            }
        }
        else
        {
            mark = Mark();
            Assert.True(detail.IsRemovingField, "the mark closed the question");
            shell.Tap(shell.Named<Button>("ConfirmDeleteField"));
        }

        using (mark)
        {
            shell.Settle();
            Assert.True(detail.IsRemovingField);
            Assert.False(detail.IsDeletingField);
            Assert.True(shell.Named<Button>("KeepField").IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
            Assert.Equal("Couldn't save: the vault file is read-only.", entries.Error);
            Assert.Null(entries.Notice);
            Assert.Equal("kept", Token(shell));
            Assert.Equal(written, File.ReadAllBytes(shell.Session.VaultPath!));

            shell.Tap(shell.Named<Button>("KeepField"));
            shell.Settle();
            Assert.False(detail.IsRemovingField);
            PressDeleteOnToken(shell);
            Assert.False(detail.IsRemovingField, "Delete asked again in a vault known to be read-only");
        }

        Look(shell);
        PressDeleteOnToken(shell);
        shell.Tap(shell.Named<Button>("ConfirmDeleteField"));
        shell.Settle();
        Assert.False(detail.IsRemovingField);
        Assert.Null(Token(shell));

        // Not Look, which waits for the save this may be kept waiting behind.
        ReadOnlyMark Mark()
        {
            var put = ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!);

            if (noticed)
            {
                shell.SessionClock.Advance(VaultFileWatch.Poll);
                Eventually.Holds(
                    () =>
                    {
                        Dispatcher.UIThread.RunJobs();
                        return detail.IsReadOnlyVault;
                    },
                    TimeSpan.FromSeconds(30),
                    "the watch had not noticed the mark after 30 seconds");
            }

            return put;
        }
    });

    /// <summary>A file marked once a field was replaced or deleted refuses its undo, whether or not the app has seen the mark yet: the field and the file stay as they are, and Undo works once the mark is off.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public Task A_field_is_not_put_back_once_the_file_is_marked(bool replaced, bool noticed) => HeadlessSession.On(() =>
    {
        FakeVaultFilePicker picker = new();
        using var shell = Shell(picker);
        var entries = shell.Shell.EntriesInView!;
        var (item, field) = replaced ? (_certificate, "Private key") : (_item, "Token");
        var found = Held();

        if (replaced)
        {
            picker.KeyFilePath = Path.Combine(Path.GetDirectoryName(shell.Session.VaultPath!)!, "chosen.pem");
            File.WriteAllText(picker.KeyFilePath, DemoKeys.Pem("EC P-256"));
            Finish(SelectCertificate(shell).Fields.Single(row => row.Name == field).ImportKeyCommand!);
        }
        else
        {
            Select(shell);
            PressDeleteOnToken(shell);
            shell.Tap(shell.Named<Button>("ConfirmDeleteField"));
            shell.Settle();
        }

        var left = Held();
        Assert.NotEqual(found, left);
        Assert.True(entries.UndoCommand.CanExecute(null));
        var written = File.ReadAllBytes(shell.Session.VaultPath!);

        using (var mark = ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!))
        {
            if (noticed)
            {
                Look(shell);
                Assert.False(entries.UndoCommand.CanExecute(null));
            }
            else
            {
                Finish(entries.UndoCommand);
                Assert.Equal("Couldn't save: the vault file is read-only.", entries.Error);
            }

            Assert.Equal(left, Held());
            Assert.Equal(written, File.ReadAllBytes(shell.Session.VaultPath!));
            Assert.False(shell.Session.HasUnsaved);
        }

        Look(shell);
        Finish(entries.UndoCommand);
        Assert.Equal(found, Held());

        string? Held() => shell.Session.Read(vault => vault.ReadField(item, field), null);

        void Finish(IAsyncRelayCommand command)
        {
            Assert.True(command.CanExecute(null));
            command.Press();
            Assert.True(RenderedShell.RunUntil(command.ExecutionTask!, TimeSpan.FromSeconds(30)));
            shell.Settle();
        }
    });

    /// <summary>A deletion refused before the window could show it as running still leaves the question open, with the keyboard on Cancel.</summary>
    [Fact]
    public Task A_deletion_refused_at_once_gives_the_keyboard_to_Cancel() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var detail = Select(shell).Detail!;
        PressDeleteOnToken(shell);
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!);
        var cancellation = TestContext.Current.CancellationToken;
        var waited = false;
        shell.Session.WritingChanged += FinishAtOnce;

        shell.Tap(shell.Named<Button>("ConfirmDeleteField"));

        Assert.True(waited, "Delete started no save");
        Assert.True(detail.IsRemovingField);
        Assert.False(detail.IsDeletingField);
        Assert.True(shell.Named<Button>("KeepField").IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
        Assert.DoesNotContain(":focus-visible", shell.Named<Button>("KeepField").Classes);
        Assert.Equal("kept", Token(shell));

        // Raised once the save is queued and before the window waits for it. Saves run in turn, so once the next one runs, this one is over.
        void FinishAtOnce(object? sender, EventArgs e)
        {
            if (waited)
            {
                return;
            }

            waited = true;
            using var over = new ManualResetEventSlim();
            _ = shell.Session.WritingAsync(() =>
            {
                over.Set();
                return true;
            });
            Assert.True(over.Wait(TimeSpan.FromSeconds(20), cancellation), "the refused save had not ended after 20 seconds");
        }
    });

    private static void PressDeleteOnToken(RenderedShell shell)
    {
        shell.Window.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.FieldRow>().Single(row => row.Label == "Token" && row.IsEffectivelyVisible).Focus(NavigationMethod.Tab);
        shell.Window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        shell.Settle();
    }

    private static Task BothWays(DestinationKind place, Func<RenderedShell, ((string Name, ICommand Command, object? With)[] Change, (string Name, ICommand Command, object? With)[] Read)> controls) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Shell.Current = Destinations.Of(place);
        shell.Settle();
        var (change, read) = controls(shell);
        Assert.Equal([], Off(change));
        Assert.Equal([], Off(read));

        using (Marked(shell))
        {
            Assert.Equal(change.Select(control => control.Name), Off(change));
            Assert.Equal([], Off(read));
        }

        Look(shell);
        Assert.Equal([], Off(change));
        Assert.Equal([], Off(read));

        static IEnumerable<string> Off((string Name, ICommand Command, object? With)[] controls) => controls.Where(control => !control.Command.CanExecute(control.With)).Select(control => control.Name);
    });

    private static EntriesViewModel Select(RenderedShell shell)
    {
        var entries = shell.Shell.EntriesInView!;
        entries.Selected = entries.Rows.Single(row => row.Title == _item.Title);
        shell.Settle();
        return entries;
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

    private static RenderedShell Shell(FakeVaultFilePicker? picker = null) => new("keypaste-read-only-", vault =>
    {
        Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, _item.GroupPath, out _));
        vault.CreateEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title, Username = "me", Password = "weak" },
            [new FieldWrite("Token", "kept", Type: FieldType.Secret)], []);
        Assert.True(vault.SetFields(_item, [new FieldWrite("Active", "true", Type: FieldType.Checkbox)]));
        vault.AddEntry(new VaultEntry { Title = _certificate.Title });
        Assert.True(vault.SetFields(_certificate, [new FieldWrite("Certificate", FieldScreensExport.DemoCertificate(_certificate.Title, DateTimeOffset.UtcNow.AddDays(30), _certificate.Title), Type: FieldType.Certificate), new FieldWrite("Private key", DemoKeys.Pem("RSA"), Type: FieldType.PrivateKey)]));
        vault.AddEntry(new VaultEntry { Title = "gone", Password = "p" });
        var gone = new EntryName(string.Empty, "gone");
        vault.RemoveEntry(gone);
        ProjectVariables.Set(vault, "billing", "prod", "STRIPE_KEY", "live");
    }, picker: picker ?? new FakeVaultFilePicker());
}
