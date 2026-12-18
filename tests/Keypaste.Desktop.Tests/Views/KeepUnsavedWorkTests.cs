using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>What was typed is kept unless the person discards it, and each form answers Return and Escape as the keyboard expects.</summary>
[Trait("Level", "UI")]
public sealed class KeepUnsavedWorkTests
{
    /// <summary>A form as a test drives it: whether it is showing, and what makes its confirm able to write.</summary>
    private sealed record Form(Func<bool> IsOpen, Action Fill, bool IsDanger = false, bool Writes = true);

    public static TheoryData<string> ConfirmingForms =>
    [
        "new item", "rotate",
        "new project", "new environment", "paste preview", "replace key", "tag change",
        "restore revision", "import env",
    ];

    /// <summary>A field edited in place, which has no buttons: Return or clicking away keeps it and Esc restores it.</summary>
    public static TheoryData<string> InPlaceEdits => ["add field", "edit"];

    public static TheoryData<string> DangerForms =>
        ["delete item", "remove field", "remove key", "remove attachment", "change access", "delete for good", "empty trash"];

    private static void Seed(Vault vault)
    {
        vault.AddEntry(new VaultEntry { Title = "box", GroupPath = "servers" });
        vault.AddEntry(new VaultEntry { Title = "spare", GroupPath = "other" });
        using var content = new MemoryStream([1, 2, 3]);
        vault.AddAttachment(new EntryName(string.Empty, "github"), "note.txt", content, out _);

        // A revision whose restore changes a project, which is what Restore asks about.
        Assert.True(vault.AddTag(new EntryName(string.Empty, "github"), "env:billing:old"));
        Assert.True(vault.RemoveTags(new EntryName(string.Empty, "github"), ["env:billing:old"]));
    }

    private static Action<Vault> SeedFor(string name) => vault =>
    {
        Seed(vault);

        if (name is "delete item")
        {
            vault.SetRecyclesDeletedEntries(false);
        }
    };

