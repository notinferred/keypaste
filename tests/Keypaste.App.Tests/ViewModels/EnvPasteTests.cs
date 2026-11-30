using Keypaste.App.Clipboard;
using Keypaste.App.Session;
using Keypaste.App.Tests.Clipboard;
using Keypaste.App.Tests.Controls;
using Keypaste.App.Tests.Rendering;
using Keypaste.App.ViewModels;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.App.Tests.ViewModels;

/// <summary>
/// The last row of a stage's variables: a line typed or a <c>.env</c> pasted is previewed by name, written only on Save
/// and only where core plans it, and nothing typed or pasted is drawn, published or kept once it is done with (T-22).
/// </summary>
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
        _session = new AppVaultSession(new ManualClock(AppClock.Start), home: _fixture.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }

    public void Dispose()
    {
        _session.Dispose();
        _countdown.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public void A_typed_line_shows_its_name_and_a_dot_for_each_character_of_its_value()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var paste = Open(screen).Paste;

        foreach (var c in "API_TOKEN=" + _typedValue)
        {
            paste.Type(c);
        }

        Assert.Equal("API_TOKEN=" + new string('•', _typedValue.Length), paste.Shown);
        Assert.Equal("API_TOKEN=".Length + _typedValue.Length, paste.MaskedLength);
        Assert.Equal("this paste", paste.Draft());

        paste.Backspace();
        Assert.Equal("API_TOKEN=" + new string('•', _typedValue.Length - 1), paste.Shown);

        paste.Clear();
        Assert.Null(paste.Shown);
        Assert.True(paste.IsZeroed);
        Assert.Null(paste.Draft());
    }

    /// <summary>T-22's rule for the paste row: a variable name shows as typed, a value never does, and anything typed that no name holds is masked whole.</summary>
    [Theory]
    [InlineData("API_TOKEN", "API_TOKEN")]
    [InlineData("API_TOKEN=abc", "API_TOKEN=•••")]
    [InlineData("API_TOKEN=", "API_TOKEN=")]
    [InlineData("A", "A")]
    [InlineData("sk_live_51Hx", null)]
    [InlineData("API-TOKEN", null)]
    [InlineData("1PASSWORD", null)]
    [InlineData("_HIDDEN", null)]
    [InlineData("api_token=abc", null)]
    [InlineData("=abc", null)]
    public void The_row_shows_a_name_as_typed_and_masks_everything_else(string typed, string? shown)
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var paste = Open(screen).Paste;

        foreach (var c in typed)
        {
            paste.Type(c);
        }

        Assert.Equal(shown, paste.Shown);
        Assert.Equal(typed.Length, paste.MaskedLength);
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
        Assert.Equal(["unchanged", "new", "new"], project.Paste.Rows.Take(3).Select(row => row.Change));
        Assert.True(project.Paste.Rows[3].IsRefused);
        Assert.Equal("Add 2", project.Paste.SaveLabel);
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
        AssertNoValue(project.Paste);

        project.Paste.ConfirmCommand.Execute(null);

        Assert.Null(screen.Error);
        Assert.Equal("Saved 2 variables in dev.", screen.Notice);
        Assert.False(project.Paste.IsPreviewing);
        Assert.True(project.Paste.IsZeroed);
        var home = EnvStore.HomeEntry("acme-api", "dev");
        Assert.Equal(_pastedValue, _session.Unlocked!.ReadField(home, "NEW_TOKEN"));
        Assert.Null(_session.Unlocked.ReadField(home, "lower_case"));
        Assert.Equal(["DATABASE_URL", "NEW_TOKEN", "REPLACED_LATER"], project.Variables.Select(row => row.Key));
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

        project.Paste.ConfirmCommand.Execute(null);
        Assert.Equal(_typedValue, _session.Unlocked.ReadField(shared, "STRIPE_KEY"));
        Assert.Null(_session.Unlocked.Find(EnvStore.HomeEntry("acme-api", "staging")));
    }

    [Fact]
    public async Task A_stage_that_changed_since_the_preview_saves_nothing_and_says_so()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        await EnvPasting.PreviewAsync(project, "NEW_TOKEN=" + _typedValue);

        // Another program's write, merged into the open vault before Save is pressed.
        ProjectVariables.Set(_session.Unlocked!, "acme-api", "NEW_TOKEN", "someone-else");
        project.Paste.ConfirmCommand.Execute(null);

        Assert.Contains("changed since this was shown, so nothing was saved", screen.Error, StringComparison.Ordinal);
        Assert.Equal("someone-else", _session.Unlocked!.ReadField(EnvStore.HomeEntry("acme-api", "dev"), "NEW_TOKEN"));
        Assert.DoesNotContain(_typedValue, screen.Error, StringComparison.Ordinal);
        Assert.True(project.Paste.IsZeroed);
    }

    [Fact]
    public async Task A_paste_into_a_row_holding_a_name_is_its_value()
    {
        _clipboard.Plant(_pastedValue);
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        project.Paste.BeginSet("API_TOKEN");
        await project.Paste.Paste();

        Assert.False(project.Paste.IsPreviewing);
        Assert.Equal("API_TOKEN=" + new string('•', _pastedValue.Length), project.Paste.Shown);

        await project.Paste.Submit();
        project.Paste.ConfirmCommand.Execute(null);
        Assert.Equal(_pastedValue, _session.Unlocked!.ReadField(EnvStore.HomeEntry("acme-api", "dev"), "API_TOKEN"));
    }

    [Fact]
    public async Task A_clipboard_holding_what_no_file_holds_is_refused_and_plans_nothing()
    {
        _clipboard.Plant("A=1\u0007B=2");
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        await project.Paste.PasteCommand.ExecuteAsync(null);

        Assert.False(project.Paste.IsPreviewing);
        Assert.True(project.Paste.HasNote);
        Assert.True(project.Paste.IsZeroed);
    }

    [Fact]
    public async Task A_lock_or_a_change_of_stage_forgets_the_line_and_the_preview()
    {
        _clipboard.Plant($"NEW_TOKEN={_pastedValue}\n");
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        project.Paste.Type('X');
        project.SelectedProfile = "staging";
        Assert.Null(project.Paste.Shown);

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
        var row = shell.Named<Keypaste.App.Controls.MaskedInput>("PasteLine");

        WindowInput.Click(shell.Window, row);
        WindowInput.Type(shell.Window, "API_TOKEN=" + _typedValue);
        RenderedShell.Drain();
        AutomationSurface.AssertNothingExposes(shell.Window, _typedValue);
        Assert.Equal("API_TOKEN=" + new string('•', _typedValue.Length), row.Shown);
        Assert.Contains(AutomationSurface.Of(shell.Window), found => found.Text.Contains("STRIPE_KEY", StringComparison.Ordinal));

        project.Paste.Clear();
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
        var row = shell.Named<Keypaste.App.Controls.MaskedInput>("PasteLine");
        Assert.False(row.IsFocused);

        project.Paste.FocusCommand.Execute(null);
        RenderedShell.Drain();
        Assert.True(row.IsFocused, "Add variable left the keyboard where it was");

        shell.Named<Avalonia.Controls.Button>("AddStage").Focus();
        project.Paste.BeginSet("NEW_KEY");
        RenderedShell.Drain();
        Assert.True(row.IsFocused, "Set value left the keyboard where it was");
        Assert.Equal("NEW_KEY=", project.Paste.Shown);
    });

    private static void AssertNoValue(EnvPasteViewModel paste)
    {
        var shown = paste.Rows.SelectMany(row => new[] { row.Key, row.Change, row.Also }).Append(paste.Notes).Append(paste.SaveLabel).Append(paste.Shown ?? string.Empty);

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
