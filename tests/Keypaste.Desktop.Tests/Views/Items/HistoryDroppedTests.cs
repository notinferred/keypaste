using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>The item pane says once, in the floating notice, when an item too large for the vault's history kept no earlier version, and promises none before.</summary>
[Trait("Level", "UI")]
public sealed class HistoryDroppedTests
{
    private const string _restoring = "Restoring keeps this version too";

    private static readonly EntryName _github = new(string.Empty, "github");

    [Fact]
    public Task An_edit_says_once_that_no_earlier_version_was_kept() => HeadlessSession.On(() =>
    {
        using var shell = TooLarge();
        var detail = shell.OpenPane();
        detail.EditCommand.Press();
        detail.DraftUsername = "maya";

        detail.SaveCommand.Press();
        shell.Settle();

        Assert.False(detail.IsEditing);
        Assert.Equal(HistoryWords.NotKept, Assert.Single(shell.Shell.Toasts.Shown).Message);
        Assert.Equal("maya", shell.Session.Unlocked!.Find(_github)!.Username);
        Assert.Empty(shell.Session.Unlocked.ReadHistory(_github)!);

        detail.History.ToggleCommand.Press();
        Assert.Equal(HistoryWords.WontKeepSentence, detail.History.EmptyNote);
    });

    [Fact]
    public Task A_save_that_changed_nothing_says_nothing_of_history() => HeadlessSession.On(() =>
    {
        using var shell = TooLarge();
        var detail = shell.OpenPane();
        detail.EditCommand.Press();

        detail.SaveCommand.Press();
        shell.Settle();

        Assert.False(detail.IsEditing);
        Assert.Empty(shell.Shell.Toasts.Shown);
        Assert.NotEmpty(shell.Session.Unlocked!.ReadHistory(_github)!);
    });

    [Fact]
    public Task An_edit_history_keeps_says_nothing_of_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-history-kept-");
        var detail = shell.OpenPane();
        detail.EditCommand.Press();
        detail.DraftUsername = "maya";

        detail.SaveCommand.Press();
        shell.Settle();

