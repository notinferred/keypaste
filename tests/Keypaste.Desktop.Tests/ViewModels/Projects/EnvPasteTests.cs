using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>
/// The last row of a stage's variables: a Name typed in capitals, a masked Value and a Type, added at once as the variable's own item, and a
/// paste previewed by name and written only on Save, only where core plans it; no value typed or pasted is drawn, published or
/// kept once it is done with (T-22).
/// </summary>
[Trait("Level", "UI")]
public sealed class EnvPasteTests : IDisposable
{
    private const string _devValue = "dev-db-sentinel-31f0";
    private const string _typedValue = "typed-value-sentinel-8a2c";
    private const string _pastedValue = "pasted-value-sentinel-55d1";

    private readonly TempVault _fixture = new();
    private readonly AppVaultSession _session;
    private readonly FakeClipboard _clipboard = new();
    private readonly ClipboardCountdown _countdown;

    public EnvPasteTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            ProjectVariables.Set(vault, "acme-api", "DATABASE_URL", _devValue);
            vault.Save();
        }

        _countdown = new ClipboardCountdown(_clipboard, new ManualClock(AppClock.Start));
        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }

    public void Dispose()
    {
        _session.Dispose();
        _countdown.Dispose();
        _fixture.Dispose();
    }

    /// <summary>A name becomes one as it is typed, so nothing typed is ever refused and nothing shows an error while typing.</summary>
    [Theory]
    [InlineData("api key", "API_KEY")]
    [InlineData("stripe-secret", "STRIPE_SECRET")]
    [InlineData("1password", "_1PASSWORD")]
    [InlineData("db.url!", "DBURL")]
    [InlineData("café", "CAF")]
    [InlineData("", "")]
    public void A_typed_name_is_normalized_and_Save_waits_for_a_usable_one(string typed, string name)
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var paste = Open(screen).Paste;

        paste.NewName = typed;

        Assert.Equal(name, paste.NewName);
        Assert.Equal(name.Length > 0, paste.SaveNewCommand.CanExecute(null));
        Assert.Null(paste.NewProblem);
    }

    [Fact]
    public void Typing_at_the_start_keeps_a_digit_off_the_front_and_the_name_within_a_fields_length()
    {
        Assert.Equal("_9", EnvNameTyping.Inserted("ABC", 0, "9"));
        Assert.Equal("9", EnvNameTyping.Inserted("ABC", 3, "9"));
        Assert.Equal(string.Empty, EnvNameTyping.Inserted(new string('A', EnvNameTyping.MostLength), 0, "B"));
        Assert.Equal("_", EnvNameTyping.Inserted("A", 1, " "));
    }

    /// <summary>The type chosen in the add row is stored on the variable's own item, unguessed, and the next variable's is guessed again.</summary>
    [Fact]
    public void Save_stores_the_type_chosen_in_the_add_row()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        EnvPasting.Fill(project, "MAINTENANCE=true");
        Choose(project.Paste.NewType.TypeChooser, FieldType.Checkbox);
        Assert.Equal((FieldType.Checkbox, false), (project.Paste.NewType.Type, project.Paste.NewType.IsTypeGuessed));

        project.Paste.SaveNewCommand.Press();

        Assert.Null(screen.Error);
        var field = Assert.Single(_session.Unlocked!.Fields(EnvStore.VariableItem("acme-api", "MAINTENANCE"))!);
        Assert.Equal((FieldType.Checkbox, false), (field.Type, field.IsTypeGuessed));
        Assert.True(project.Paste.NewType.IsTypeGuessed);
    }

    /// <summary>
    /// A pasted line shows its guessed type on its chip, and Link to, offered where one other item holds its value, starts ticked and makes the line a
    /// Reference; unticked, it is copied as its guessed type again.
    /// </summary>
    [Fact]
    public async Task A_pasted_line_shows_its_guessed_type_and_Link_to_starts_ticked_as_a_reference()
    {
        var mail = new EntryName("services", "Mail");
        _session.Unlocked!.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Password = _pastedValue });
        _session.Unlocked.Save();
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        _clipboard.Plant($"SMTP_PASSWORD={_pastedValue}\nDEBUG=true\n");
        await project.Paste.PasteCommand.ExecuteAsync(null);
        Assert.True(project.Paste.IsPreviewing, screen.Error);

        var smtp = project.Paste.Rows.Single(row => row.Key == "SMTP_PASSWORD");
        Assert.Equal(("Link to Mail · password", true, FieldType.Reference), (smtp.LinkLabel, smtp.IsLinked, smtp.Type));
        Assert.Equal(("Reference", false), (smtp.Chip!.TypeName, smtp.Chip.IsTypeGuessed));
        var debug = project.Paste.Rows.Single(row => row.Key == "DEBUG");
        Assert.Equal(("Checkbox", true, false), (debug.Chip!.TypeName, debug.Chip.IsTypeGuessed, debug.HasLink));
        Assert.DoesNotContain(debug.TypeMenu!.Options, option => option.Type == FieldType.Reference && option.IsOffered);
        Assert.Contains(smtp.TypeMenu!.Options, option => option.Type == FieldType.Reference && option.IsOffered && option.IsChosen);

        smtp.ToggleLink!.Execute(null);
        smtp = project.Paste.Rows.Single(row => row.Key == "SMTP_PASSWORD");
        Assert.Equal(("Secret", true, false), (smtp.Chip!.TypeName, smtp.Chip.IsTypeGuessed, smtp.IsLinked));

        smtp.ToggleLink!.Execute(null);
        await project.Paste.ConfirmCommand.ExecuteAsync(null);

        Assert.Null(screen.Error);
        var item = EnvStore.VariableItem("acme-api", "SMTP_PASSWORD");
        Assert.Equal(FieldReferences.To(mail with { Uuid = _session.Unlocked.EntryUuid(mail) }, "password"), _session.Unlocked.ReadField(item, "SMTP_PASSWORD"));
        Assert.Equal(FieldType.Reference, _session.Unlocked.TypeOfCustom(item, "SMTP_PASSWORD"));
        Assert.True(project.Paste.IsZeroed);
    }

    /// <summary>A type chosen from a line's chip is the one written, no longer marked guessed; choosing Reference links the line, another type unlinks it.</summary>
    [Fact]
    public async Task A_type_chosen_on_a_pasted_line_is_written_unguessed_and_Reference_links_it()
    {
        _session.Unlocked!.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Password = _pastedValue });
        _session.Unlocked.Save();
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        _clipboard.Plant($"NEWSLETTER_LIST_ID=list-demo-77\nSMTP_PASSWORD={_pastedValue}\n");
        await project.Paste.PasteCommand.ExecuteAsync(null);
        var list = project.Paste.Rows.Single(row => row.Key == "NEWSLETTER_LIST_ID");
        Assert.True(list.TypeGuessed);

        list.TypeMenu!.Options.Single(option => option.Type == FieldType.Text).Command.Execute(list.TypeMenu.Options.Single(option => option.Type == FieldType.Text));
        list = project.Paste.Rows.Single(row => row.Key == "NEWSLETTER_LIST_ID");
        Assert.Equal((FieldType.Text, false, "Text", false), (list.Type, list.TypeGuessed, list.Chip!.TypeName, list.Chip.IsTypeGuessed));
        Assert.Contains(list.TypeMenu!.Options, option => option.Type == FieldType.Text && option.IsChosen && !option.IsGuessed);

        // Secret on a linked line copies it as a Secret; Reference from the menu links it again.
        var smtp = project.Paste.Rows.Single(row => row.Key == "SMTP_PASSWORD");
        var secret = smtp.TypeMenu!.Options.Single(option => option.Type == FieldType.Secret);
        secret.Command.Execute(secret);
        smtp = project.Paste.Rows.Single(row => row.Key == "SMTP_PASSWORD");
        Assert.Equal((false, FieldType.Secret, false), (smtp.IsLinked, smtp.Type, smtp.TypeGuessed));
        var reference = smtp.TypeMenu!.Options.Single(option => option.Type == FieldType.Reference);
        reference.Command.Execute(reference);
        smtp = project.Paste.Rows.Single(row => row.Key == "SMTP_PASSWORD");
        Assert.Equal((true, FieldType.Reference), (smtp.IsLinked, smtp.Type));
        secret = smtp.TypeMenu!.Options.Single(option => option.Type == FieldType.Secret);
        secret.Command.Execute(secret);

        await project.Paste.ConfirmCommand.ExecuteAsync(null);

        Assert.Null(screen.Error);
        var listField = Assert.Single(_session.Unlocked.Fields(EnvStore.VariableItem("acme-api", "NEWSLETTER_LIST_ID"))!);
        Assert.Equal((FieldType.Text, false), (listField.Type, listField.IsTypeGuessed));
        var smtpItem = EnvStore.VariableItem("acme-api", "SMTP_PASSWORD");
        Assert.Equal(_pastedValue, _session.Unlocked.ReadField(smtpItem, "SMTP_PASSWORD"));
        var smtpField = Assert.Single(_session.Unlocked.Fields(smtpItem)!);
        Assert.Equal((FieldType.Secret, false), (smtpField.Type, smtpField.IsTypeGuessed));
    }

    /// <summary>A type the value does not fit refuses its line and says why, and its chip stays, so another type can be chosen.</summary>
    [Fact]
    public async Task A_chosen_type_the_value_does_not_fit_refuses_the_line_and_keeps_its_chip()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        _clipboard.Plant("NODE_ENV=production\n");
        await project.Paste.PasteCommand.ExecuteAsync(null);
        var row = project.Paste.Rows.Single();
        var checkbox = row.TypeMenu!.Options.Single(option => option.Type == FieldType.Checkbox);
        checkbox.Command.Execute(checkbox);

        row = project.Paste.Rows.Single();
        Assert.True(row.IsRefused);
        Assert.Equal(("Checkbox", false), (row.Chip!.TypeName, row.Chip.IsTypeGuessed));
        var text = row.TypeMenu!.Options.Single(option => option.Type == FieldType.Text);
        text.Command.Execute(text);
        Assert.False(project.Paste.Rows.Single().IsRefused);
    }

    /// <summary>Import as variables previews an item's .env text as a paste is previewed, and saves it on Save.</summary>
    [Fact]
    public async Task Import_as_variables_previews_an_items_dotenv_text_and_saves_it()
    {
        var notes = new EntryName("notes", "Env");
        _session.Unlocked!.AddEntry(new VaultEntry { GroupPath = "notes", Title = "Env", Notes = $"FROM_ITEM={_pastedValue}\n" });
        _session.Unlocked.Save();
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        project.Paste.ImportFrom(notes, _session);

        Assert.True(project.Paste.IsPreviewing);
        Assert.Equal(["FROM_ITEM"], project.Paste.Rows.Select(row => row.Key));
        AssertNoValue(project.Paste);
        await project.Paste.ConfirmCommand.ExecuteAsync(null);

        Assert.Null(screen.Error);
        Assert.Equal(_pastedValue, _session.Unlocked.ReadField(EnvStore.VariableItem("acme-api", "FROM_ITEM"), "FROM_ITEM"));
    }

    /// <summary>Import as variables takes an item only from the project's own vault; one from another vault is refused and nothing is previewed.</summary>
    [Fact]
    public void Import_as_variables_refuses_an_item_from_another_vault()
    {
        using var other = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home);
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        project.Paste.ImportFrom(new EntryName("notes", "Env"), other);

        Assert.False(project.Paste.IsPreviewing);
        Assert.Contains("is in another vault than acme-api", screen.Error, StringComparison.Ordinal);
    }

    /// <summary>A new name on the stage's own item changes nothing else, so Save adds it at once and the row is ready for the next.</summary>
    [Fact]
    public void Save_adds_a_new_variable_at_once_on_the_stages_home_and_empties_the_row()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        var focus = project.Paste.FocusRequests;
        EnvPasting.Fill(project, "API_TOKEN=" + _typedValue);
        Assert.Equal("this new variable", project.Paste.Draft());

        project.Paste.SaveNewCommand.Press();

        Assert.False(project.Paste.IsPreviewing);
        Assert.Null(screen.Error);
        Assert.Equal("Saved API_TOKEN in dev.", screen.Notice);
        Assert.Equal(_typedValue, _session.Unlocked!.ReadField(EnvStore.VariableItem("acme-api", "API_TOKEN"), "API_TOKEN"));
        Assert.Contains("API_TOKEN", project.Variables.Select(row => row.Key));
        Assert.Equal(string.Empty, project.Paste.NewName);
        Assert.True(project.Paste.IsZeroed);
        Assert.Null(project.Paste.Draft());
        Assert.Equal(focus + 1, project.Paste.FocusRequests);
    }

    /// <summary>A name the stage holds already replaces its value, which is asked first; Cancel writes nothing.</summary>
    [Fact]
    public void Save_on_a_name_the_stage_holds_previews_the_replacement_and_Cancel_writes_nothing()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        var before = File.ReadAllBytes(_fixture.Path_);

        EnvPasting.Fill(project, "DATABASE_URL=" + _typedValue);
        project.Paste.SaveNewCommand.Press();

        Assert.True(project.Paste.IsPreviewing);
        var row = Assert.Single(project.Paste.Rows);
        Assert.Equal(("DATABASE_URL", "replaces the current value", true, "DATABASE_URL, field on acme-api, stage dev"), (row.Key, row.Status, row.IsTicked, row.Spoken));
        Assert.Equal(("Replace in dev", "Into acme-api. Nothing is saved until you replace it."), (project.Paste.ReviewTitle, project.Paste.ReviewSub));
        Assert.Equal("Replace 1", project.Paste.SaveLabel);
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));

        // What was typed is still in the row, until the row is closed.
        project.Paste.CancelCommand.Execute(null);
        Assert.False(project.Paste.IsPreviewing);
        Assert.Equal(("DATABASE_URL", _typedValue.Length), (project.Paste.NewName, project.Paste.NewValue.MaskedLength));
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
        project.Paste.CloseAddRowCommand.Execute(null);
        Assert.True(project.Paste.IsZeroed);
    }

    /// <summary>A line left out is not written, whatever it would have done; its tick takes it in again, and nothing ticked leaves nothing to save.</summary>
    [Fact]
    public async Task A_line_left_out_of_the_review_is_not_written()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        _clipboard.Plant($"DATABASE_URL={_pastedValue}\nNEW_TOKEN={_pastedValue}\nOTHER=1\n");
        await project.Paste.PasteCommand.ExecuteAsync(null);
        Assert.Equal("Add 2, replace 1", project.Paste.SaveLabel);
        var lines = project.Paste.Lines;

        Toggle("DATABASE_URL");
        Toggle("OTHER");
        Assert.Equal("Add 1", project.Paste.SaveLabel);
        Assert.Equal([("DATABASE_URL", false), ("NEW_TOKEN", true), ("OTHER", false)], project.Paste.Rows.Select(row => (row.Key, row.IsTicked)));
        Toggle("NEW_TOKEN");
        Assert.False(project.Paste.ConfirmCommand.CanExecute(null));
        Toggle("NEW_TOKEN");
        Assert.Same(lines, project.Paste.Lines);

        await project.Paste.ConfirmCommand.ExecuteAsync(null);

        Assert.Null(screen.Error);
        Assert.Equal("Saved 1 variable in dev.", screen.Notice);
        Assert.Equal(_devValue, _session.Unlocked!.ReadField(ProjectVariables.Home("acme-api"), "DATABASE_URL"));
        Assert.Equal(_pastedValue, _session.Unlocked.ReadField(EnvStore.VariableItem("acme-api", "NEW_TOKEN"), "NEW_TOKEN"));
        Assert.Null(_session.Unlocked.Fields(EnvStore.VariableItem("acme-api", "OTHER")));
        Assert.True(project.Paste.IsZeroed);

        void Toggle(string key) => project.Paste.Rows.Single(row => row.Key == key).Toggle!.Execute(null);
    }

    /// <summary>The review names the stage and the project, and an unchanged or refused line steps back with no tick to set.</summary>
    [Fact]
    public async Task The_review_names_the_stage_and_project_and_quiets_a_line_that_writes_nothing()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        _clipboard.Plant($"DATABASE_URL={_devValue}\nNEW_TOKEN={_pastedValue}\nkpxc_note=refused\n");
        await project.Paste.PasteCommand.ExecuteAsync(null);

        Assert.Equal(("Paste into dev", "Into acme-api. Nothing is saved until you add them."), (project.Paste.ReviewTitle, project.Paste.ReviewSub));
        Assert.Equal([true, false, true], project.Paste.Rows.Select(row => row.IsQuiet));
        Assert.Equal([false, true, false], project.Paste.Rows.Select(row => row.Toggle!.CanExecute(null)));
    }

    /// <summary>The type the row shows is the type saved: a name that reads as a secret stays hidden, whatever the value looks like.</summary>
    [Fact]
    public void A_typed_variable_is_never_saved_in_the_clear_when_the_row_said_hidden()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        project.Paste.NewName = "API_TOKEN";
        Assert.Equal((FieldType.Secret, true), (project.Paste.NewType.Type, project.Paste.NewType.IsTypeGuessed));
        EnvPasting.Fill(project, "API_TOKEN=true");
        Assert.Equal("Starts hidden once you leave the row.", project.Paste.NewHelp);
        Choose(project.Paste.NewType.TypeChooser, FieldType.Text);
        Assert.Equal("Paste NAME=value lines to add several.", project.Paste.NewHelp);
        project.Paste.CloseAddRowCommand.Execute(null);
        EnvPasting.Fill(project, "API_TOKEN=true");

        project.Paste.SaveNewCommand.Press();

        Assert.Null(screen.Error);
        var field = Assert.Single(_session.Unlocked!.Fields(EnvStore.VariableItem("acme-api", "API_TOKEN"))!);
        Assert.True(FieldTypes.Of(field.Type!.Value).StartsHidden, $"saved as {field.Type}");
    }

    /// <summary>A variable typed and not saved is asked about before another stage or another variable takes its place, and Keep editing keeps it.</summary>
    [Fact]
    public void A_typed_variable_is_asked_about_before_it_is_lost()
    {
        ProjectVariables.Set(_session.Unlocked!, "acme-api", "staging", "PORT", "8080");
        _session.Unlocked!.Save();
        List<string> asked = [];
        Action? discard = null;
        using var screen = new EnvSetsViewModel(_session, _countdown, connections: new() { AskDiscard = (held, go, _) => { asked.Add(held); discard = go; } });
        var project = Open(screen);
        EnvPasting.Fill(project, "API_TOKEN=" + _typedValue);

        project.Columns.Single(column => column.DisplayName == "staging").Select.Press();

        Assert.Equal(["this new variable"], asked);
        Assert.Equal(("dev", "API_TOKEN"), (project.SelectedProfile, project.Paste.NewName));
        discard!();
        Assert.Equal(("staging", string.Empty), (project.SelectedProfile, project.Paste.NewName));
        Assert.True(project.Paste.IsZeroed);
    }

    [Fact]
    public void Cancel_and_Escape_forget_the_name_and_the_value()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        var paste = project.Paste;
        EnvPasting.Fill(project, "API_TOKEN=" + _typedValue);
        paste.CloseAddRowCommand.Execute(null);

        Assert.Equal(string.Empty, paste.NewName);
        Assert.False(paste.NewValue.HasValue);
        Assert.True(paste.IsZeroed);
    }

    [Fact]
    public async Task A_pasted_dotenv_is_previewed_by_name_and_written_only_on_Save()
    {
        _clipboard.Plant($"DATABASE_URL={_devValue}\nNEW_TOKEN={_pastedValue}\nREPLACED_LATER=x\nlower_case=y\n");
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        var before = File.ReadAllBytes(_fixture.Path_);

        await project.Paste.PasteCommand.ExecuteAsync(null);

        Assert.True(project.Paste.IsPreviewing);
        Assert.Equal(["DATABASE_URL", "NEW_TOKEN", "REPLACED_LATER", "lower_case"], project.Paste.Rows.Select(row => row.Key));
        Assert.Equal(["unchanged", "new", "new", "new"], project.Paste.Rows.Select(row => row.Change));
        Assert.Equal("Add 3", project.Paste.SaveLabel);
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
        AssertNoValue(project.Paste);

        project.Paste.ConfirmCommand.Press();

        Assert.Null(screen.Error);
        Assert.Equal("Saved 3 variables in dev.", screen.Notice);
        Assert.False(project.Paste.IsPreviewing);
        Assert.True(project.Paste.IsZeroed);
        Assert.Equal(_pastedValue, _session.Unlocked!.ReadField(EnvStore.VariableItem("acme-api", "NEW_TOKEN"), "NEW_TOKEN"));
        Assert.Equal("y", _session.Unlocked.ReadField(EnvStore.VariableItem("acme-api", "lower_case"), "lower_case"));
        Assert.Equal(["DATABASE_URL", "NEW_TOKEN", "REPLACED_LATER", "lower_case"], project.Variables.Select(row => row.Key));
    }

    /// <summary>The review names the item and stage each variable is written to, so the field a reference will resolve to is visible before saving.</summary>
    [Fact]
    public async Task The_review_names_the_item_and_stage_each_variable_goes_to()
    {
        var stripe = new EntryName("services", "Stripe");
        _session.Unlocked!.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = "login" });
        Assert.True(_session.Unlocked.SetFields(stripe, [new FieldWrite("STRIPE_KEY", "old")]));
        Assert.True(_session.Unlocked.AddTag(stripe, "env:acme-api"));
        _session.Unlocked.Save();
        _clipboard.Plant($"STRIPE_KEY={_pastedValue}\nNEW_TOKEN={_pastedValue}\nkpxc_note=refused\n");
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        await project.Paste.PasteCommand.ExecuteAsync(null);

        Assert.Equal(["STRIPE_KEY", "NEW_TOKEN", "kpxc_note"], project.Paste.Rows.Select(row => row.Key));
        Assert.Equal(["→ field on Stripe · dev", "→ field on acme-api · dev", string.Empty], project.Paste.Rows.Select(row => row.Destination));
        Assert.Equal(["STRIPE_KEY, field on Stripe, stage dev", "NEW_TOKEN, field on acme-api, stage dev", "kpxc_note"], project.Paste.Rows.Select(row => row.Spoken));
        AssertNoValue(project.Paste);
    }

    /// <summary>Any of the project's own items, not only a stage's standard home, is named by the project, since its title reads as the file.</summary>
    [Fact]
    public async Task A_variable_on_another_of_the_projects_own_items_is_shown_on_the_project()
    {
        var second = new EntryName(EnvConvention.GroupPath("acme-api"), ".env (2)");
        _session.Unlocked!.AddEntry(new VaultEntry { GroupPath = second.GroupPath, Title = second.Title });
        Assert.True(_session.Unlocked.SetFields(second, [new FieldWrite("STAGING_KEY", "old")]));
        Assert.True(_session.Unlocked.AddTag(second, "env:acme-api:staging"));
        _session.Unlocked.Save();
        _clipboard.Plant($"STAGING_KEY={_pastedValue}\n");
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        project.SelectedProfile = "staging";

        await project.Paste.PasteCommand.ExecuteAsync(null);

        var row = Assert.Single(project.Paste.Rows);
        Assert.Equal("→ field on acme-api · staging", row.Destination);
        Assert.Equal("STAGING_KEY, field on acme-api, stage staging", row.Spoken);
        AssertNoValue(project.Paste);
    }

    /// <summary>
    /// A top-level group whose one name is <c>env/acme-api</c> joins to the project's group's path but is a person's own group, so its
    /// item is named by its title, as release reads the groups' own names.
    /// </summary>
    [Fact]
    public async Task A_variable_on_an_item_in_a_group_named_env_slash_the_project_is_shown_on_its_item()
    {
        _session.Lock(VaultLockReason.Manual);

        // The lock writes what the unlock saw on a thread of its own; another program saving inside that save's last check and its rename is lost.
        await _session.LockFinished.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        ForeignEdit.InFile(_fixture.Path_, TempVault.Password, database =>
        {
            PwGroup lookalike = new(true, true) { Name = "env/acme-api" };
            database.RootGroup.AddGroup(lookalike, true);
            PwEntry shared = new(true, true);
            shared.Strings.Set(PwDefs.TitleField, new ProtectedString(false, "Shared"));
            shared.Strings.Set("SHARED_KEY", new ProtectedString(true, "old"));
            shared.Tags.Add("env:acme-api");
            lookalike.AddEntry(shared, true);
        });
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
        }

        _clipboard.Plant($"SHARED_KEY={_pastedValue}\n");
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        await project.Paste.PasteCommand.ExecuteAsync(null);

        var row = Assert.Single(project.Paste.Rows);
        Assert.Equal("→ field on Shared · dev", row.Destination);
        Assert.Equal("SHARED_KEY, field on Shared, stage dev", row.Spoken);
        AssertNoValue(project.Paste);
    }

    [Fact]
    public async Task Cancel_writes_nothing_and_keeps_nothing_that_was_pasted()
    {
        _clipboard.Plant($"NEW_TOKEN={_pastedValue}\n");
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        var before = File.ReadAllBytes(_fixture.Path_);

        await project.Paste.PasteCommand.ExecuteAsync(null);
        project.Paste.CancelCommand.Execute(null);

        Assert.False(project.Paste.IsPreviewing);
        Assert.True(project.Paste.IsZeroed);
        Assert.Empty(project.Paste.Rows);
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
    }

    [Fact]
    public async Task A_key_on_an_item_another_stage_reads_is_written_there_and_the_preview_names_that_stage()
    {
        var shared = new EntryName("services", "Stripe");
        _session.Unlocked!.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = "login" });
        Assert.True(_session.Unlocked.SetFields(shared, [new FieldWrite("STRIPE_KEY", "old")]));
        Assert.True(_session.Unlocked.AddTag(shared, "env:acme-api"));
        Assert.True(_session.Unlocked.AddTag(shared, "env:acme-api:staging"));
        _session.Unlocked.Save();
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        project.SelectedProfile = "staging";

        await EnvPasting.PreviewAsync(project, "STRIPE_KEY=" + _typedValue);

        var row = Assert.Single(project.Paste.Rows);
        Assert.Equal("replaces the current value", row.Change);
        Assert.Equal("also changes dev", row.Also);

        project.Paste.ConfirmCommand.Press();
        Assert.Equal(_typedValue, _session.Unlocked.ReadField(shared, "STRIPE_KEY"));
        Assert.Null(_session.Unlocked.Find(EnvStore.VariableItem("acme-api", "STRIPE_KEY")));
    }

    [Fact]
    public async Task A_stage_that_changed_since_the_preview_saves_nothing_and_says_so()
    {
        _clipboard.Plant("NEW_TOKEN=" + _typedValue);
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        await project.Paste.PasteCommand.ExecuteAsync(null);

        // Another program's write, merged into the open vault before Save is pressed.
        ProjectVariables.Set(_session.Unlocked!, "acme-api", "NEW_TOKEN", "someone-else");
        project.Paste.ConfirmCommand.Press();

        Assert.Contains("changed since this was shown, so nothing was saved", screen.Error, StringComparison.Ordinal);
        Assert.Equal("someone-else", _session.Unlocked!.ReadField(ProjectVariables.Home("acme-api"), "NEW_TOKEN"));
        Assert.DoesNotContain(_typedValue, screen.Error, StringComparison.Ordinal);
        Assert.True(project.Paste.IsZeroed);
    }

    [Fact]
    public async Task Set_value_puts_the_name_in_the_row_and_a_paste_into_Value_is_its_value()
    {
        _clipboard.Plant(_pastedValue);
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        var valueFocus = project.Paste.ValueFocusRequests;

        project.Paste.BeginSet("api_url");
        Assert.Equal("api_url", project.Paste.NewName);
        Assert.Equal(valueFocus + 1, project.Paste.ValueFocusRequests);
        await project.Paste.NewValue.Paste();
        Assert.Equal(_pastedValue.Length, project.Paste.NewValue.MaskedLength);

        project.Paste.SaveNewCommand.Press();
        Assert.Equal(_pastedValue, _session.Unlocked!.ReadField(EnvStore.VariableItem("acme-api", "api_url"), "api_url"));
    }

    /// <summary>
    /// A paste into the Name is read whole into a buffer, never into the box: lines with = are previewed, a name in a
    /// variable's shape is the name, and anything else, which could be a secret pasted in the wrong place, goes to the Value.
    /// </summary>
    [Fact]
    public async Task A_paste_into_the_Name_previews_lines_takes_a_name_and_puts_anything_else_in_the_Value()
    {
        List<(string Said, ToastTone Tone)> notices = [];
        using var screen = new EnvSetsViewModel(_session, _countdown, toast: (said, tone) => notices.Add((said, tone)));
        var project = Open(screen);

        _clipboard.Plant($"NEW_TOKEN={_pastedValue}\nOTHER=1\n");
        await project.Paste.PasteIntoNameCommand.ExecuteAsync(null);
        Assert.True(project.Paste.IsPreviewing);
        Assert.Equal(["NEW_TOKEN", "OTHER"], project.Paste.Rows.Select(row => row.Key));
        Assert.Equal(string.Empty, project.Paste.NewName);
        project.Paste.CancelCommand.Execute(null);

        _clipboard.Plant("SENTRY_DSN");
        await project.Paste.PasteIntoNameCommand.ExecuteAsync(null);
        Assert.Equal("SENTRY_DSN", project.Paste.NewName);
        Assert.False(project.Paste.NewValue.HasValue);

        project.Paste.CloseAddRowCommand.Execute(null);
        _clipboard.Plant(_pastedValue);
        await project.Paste.PasteIntoNameCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, project.Paste.NewName);
        Assert.Equal(_pastedValue.Length, project.Paste.NewValue.MaskedLength);
        Assert.Equal(("That looked like a value, so it went in Value.", ToastTone.Information), Assert.Single(notices));
    }

    [Fact]
    public async Task A_clipboard_holding_what_no_file_holds_is_refused_and_plans_nothing()
    {
        _clipboard.Plant("A=1\u0007B=2");
        List<(string Said, ToastTone Tone)> notices = [];
        using var screen = new EnvSetsViewModel(_session, _countdown, toast: (said, tone) => notices.Add((said, tone)));
        var project = Open(screen);

        await project.Paste.PasteCommand.ExecuteAsync(null);

        Assert.False(project.Paste.IsPreviewing);
        Assert.Equal(ToastTone.Warning, Assert.Single(notices).Tone);
        Assert.True(project.Paste.IsZeroed);
    }

    [Fact]
    public async Task A_lock_or_a_change_of_stage_forgets_the_line_and_the_preview()
    {
        _clipboard.Plant($"NEW_TOKEN={_pastedValue}\n");
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        EnvPasting.Fill(project, "X=" + _typedValue);
        project.SelectedProfile = "staging";
        Assert.Equal(string.Empty, project.Paste.NewName);
        Assert.True(project.Paste.NewValue.IsZeroed);

        await project.Paste.PasteCommand.ExecuteAsync(null);
        Assert.True(project.Paste.IsPreviewing);

        _session.Lock(VaultLockReason.Manual);
        screen.Reload();

        Assert.False(project.Paste.IsPreviewing);
        Assert.True(project.Paste.IsZeroed);
    }

    [Fact]
    public Task Neither_a_typed_value_nor_a_pasted_one_reaches_the_automation_tree() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-paste-row-");
        var project = shell.OpenProject();
        // Add a variable opens the add row in place of itself.
        WindowInput.Press(shell.Window, () => shell.Named<Avalonia.Controls.Button>("AddVariable"));
        WindowInput.Release(shell.Window, shell.Named<Avalonia.Controls.Button>("AddVariable"));
        RenderedShell.Drain();
        var name = shell.Named<Avalonia.Controls.TextBox>("NewVariableName");
        var value = shell.Named<Keypaste.Desktop.Controls.SecretEditor>("NewVariableValue");

        // Typed as one line, as a person used to NAME=value would: = moves to the Value, which shows only dots.
        WindowInput.Click(shell.Window, name);
        WindowInput.Type(shell.Window, "api token=" + _typedValue);
        RenderedShell.Drain();
        Assert.Equal("API_TOKEN", name.Text);
        Assert.True(value.IsKeyboardFocusWithin, "= left the keyboard in the Name");
        Assert.Equal(_typedValue.Length, project.Paste.NewValue.MaskedLength);
        AutomationSurface.AssertNothingExposes(shell.Window, _typedValue);
        Assert.Contains(AutomationSurface.Of(shell.Window), found => found.Text.Contains("STRIPE_KEY", StringComparison.Ordinal));

        project.Paste.CloseAddRowCommand.Execute(null);
        shell.Clipboard.Plant($"API_TOKEN={_pastedValue}\nOTHER={_pastedValue}\n");
        await project.Paste.PasteCommand.ExecuteAsync(null);
        RenderedShell.Drain();
        Assert.True(project.Paste.IsPreviewing);
        AutomationSurface.AssertNothingExposes(shell.Window, _pastedValue);
        Assert.Contains(AutomationSurface.Of(shell.Window), found => found.Text.Contains("API_TOKEN", StringComparison.Ordinal));
    });

    [Fact]
    public Task Add_variable_and_Set_value_give_the_paste_row_the_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-paste-focus-");
        var project = shell.OpenProject();
        var row = shell.Named<Keypaste.Desktop.Controls.FieldRow>("AddRow");
        Assert.False(row.IsEffectivelyVisible);
        Assert.False(row.IsKeyboardFocusWithin);

        project.Paste.FocusCommand.Execute(null);
        RenderedShell.Drain();
        Assert.True(row.IsEffectivelyVisible);
        var name = shell.Named<Avalonia.Controls.TextBox>("NewVariableName");
        var value = shell.Named<Keypaste.Desktop.Controls.SecretEditor>("NewVariableValue");
        Assert.True(name.IsFocused, "Add variable left the keyboard where it was");

        Assert.True(shell.Named<Avalonia.Controls.Button>("AddStage").Focus());
        project.Paste.BeginSet("NEW_KEY");
        RenderedShell.Drain();
        Assert.True(value.IsKeyboardFocusWithin, "Set value left the keyboard where it was");
        Assert.Equal("NEW_KEY", name.Text);
    });

    private static void Choose(FieldTypeMenu menu, FieldType type)
    {
        var option = menu.Options.Single(offered => offered.Type == type);
        option.Command.Execute(option);
    }

    private static void AssertNoValue(EnvPasteViewModel paste)
    {
        var shown = paste.Rows.SelectMany(row => new[] { row.Key, row.Change, row.Also }).Append(paste.Notes).Append(paste.SaveLabel).Append(paste.NewName);

        foreach (var text in shown)
        {
            Assert.DoesNotContain(_devValue, text, StringComparison.Ordinal);
            Assert.DoesNotContain(_pastedValue, text, StringComparison.Ordinal);
        }
    }

    private static EnvProjectViewModel Open(EnvSetsViewModel screen)
    {
        screen.OpenCommand.Press("acme-api");
        return screen.OpenProject!;
    }
}
