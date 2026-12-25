using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>
/// Storing a secret somebody already has, on an item and in a project.
/// </summary>
/// <remarks>
/// <para>
/// The claim under test is that what was typed or pasted is what the file holds afterwards, and nothing of it survives in the screen.
/// </para>
/// <para>
/// <b>The reread is done through a second unlock rather than through the open session.</b> A field
/// that never reached the vault and a field whose value only lives in the view model are
/// indistinguishable while the same <see cref="Vault"/> is still in memory. Closing the session
/// drops it, so the value comes back off the disk or it does not come back at all.
/// </para>
/// <para>
/// <b>Every clearing path is asserted on <see cref="SecretField.IsZeroed"/> and not on the
/// length.</b> A buffer that reported zero characters while still holding them would satisfy the
/// screen, the mask and any test written against <c>MaskedLength</c>.
/// </para>
/// </remarks>
[Trait("Level", "Integration")]
public sealed class ExistingSecretTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    // Long enough that a truncation shows, and no character of it appears in any label the screens
    // draw, so a value that leaked into one is not mistaken for a legitimate string.
    private const string _typed = "s3cr3t-from-the-provider-9c41ba";
    private const string _pasted = "pasted-sk_live_51Hx8zQ2eZvKYlo2C";

    private readonly string _directory;
    private readonly string _vaultPath;

    public ExistingSecretTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-existing-secret-").FullName;
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using var vault = ClaimedVault.Create(_vaultPath, _master);
        vault.AddEntry(new VaultEntry { Title = "github", Username = "me", Password = "the-old-one" });
        ProjectVariables.Set(vault, "billing", "STRIPE_KEY", "the-old-value");
        vault.Save();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void A_typed_password_is_what_the_vault_holds_afterwards()
    {
        using (var context = New())
        {
            var form = NewItemForm.Open(context.Entries, "api");
            form.GeneratePassword = false;
            Enter(form.Password, _typed);
            context.Entries.ConfirmAddCommand.Press();

            Assert.Null(context.Entries.Error);
        }

        Assert.Equal(_typed, Reread("api"));
    }

    [Fact]
    public async Task A_pasted_password_is_what_the_vault_holds_afterwards()
    {
        using (var context = New())
        {
            context.Clipboard.Plant(_pasted);

            var form = NewItemForm.Open(context.Entries, "api");
            form.GeneratePassword = false;
            await form.Password.Paste();
            context.Entries.ConfirmAddCommand.Press();

            Assert.Null(context.Entries.Error);
            Assert.Empty(form.Password.Note);
        }

        Assert.Equal(_pasted, Reread("api"));
    }

    /// <summary>
    /// A paste onto a half-typed value appends rather than replaces, which is what a field somebody
    /// is composing in has to do.
    /// </summary>
    [Fact]
    public async Task A_paste_lands_after_what_was_already_typed()
    {
        using (var context = New())
        {
            context.Clipboard.Plant(_pasted);

            var form = NewItemForm.Open(context.Entries, "api");
            form.GeneratePassword = false;
            Enter(form.Password, _typed);
            await form.Password.Paste();
            context.Entries.ConfirmAddCommand.Press();

            Assert.Null(context.Entries.Error);
        }

        Assert.Equal(_typed + _pasted, Reread("api"));
    }

    /// <summary>
    /// The refusal SECURITY.md describes, from the screen's side: it is said while the form is open
    /// and nothing is appended, rather than a different secret being stored quietly.
    /// </summary>
    [Fact]
    public async Task A_paste_no_keyboard_could_have_typed_is_refused_and_says_so()
    {
        using var context = New();
        context.Clipboard.Plant("before\u0007after");

        var form = NewItemForm.Open(context.Entries);
        form.GeneratePassword = false;
        await form.Password.Paste();

        Assert.False(form.Password.HasValue);
        Assert.Contains("no keyboard can type", form.Password.Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_clipboard_says_so_rather_than_nothing()
    {
        using var context = New();
        context.Clipboard.Plant(string.Empty);

        var form = NewItemForm.Open(context.Entries);
        form.GeneratePassword = false;
        await form.Password.Paste();

        Assert.False(form.Password.HasValue);
        Assert.Contains("nothing to paste", form.Password.Note, StringComparison.Ordinal);
    }

    /// <summary>
    /// An entry with no password is allowed, as KDBX permits.
    /// </summary>
    [Fact]
    public void An_untyped_password_makes_an_entry_with_none_rather_than_a_refusal()
    {
        using (var context = New())
        {
            var form = NewItemForm.Open(context.Entries, "api");
            form.GeneratePassword = false;
            context.Entries.ConfirmAddCommand.Press();

            Assert.Null(context.Entries.Error);
        }

        Assert.Equal(string.Empty, Reread("api"));
    }

    [Fact]
    public void A_replacement_password_is_what_the_vault_holds_afterwards()
    {
        using (var context = New())
        {
            var detail = Github(context);

            // The editor starts holding the stored password; the replacement is typed over it.
            detail.EditCommand.Press();
            detail.NewPassword.Clear();
            Enter(detail.NewPassword, _typed);
            detail.SaveCommand.Press();

            Assert.Null(context.Entries.Error);
        }

        Assert.Equal(_typed, Reread("github"));
    }

    /// <summary>
    /// An edit to another field never touches the password, so it must not blank it; nor does a password
    /// edit kept as it started, holding the stored value, write anything.
    /// </summary>
    [Fact]
    public void An_edit_that_leaves_the_password_field_empty_keeps_the_password()
    {
        using (var context = New())
        {
            var detail = Github(context);

            detail.EditCommand.Press();
            detail.DraftUsername = "someone-else";
            detail.SaveCommand.Press();

            Assert.Null(context.Entries.Error);

            detail.EditCommand.Press();
            Assert.True(detail.NewPassword.Holds("the-old-one"));
            detail.SaveCommand.Press();

            Assert.Null(context.Entries.Error);
            Assert.False(detail.IsEditing);
        }

        Assert.Equal("the-old-one", Reread("github"));
    }

    [Fact]
    public void Turning_generation_back_on_replaces_what_was_typed_with_a_generated_password()
    {
        using var context = New();

        var form = NewItemForm.Open(context.Entries);
        form.GeneratePassword = false;
        Enter(form.Password, _typed);

        form.GeneratePassword = true;

        Assert.True(form.Password.IsGenerated);
        Assert.Equal(Keypaste.Core.PasswordGenerator.DefaultLength, form.Password.MaskedLength);
        Assert.DoesNotContain(_typed, form.Password.Compose(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_buffer_is_empty_after_the_entry_is_saved()
    {
        using var context = New();

        var form = NewItemForm.Open(context.Entries, "api");
        form.GeneratePassword = false;
        Enter(form.Password, _typed);
        context.Entries.ConfirmAddCommand.Press();

        Assert.Null(context.Entries.Error);
        Assert.True(form.Password.IsZeroed);
    }

    [Fact]
    public void The_buffer_is_empty_after_the_add_form_is_cancelled()
    {
        using var context = New();

        var form = NewItemForm.Open(context.Entries);
        form.GeneratePassword = false;
        Enter(form.Password, _typed);
        context.Entries.CancelAddCommand.Press();

        Assert.True(form.Password.IsZeroed);
    }

    [Fact]
    public void The_buffer_is_empty_after_an_edit_is_cancelled()
    {
        using var context = New();
        var detail = Github(context);

        detail.EditCommand.Press();
        Enter(detail.NewPassword, _typed);
        detail.CancelCommand.Press();

        Assert.True(detail.NewPassword.IsZeroed);
    }

    [Fact]
    public void The_buffers_are_empty_after_the_vault_locks()
    {
        using var context = New();
        var detail = Github(context);

        var form = NewItemForm.Open(context.Entries);
        form.GeneratePassword = false;
        Enter(form.Password, _typed);

        detail.EditCommand.Press();
        Enter(detail.NewPassword, _pasted);

        context.Session.Lock(VaultLockReason.Manual);
        context.Entries.Reload();

        Assert.True(form.Password.IsZeroed);
        Assert.True(detail.NewPassword.IsZeroed);
    }

    [Fact]
    public async Task A_typed_value_in_a_project_is_what_the_vault_holds_afterwards()
    {
        using (var context = New())
        {
            var table = Billing(context).Table;
            table.AddKey("DATABASE_URL");
            Enter(table.NewKey!.ValueFor("dev"), _typed);
            Assert.True(table.FinishNewKey());
            Assert.True(await table.SaveAllAsync());
        }

        Assert.Equal(_typed, RereadHomeField("DATABASE_URL"));
    }

    [Fact]
    public async Task A_pasted_value_in_a_project_is_what_the_vault_holds_afterwards()
    {
        using (var context = New())
        {
            context.Clipboard.Plant(_pasted);
            var table = Billing(context).Table;
            table.AddKey("DATABASE_URL");
            await table.NewKey!.ValueFor("dev").Paste();
            Assert.True(table.FinishNewKey());
            Assert.True(await table.SaveAllAsync());
        }

        Assert.Equal(_pasted, RereadHomeField("DATABASE_URL"));
    }

    [Fact]
    public async Task A_value_typed_over_one_in_a_project_is_what_the_vault_holds_afterwards()
    {
        using (var context = New())
        {
            var table = Billing(context).Table;
            Assert.True(Replace(table, _typed));
            Assert.True(await table.SaveAllAsync());
        }

        Assert.Equal(_typed, RereadHomeField("STRIPE_KEY"));
    }

    /// <summary>A change waits in the table's memory until it is saved, so each way it stops waiting clears it.</summary>
    [Theory]
    [InlineData("save")]
    [InlineData("discard")]
    [InlineData("lock")]
    public async Task What_was_typed_in_a_project_is_cleared(string end)
    {
        using var context = New();
        var project = Billing(context);
        var table = project.Table;
        table.BeginEdit(table.Find("STRIPE_KEY")!["dev"]);
        var typing = table.EditText!;
        typing.Clear();
        Enter(typing, _typed);
        table.EndEdit();
        Assert.True(typing.IsZeroed, "the box kept what was typed in it");
        var waiting = table.Find("STRIPE_KEY")!["dev"].Draft!.Value!;
        Assert.True(waiting.Holds(_typed));

        switch (end)
        {
            case "save":
                Assert.True(await table.SaveAllAsync());
                project.Dispose();
                break;
            case "discard":
                table.DiscardCommand.Execute(null);
                project.Dispose();
                break;
            default:
                context.Session.Lock(VaultLockReason.Idle);
                context.EnvSets.Reload();
                break;
        }

        Assert.True(waiting.IsZeroed, $"{end} kept what was typed");
    }

    private static bool Replace(ProjectTableViewModel table, string value)
    {
        table.BeginEdit(table.Find("STRIPE_KEY")!["dev"]);
        table.EditText!.Clear();
        Enter(table.EditText, value);
        table.EndEdit();
        return table.HasChanges;
    }

    private static void Enter(SecretField field, string value)
    {
        foreach (var c in value)
        {
            field.Type(c);
        }
    }

    private static EntryDetailViewModel Github(UnlockedScreens context)
    {
        context.Entries.Selected = context.Entries.Rows.Single(row => row.Title == "github");
        return context.Entries.Detail!;
    }

    private static EnvProjectViewModel Billing(UnlockedScreens context)
    {
        context.EnvSets.OpenCommand.Press("billing");
        return context.EnvSets.OpenProject!;
    }

    /// <summary>Opens the file again, from nothing, and reads a key the screen added to billing.</summary>
    private string? RereadHomeField(string key)
    {
        using var vault = ClaimedVault.Open(_vaultPath, _master);
        // A new variable is its own item; one the fixture wrote sits on its stage item.
        return vault.ReadField(EnvStore.VariableItem("billing", key), key) ?? vault.ReadField(ProjectVariables.Home("billing"), key);
    }

    /// <summary>Opens the file again, from nothing, and reads one entry's password.</summary>
    private string? Reread(string path)
    {
        using var vault = ClaimedVault.Open(_vaultPath, _master);
        return vault.Find(path)?.Password;
    }

    private UnlockedScreens New() => new(_vaultPath, _master, envSets: true);
}