        Assert.False(detail.IsEditing);
        Assert.Empty(shell.Shell.Toasts.Shown);
    });

    /// <summary>Another program changed the item while the person edited it, and the save that merges both keeps that version in the only place history has.</summary>
    [Fact]
    public Task An_edit_merged_with_another_programs_change_says_the_version_it_replaced_is_gone() => HeadlessSession.On(() =>
    {
        using var shell = MergingWithOnePlace();
        var detail = shell.OpenPane();
        detail.EditCommand.Press();
        detail.DraftUsername = "maya";
        ChangeElsewhere(shell);

        detail.SaveCommand.Press();
        shell.Settle();

        Assert.DoesNotContain(shell.Session.Unlocked!.ReadHistory(_github)!, version => version.Fields.Username == "me");
        Assert.Contains(shell.Shell.Toasts.Shown, toast => toast.Message == HistoryWords.NotKept);
    });

    [Fact]
    public Task A_deleted_field_the_merged_vault_no_longer_has_is_not_said_to_be_kept() => HeadlessSession.On(() =>
    {
        using var shell = MergingWithOnePlace();
        var detail = shell.OpenPane();
        detail.Fields.Single(field => field.Name == "Region").RemoveCommand!.Press();
        Assert.Equal("It stays in the item's history.", detail.RemovedFieldFate);
        ChangeElsewhere(shell);

        detail.ConfirmRemoveFieldCommand.Press();
        shell.Settle();

        Assert.Null(shell.Session.Unlocked!.ReadField(_github, "Region"));
        Assert.DoesNotContain(shell.Session.Unlocked.ReadHistory(_github)!, version => version.Fields.Username == "me" && version.CustomFields.Any(field => field.Name == "Region"));
        Assert.Equal("Region deleted", Assert.IsType<EntriesViewModel>(shell.Shell.Content).Notice);
    });

    [Fact]
    public Task A_removed_one_time_code_the_merged_vault_no_longer_has_is_said_after_the_question_promised_it() => HeadlessSession.On(() =>
    {
        using var shell = MergingWithOnePlace(WithCode);
        var detail = shell.OpenPane();
        detail.BeginRemoveTotpCommand.Press();
        Assert.EndsWith("Its setup stays in the item's history.", detail.RemoveTotpPrompt, StringComparison.Ordinal);
        ChangeElsewhere(shell);

        detail.ConfirmRemoveTotpCommand.Press();
        shell.Settle();

        Assert.False(detail.IsRemovingTotp);
        Assert.False(HistoryHas(shell, version => version.Strings.Exists("otp")));
        Assert.Contains(shell.Shell.Toasts.Shown, toast => toast.Message == HistoryWords.NotKept);
    });

    [Theory]
    [InlineData("add")]
    [InlineData("replace")]
    [InlineData("remove")]
    public Task An_attachment_edit_says_when_the_merged_vault_no_longer_has_the_version_it_replaced(string edit) => HeadlessSession.On(() =>
    {
        FakeVaultFilePicker picker = new();
        using var shell = MergingWithOnePlace(vault =>
        {
            using var content = new MemoryStream([1, 2, 3]);
            Assert.True(vault.AddAttachment(_github, "kept.txt", content, out _));
        }, picker);
        var file = Path.Combine(Path.GetDirectoryName(shell.Session.VaultPath!)!, "new.txt");
        File.WriteAllBytes(file, [4, 5]);
        picker.AttachmentPath = file;
        var attachments = shell.OpenPane().Attachments;
        ChangeElsewhere(shell);

        switch (edit)
        {
            case "add":
                attachments.AddDroppedAsync(file).Finish();
                break;
            case "replace":
                attachments.Rows[0].ReplaceCommand.Press();
                break;
            default:
                attachments.Rows[0].RemoveCommand.Press();
                attachments.ConfirmRemoveCommand.Press();
                break;
        }

        shell.Settle();

        Assert.Equal(edit == "add" ? 2 : edit == "replace" ? 1 : 0, shell.Session.Unlocked!.Attachments(_github)!.Count);
        Assert.False(HistoryHas(shell, version => version.Binaries.UCount == 1 && version.Binaries.Get("kept.txt")?.ReadData().Length == 3));
        Assert.Contains(shell.Shell.Toasts.Shown, toast => toast.Message == HistoryWords.NotKept);
    });

    [Fact]
    public Task A_rotated_password_that_is_gone_is_said_once() => HeadlessSession.On(() =>
    {
        using var shell = TooLarge();
        var detail = shell.OpenPane();

        detail.GeneratePasswordCommand.Press();
        detail.Generators.Shown!.UseCommand.Press();
        detail.SaveCommand.Press();
        shell.Settle();

        Assert.Equal(HistoryWords.NotKept, Assert.Single(shell.Shell.Toasts.Shown).Message);
    });

    [Fact]
    public Task A_restore_that_would_lose_this_version_promises_nothing_and_says_so_after() => HeadlessSession.On(() =>
    {
        using var shell = TooLarge();
        var history = shell.OpenPane().History;
        history.ToggleCommand.Press();
        shell.Settle();
        Assert.False(Restoring(shell).IsVisible);

        history.RestoreRowCommand.Execute(history.Rows[^1]);
        shell.Settle();

        Assert.Equal(HistoryWords.NotKept, Assert.Single(shell.Shell.Toasts.Shown).Message);
    });

    [Fact]
    public Task A_restore_that_keeps_this_version_promises_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-history-kept-");
        shell.OpenPane().History.ToggleCommand.Press();
        shell.Settle();

        Assert.True(Restoring(shell).IsVisible);
    });

    [Theory]
    [InlineData(false, "Its setup stays in the item's history.")]
    [InlineData(true, "This vault keeps no earlier version of it, so its setup is gone for good.")]
    public Task Removing_a_one_time_code_asks_with_what_becomes_of_it_and_says_it_once(bool isTooLarge, string fate) => HeadlessSession.On(() =>
    {
        using var shell = isTooLarge ? TooLarge(WithCode) : new RenderedShell("keypaste-history-code-", WithCode);
        var detail = shell.OpenPane();

        detail.BeginRemoveTotpCommand.Press();
        Assert.Equal($"Remove the one-time code from this item? {fate}", detail.RemoveTotpPrompt);

        detail.ConfirmRemoveTotpCommand.Press();
        shell.Settle();
        Assert.Empty(shell.Shell.Toasts.Shown);
    });

    private static void WithCode(Vault vault) => vault.SetTotp(_github, "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP");

    private static TextBlock Restoring(RenderedShell shell) => shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == _restoring);

    /// <summary>A shell whose saves merge another program's, in a vault whose history has one place.</summary>
    private static RenderedShell MergingWithOnePlace(Action<Vault>? seed = null, FakeVaultFilePicker? picker = null)
    {
        RenderedShell shell = new("keypaste-history-merged-", seed, picker: picker);
        ForeignEdit.InFile(shell.Session.VaultPath!, RenderedShell.Master, database => database.HistoryMaxItems = 1);
        Assert.Equal(ReloadOutcome.Reloaded, shell.Session.Reload().Outcome);
        shell.Session.MergeThrough(shell.Session.Lifetime!, (open, swap) =>
        {
            var merged = open.MergeAnotherSave();
            Assert.True(swap(merged.Copy!));
            return merged;
        });
        return shell;
    }

    /// <summary>Whether the saved file's history has the item as it was before both edits.</summary>
    private static bool HistoryHas(RenderedShell shell, Func<KeePassLib.PwEntry, bool> isWhole) =>
        ForeignEdit.Read(shell.Session.VaultPath!, RenderedShell.Master, database => database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe("Title") == "github")
            .History.Any(version => version.Strings.ReadSafe("UserName") == "me" && isWhole(version)));

    private static void ChangeElsewhere(RenderedShell shell) =>
        ForeignEdit.Apply(shell.Session.VaultPath!, RenderedShell.Master, "github", DateTime.UtcNow.AddMinutes(1), entry => entry.Strings.Set("UserName", new KeePassLib.Security.ProtectedString(false, "theirs")));

    private static RenderedShell TooLarge(Action<Vault>? seed = null) => new("keypaste-history-dropped-", vault =>
    {
        seed?.Invoke(vault);
        TooLargeForHistory.Make(vault, _github);
    });
}