    private static Form Open(RenderedShell shell, string name)
    {
        switch (name)
        {
            case "delete for good":
                var seeding = shell.Show<EntriesViewModel>(DestinationKind.Entries);
                seeding.Selected = seeding.Rows.Single(row => row.Title == "spare");
                seeding.DeleteCommand.Press();
                var purging = shell.Show<TrashViewModel>(DestinationKind.Trash);
                purging.Selected = purging.Rows.Single();
                purging.PurgeCommand.Press();
                return new Form(() => purging.IsConfirmingPurge, () => { }, IsDanger: true);

            case "empty trash":
                var filling = shell.Show<EntriesViewModel>(DestinationKind.Entries);
                filling.Selected = filling.Rows.Single(row => row.Title == "spare");
                filling.DeleteCommand.Press();
                var emptying = shell.Show<TrashViewModel>(DestinationKind.Trash);
                emptying.EmptyCommand.Press();
                return new Form(() => emptying.IsConfirmingEmpty, () => { }, IsDanger: true);

            case "forget recent":
                var settings = shell.Show<SettingsViewModel>(DestinationKind.Settings);
                settings.AskForgetAllCommand.Press();
                return new Form(() => settings.IsConfirmingForgetAll, () => { }, IsDanger: true);

            case "new project":
                var env = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
                env.BeginAddCommand.Press();
                return new Form(() => env.IsAdding, () => env.NewProject = "acme", Writes: false);

            case "new environment":
                var profiling = shell.OpenProject();
                profiling.BeginAddProfileCommand.Press();
                return new Form(() => profiling.IsAddingProfile, () => profiling.NewProfile = "staging", Writes: false);

            case "paste preview":
                var pasting = shell.OpenProject();
                EnvPasting.PreviewAsync(pasting, "STRIPE_KEY=another").GetAwaiter().GetResult();
                return new Form(() => pasting.Paste.IsPreviewing, () => { });

            case "replace key":
                var replacing = shell.OpenProject();
                replacing.BeginReplace(replacing.Variables.Single(row => row.Key == "STRIPE_KEY"));
                return new Form(() => replacing.IsReplacing, () => replacing.ReplacementValue.Type('v'));

            case "remove key":
                var removing = shell.OpenProject();
                removing.BeginRemove(removing.Variables.Single(row => row.Key == "STRIPE_KEY"));
                return new Form(() => removing.IsRemoving, () => { }, IsDanger: true);

            case "import env":
                var importing = shell.OpenProject();
                var file = Path.Combine(Path.GetDirectoryName(shell.Session.VaultPath)!, "import.env");
                File.WriteAllText(file, "IMPORTED_KEY=value\n");
                importing.Folder.ReviewFile(file);
                return new Form(() => importing.Folder.IsReviewingMove, () => { });

            case "change access":
                var accessScreen = shell.Show<SettingsViewModel>(DestinationKind.Settings);
                accessScreen.Section = SettingsSectionChoice.ThisVault;
                var access = accessScreen.Access;
                access.ChangeMethodCommand.Execute(UnlockMethod.Password);
                RenderedShell.Drain();
                foreach (var (field, typed) in new[] { ("CurrentPassword", RenderedShell.Master), ("AccessNewPassword", "a much later password"), ("AccessConfirmPassword", "a much later password") })
                {
                    shell.Named<MaskedInput>(field).Focus();
                    WindowInput.Type(shell.Window, typed);
                }

                access.ReviewCommand.Press();
                Assert.True(access.IsConfirming);
                return new Form(() => access.IsConfirming, () => { }, IsDanger: true);

        }

        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        switch (name)
        {
            case "new item":
                entries.BeginAddCommand.Press();
                return new Form(() => entries.IsAdding, () => entries.NewItem!.Title = "made");
        }

        var pane = shell.OpenPane();
        entries = Assert.IsType<EntriesViewModel>(shell.Shell.Content);

        switch (name)
        {
            case "rotate":
                pane.RotateCommand.Press();
                return new Form(() => pane.IsConfirmingRotate, () => { });

            case "delete item":
                entries.DeleteCommand.Press();
                var deleting = entries;
                return new Form(() => deleting.IsConfirmingDelete, () => { }, IsDanger: true);

            case "add field":
                pane.BeginAddFieldCommand.Press();
                return new Form(() => pane.IsEditingPart, () => pane.EditingRow!.Name = "MADE_KEY");

            case "remove field":
                pane.BeginRemoveField(pane.Fields.Single(row => row.Name == "Region"));
                return new Form(() => pane.IsRemovingField, () => { }, IsDanger: true);

            case "remove attachment":
                pane.Attachments.BeginRemove(pane.Attachments.Rows.Single());
                return new Form(() => pane.Attachments.IsRemoving, () => { }, IsDanger: true);

            case "tag change":
                pane.DraftTag = "env:billing:staging";
                pane.AddTagCommand.Press();
                return new Form(() => pane.IsConfirmingTagChange, () => { });

            case "restore revision":
                pane.History.ToggleCommand.Press();
                RenderedShell.Drain();
                pane.History.Selected = pane.History.Rows[0];
                pane.History.RestoreCommand.Press();
                return new Form(() => pane.History.IsConfirmingRestore, () => { });

            case "edit":
                pane.EditPartCommand.Press(ItemParts.Username);
                return new Form(() => pane.IsEditingPart, () => pane.DraftUsername = "you");

            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, "no such form");
        }
    }

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        shell.Settle();
    }

    private static byte[] VaultBytes(RenderedShell shell) => File.ReadAllBytes(shell.Session.VaultPath!);

    [Theory]
    [MemberData(nameof(ConfirmingForms))]
    [MemberData(nameof(InPlaceEdits))]
    public Task Return_confirms_a_form_and_writes(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: Seed);
        var form = Open(shell, name);
        form.Fill();
        RenderedShell.Drain();
        Assert.True(form.IsOpen());
        var before = VaultBytes(shell);

        Press(shell, PhysicalKey.Enter);

        Assert.False(form.IsOpen(), $"Return left {name} open");

        if (form.Writes)
        {
            Assert.NotEqual(before, VaultBytes(shell));
        }
    });

    [Theory]
    [MemberData(nameof(ConfirmingForms))]
    [MemberData(nameof(DangerForms))]
    [InlineData("forget recent")]
    public Task Every_confirmation_puts_Cancel_first_and_the_action_last(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: SeedFor(name));
        Assert.True(Open(shell, name).IsOpen());
        RenderedShell.Drain();

        ConfirmationButtons.AssertCancelComesFirst(shell.Window);
    });

    [Theory]
    [MemberData(nameof(DangerForms))]
    public Task Return_never_confirms_a_danger_form(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: SeedFor(name));
        var form = Open(shell, name);
        Assert.True(form.IsDanger);
        RenderedShell.Drain();
        var before = VaultBytes(shell);

        Press(shell, PhysicalKey.Enter);

        Assert.Equal(before, VaultBytes(shell));
    });

    [Theory]
    [MemberData(nameof(ConfirmingForms))]
    [MemberData(nameof(InPlaceEdits))]
    [MemberData(nameof(DangerForms))]
    public Task Escape_closes_an_untouched_form_without_asking(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: SeedFor(name));
        var form = Open(shell, name);
        RenderedShell.Drain();
        var before = VaultBytes(shell);

        Press(shell, PhysicalKey.Escape);

        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.False(form.IsOpen(), $"Escape left {name} open");
        Assert.Equal(before, VaultBytes(shell));
    });

    [Theory]
    [InlineData("new item")]
    [InlineData("new project")]
    [InlineData("new environment")]
    public Task Escape_on_a_form_holding_a_draft_asks_first(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: Seed);
        var form = Open(shell, name);
        form.Fill();
        RenderedShell.Drain();

        Press(shell, PhysicalKey.Escape);
        Assert.True(shell.Shell.HasDiscardPrompt, $"Escape did not ask on {name}");
        Assert.True(form.IsOpen());

        Press(shell, PhysicalKey.Escape);
        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.True(form.IsOpen(), "Escape on the question should keep the draft");

        Press(shell, PhysicalKey.Escape);
        shell.Shell.ConfirmDiscardCommand.Press();
        RenderedShell.Drain();
        Assert.False(form.IsOpen());
    });

    /// <summary>Esc on a field edited in place restores what the item holds without asking, since the item itself loses nothing, and writes nothing.</summary>
    [Theory]
    [MemberData(nameof(InPlaceEdits))]
    public Task Escape_on_an_edit_in_place_restores_it_without_asking(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: Seed);
        var form = Open(shell, name);
        form.Fill();
        RenderedShell.Drain();
        var before = VaultBytes(shell);

        Press(shell, PhysicalKey.Escape);

        Assert.False(shell.Shell.HasDiscardPrompt, $"Escape asked on {name}");
        Assert.False(form.IsOpen(), $"Escape left {name} open");
        Assert.Equal(before, VaultBytes(shell));
    });

    /// <summary>Esc in a stored secret's editor restores it: the edit ends and the characters typed are zeroed, nothing written.</summary>
    [Fact]
    public Task Escape_in_a_secret_editor_zeroes_it_and_restores_the_field() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: Seed);
        var editor = shell.OpenEditor("ReplacementPassword");
        var pane = Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!;
        var before = VaultBytes(shell);
        WindowInput.Type(shell.Window, "typed");
        Assert.Equal(RenderedShell.Current.Length + 5, editor.Sink!.Length);

        Press(shell, PhysicalKey.Escape);

        Assert.True(pane.NewPassword.IsZeroed, "the restored edit left its characters in the buffer");
        Assert.False(pane.IsEditingPart);
        Assert.Equal(before, VaultBytes(shell));
    });

    [Theory]
    [InlineData("replace key", "ReplacementEnvValue")]
    public Task Escape_in_a_masked_field_clears_it_and_reaches_the_form(string name, string field) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: Seed);
        var form = Open(shell, name);
        RenderedShell.Drain();
        var masked = shell.Named<MaskedInput>(field);
        masked.Focus();
        WindowInput.Type(shell.Window, "typed");
        Assert.Equal(5, masked.MaskedLength);

        Press(shell, PhysicalKey.Escape);

        Assert.Equal(0, masked.MaskedLength);
        Assert.False(form.IsOpen());
    });

    [Fact]
    public Task The_share_dialog_has_Cancel_and_answers_Return_and_Escape() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        TestAccount.SignIn(shell.Home);
        shell.Shell.ShareCommand.Press(new EntryName(string.Empty, "github"));
        RenderedShell.Drain();
        var dialog = shell.Named<SheetBox>("ShareDialog");
        Assert.Same(shell.Shell.Share!.CreateCommand, FormKeys.GetConfirm(dialog));

        shell.Named<TextBox>("Recipient").Text = "someone";
        RenderedShell.Drain();
        Press(shell, PhysicalKey.Escape);
        Assert.Equal("Discard this share link?", shell.Shell.DiscardPrompt);
        shell.Shell.KeepDraftCommand.Press();
        Assert.True(shell.Shell.HasShare);
        Assert.Equal("someone", shell.Shell.Share!.Recipient);

        shell.Named<Button>("CancelShare").Command!.Press();
        RenderedShell.Drain();
        Assert.False(shell.Shell.HasShare);

        shell.Shell.ShareCommand.Press(new EntryName(string.Empty, "github"));
        RenderedShell.Drain();
        Press(shell, PhysicalKey.Escape);
        Assert.False(shell.Shell.HasShare);
    });

    /// <summary>Signed out, Return sends the sign-in link once an address is typed, and Escape closes the sheet, which holds no draft.</summary>
    [Fact]
    public Task The_signed_out_share_sheet_answers_Return_with_Send_and_Escape_with_Cancel() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.Shell.ShareCommand.Press(new EntryName(string.Empty, "github"));
        RenderedShell.Drain();
        var dialog = shell.Named<SheetBox>("ShareDialog");
        var signIn = shell.Shell.Share!.SignIn!;
        Assert.Same(signIn.SendCommand, FormKeys.GetConfirm(dialog));
        Assert.True(shell.Named<Button>("CancelSignIn").IsEffectivelyVisible);

        Press(shell, PhysicalKey.Escape);
        Assert.False(shell.Shell.HasShare);
        Assert.Null(shell.Shell.DiscardPrompt);
    });

    [Fact]
    public Task Changing_place_keeps_a_draft_after_Cancel_and_loses_it_after_Discard() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddCommand.Press();
        entries.NewItem!.Title = "half typed";
        RenderedShell.Drain();

        shell.Shell.Current = Destinations.Of(DestinationKind.Settings);
        RenderedShell.Drain();
        Assert.Equal("Discard this new item?", shell.Shell.DiscardPrompt);
        Assert.Same(entries, shell.Shell.Content);
        Assert.Same(shell.Named<Button>("KeepDraft"), shell.Window.FocusManager?.GetFocusedElement());

        // Return on the question takes its focused Cancel, never Discard.
        Press(shell, PhysicalKey.Enter);
        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.Equal(DestinationKind.Entries, shell.Shell.Current.Kind);
        Assert.Equal("half typed", entries.NewItem!.Title);

        shell.Shell.Current = Destinations.Of(DestinationKind.Settings);
        shell.Shell.ConfirmDiscardCommand.Press();
        RenderedShell.Drain();
        Assert.Equal(DestinationKind.Settings, shell.Shell.Current.Kind);
        Assert.Null(entries.NewItem);
    });

    [Fact]
    public Task The_template_grid_and_a_presets_untouched_form_change_place_without_asking_and_a_typed_preset_field_asks() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.ChooseTemplateCommand.Press();
        RenderedShell.Drain();

        shell.Shell.Current = Destinations.Of(DestinationKind.Settings);
        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.Null(entries.NewItem);

        entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.ChooseTemplateCommand.Press();
        entries.NewItem!.ChooseTemplateCommand.Press(ItemTemplate.Card);
        RenderedShell.Drain();

        shell.Shell.Current = Destinations.Of(DestinationKind.Settings);
        Assert.False(shell.Shell.HasDiscardPrompt);

        entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddOfKindCommand.Press(ItemTemplate.Card);
        entries.NewItem!.CustomFields[0].Value = "M Okafor";
        RenderedShell.Drain();

        shell.Shell.Current = Destinations.Of(DestinationKind.Settings);
        Assert.Equal("Discard this new item?", shell.Shell.DiscardPrompt);
    });

    [Fact]
    public Task An_untouched_form_changes_place_without_asking() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.Show<EntriesViewModel>(DestinationKind.Entries).BeginAddCommand.Press();

        shell.Shell.Current = Destinations.Of(DestinationKind.Settings);

        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.Equal(DestinationKind.Settings, shell.Shell.Current.Kind);
    });

    [Fact]
    public Task A_new_stage_not_saved_is_asked_about_on_leaving_and_kept_on_Cancel() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var project = shell.OpenProject();
        Assert.Null(project.UnsavedDraft);

        project.BeginAddProfileCommand.Press();
        project.NewProfile = "qa";
        Assert.Equal("this new stage", project.UnsavedDraft);

        var settings = Destinations.All.First(place => place.Shortcut > 0 && place.Kind == DestinationKind.Settings);
        Assert.True(shell.Shell.GoTo(settings.Shortcut));

        Assert.True(shell.Shell.HasDiscardPrompt);
        Assert.Equal(DestinationKind.EnvSets, shell.Shell.Current.Kind);
        shell.Shell.KeepDraftCommand.Press();
        Assert.Equal("qa", project.NewProfile);
    });

    // Only a vault with no Trash asks, and what its question costs is named on the button.
    [Theory]
    [InlineData("delete item")]
    public Task A_delete_with_no_Trash_says_for_good_on_its_button(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: SeedFor(name));
        Open(shell, name);
        RenderedShell.Drain();

        var danger = shell.Window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && button.Classes.Contains("danger"));

        Assert.Equal("Delete for good", danger.Content);
    });

    [Fact]
    public Task Choosing_another_project_asks_before_discarding_and_Cancel_keeps_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: vault => ProjectVariables.Set(vault, "shop", "SHOP_KEY", "value"));
        var project = shell.OpenProject();
        RenderedShell.Drain();
        project.BeginAddProfileCommand.Press();
        project.NewProfile = "qa";

        shell.Shell.OpenProjectCommand.Press("shop");
        RenderedShell.Drain();

        Assert.Equal("Discard this new stage?", shell.Shell.DiscardPrompt);
        Assert.Same(project, Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject);

        shell.Shell.KeepDraftCommand.Press();
        RenderedShell.Drain();

        Assert.Same(project, Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject);
        Assert.Equal("qa", project.NewProfile);

        shell.Shell.OpenProjectCommand.Press("shop");
        RenderedShell.Drain();
        shell.Shell.ConfirmDiscardCommand.Press();
        RenderedShell.Drain();

        Assert.Equal("shop", Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject?.Name);
    });

    /// <summary>A shortcut leaves as the sidebar does: it keeps a field edited in place and goes, and asks first about a form's draft it would lose.</summary>
    [Fact]
    public Task A_shortcut_asks_as_the_sidebar_does() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var pane = shell.OpenPane();
        pane.EditPartCommand.Press(ItemParts.Username);
        pane.DraftUsername = "half typed";

        var settings = Destinations.All.First(place => place.Shortcut > 0 && place.Kind != DestinationKind.Entries);
        Assert.True(shell.Shell.GoTo(settings.Shortcut));
        shell.Settle();

        Assert.False(shell.Shell.HasDiscardPrompt, "a shortcut asked about an edit that leaving keeps");
        Assert.Equal(settings.Kind, shell.Shell.Current.Kind);
        Assert.Equal("half typed", shell.Session.Unlocked!.Find(new EntryName(string.Empty, "github"))!.Username);

        pane = shell.OpenPane();
        pane.BeginSetTotpCommand.Press();
        pane.NewTotp.Type('t');
        RenderedShell.Drain();
        Assert.True(shell.Shell.GoTo(settings.Shortcut));

        Assert.True(shell.Shell.HasDiscardPrompt, "a shortcut left a form's draft without asking");
        Assert.Equal(DestinationKind.Entries, shell.Shell.Current.Kind);
        shell.Shell.KeepDraftCommand.Press();
        Assert.True(pane.NewTotp.HasValue, "Keep lost the draft");
    });

    [Fact]
    public Task A_sidebar_row_comes_back_after_Cancel() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddCommand.Press();
        entries.NewItem!.Title = "half typed";
        RenderedShell.Drain();
        var chosen = shell.Shell.SelectedSidebarRow;

        shell.Named<ListBox>("Nav").SelectedItem = shell.Shell.Place(ItemPlace.Trash);
        RenderedShell.Drain();
        Assert.True(shell.Shell.HasDiscardPrompt);

        shell.Shell.KeepDraftCommand.Press();
        RenderedShell.Drain();
        Assert.Equal(chosen, shell.Named<ListBox>("Nav").SelectedItem);
        Assert.IsType<EntriesViewModel>(shell.Shell.Content);
    });

    [Fact]
    public Task Find_elsewhere_asks_and_Cancel_stays_where_the_draft_is() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        projects.BeginAddCommand.Press();
        projects.NewProject = "half-typed";

        shell.Shell.FocusSearch();
        Assert.Equal("Discard this new project?", shell.Shell.DiscardPrompt);
        shell.Shell.KeepDraftCommand.Press();
        Assert.Same(projects, shell.Shell.Content);
        Assert.Equal("half-typed", projects.NewProject);

        shell.Shell.FocusSearch();
        shell.Shell.ConfirmDiscardCommand.Press();
        Assert.Equal(DestinationKind.Entries, shell.Shell.Current.Kind);
        RenderedShell.Drain();
        Assert.True(shell.Named<TextBox>("TitleSearch").IsFocused);
    });

    [Fact]
    public Task Choosing_a_row_asks_before_losing_a_new_item() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var row = entries.Rows.Single(candidate => candidate.Title == "github");
        entries.BeginAddCommand.Press();
        entries.NewItem!.Title = "half typed";

        entries.Selected = row;
        Assert.True(shell.Shell.HasDiscardPrompt);
        shell.Shell.KeepDraftCommand.Press();
        Assert.Equal("half typed", entries.NewItem!.Title);

        entries.Selected = row;
        shell.Shell.ConfirmDiscardCommand.Press();
        Assert.False(entries.IsAdding);
        Assert.Same(row, entries.Selected);
    });

    [Fact]
    public Task A_lock_discards_a_draft_without_asking() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddCommand.Press();
        entries.NewItem!.Title = "half typed";

        shell.PressLock();

        Assert.True(shell.IsLocked);
        Assert.Null(entries.NewItem);
    });

    [Theory]
    [InlineData("NewItemTitleProblem", "That is not a name")]
    [InlineData("NewItemKeyNameProblem", "Name the key as a project reads it")]
    [InlineData("NewItemTagProblem", "")]
    [InlineData("TitleProblem", "That is not a name")]
    public Task An_error_appears_under_its_field_as_it_is_typed(string error, string says) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        string field;

        switch (error)
        {
            case "TitleProblem":
                var editing = shell.OpenPane();
                editing.EditPartCommand.Press(ItemParts.Title);
                field = "DraftTitle";
                RenderedShell.Drain();
                Assert.False(shell.Named<TextBlock>(error).IsEffectivelyVisible);
                editing.DraftTitle = "a/b";
                break;

            default:
                var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
                entries.BeginAddOfKindCommand.Press(ItemTemplate.ApiKey);
                var form = entries.NewItem!;
                form.AddFieldCommand.Execute(NewItemField.Tags);
                RenderedShell.Drain();
                Assert.False(shell.Named<TextBlock>(error).IsEffectivelyVisible);
                field = error switch { "NewItemTitleProblem" => "NewItemTitle", "NewItemKeyNameProblem" => "NewItemKeyName", _ => "NewItemTag" };

                if (error == "NewItemTitleProblem")
                {
                    form.Title = "a/b";
                }
                else if (error == "NewItemKeyNameProblem")
                {
                    form.KeyName = "lower case";
                }
                else
                {
                    form.DraftTag = "a,b";
                }

                break;
        }

        RenderedShell.Drain();
        var shown = shell.Named<TextBlock>(error);
        Assert.True(shown.IsEffectivelyVisible);
        Assert.Contains(says, shown.Text, StringComparison.Ordinal);

        var input = shell.Window.GetVisualDescendants().OfType<Control>()
            .Single(control => control.Name == field || (control is TextBox && AutomationProperties.GetName(control) == field));
        Assert.True(shown.TranslatePoint(default, shell.Window)!.Value.Y > input.TranslatePoint(default, shell.Window)!.Value.Y);
    });
}
