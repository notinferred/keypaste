using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>Keeping what was typed, when leaving it is asked about, gives each box of Edit and New item the keyboard with its caret and selection as they were.</summary>
[Trait("Level", "UI")]
public sealed class KeptDraftKeyboardTests
{
    [Theory]
    [InlineData(false, PhysicalKey.Enter, NavigationMethod.Tab)]
    [InlineData(false, PhysicalKey.Escape, NavigationMethod.Pointer)]
    [InlineData(true, PhysicalKey.Enter, NavigationMethod.Tab)]
    [InlineData(true, PhysicalKey.Escape, NavigationMethod.Pointer)]
    public Task Each_box_keeps_its_caret_and_selection(bool isNew, PhysicalKey keep, NavigationMethod reached) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-kept-draft-");
        var pane = OpenDraft(shell, isNew);
        var wrong = new List<string>();
        var tried = new List<string>();

        foreach (var box in pane.GetVisualDescendants().OfType<TextBox>().Where(box => box is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, IsReadOnly: false }).ToList())
        {
            var name = Called(box);

            if (string.IsNullOrEmpty(box.Text))
            {
                box.Text = "abcd";
            }

            foreach (var (start, end) in new[] { (1, 1), (0, 2), (2, 1) })
            {
                Assert.True(box.Focus(reached), $"{name} took no keyboard");
                shell.Settle();
                box.CaretIndex = end;
                box.SelectionStart = start;
                box.SelectionEnd = end;
                var caret = box.CaretIndex;

                AskAndKeep(shell, keep);

                if (!box.IsFocused || (box.SelectionStart, box.SelectionEnd, box.CaretIndex) != (start, end, caret))
                {
                    wrong.Add($"{name} {start}-{end}: focused {box.IsFocused}, {box.SelectionStart}-{box.SelectionEnd}, caret {box.CaretIndex} for {caret}");
                }
            }

            tried.Add(name);
        }

        foreach (var editor in pane.GetVisualDescendants().OfType<SecretEditor>().Where(editor => editor is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Sink.Length: > 1 }).ToList())
        {
            Assert.True(editor.Focus(reached));
            shell.Window.KeyPressQwerty(PhysicalKey.Home, RawInputModifiers.None);
            shell.Window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            shell.Settle();
            var before = (editor.Caret, editor.SelectionStart, editor.SelectionLength);

            AskAndKeep(shell, keep);

            if (!editor.IsFocused || (editor.Caret, editor.SelectionStart, editor.SelectionLength) != before)
            {
                wrong.Add($"{Called(editor)}: focused {editor.IsFocused}, moved from {before}");
            }

            tried.Add(Called(editor));
        }

        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
        Assert.True(tried.Count >= 3, $"only {string.Join(", ", tried)} were tried");
    });

    /// <summary>What is typed next goes where the caret was, rather than in place of the username.</summary>
    [Fact]
    public Task The_next_letter_adds_to_the_username() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-kept-draft-letter-");
        var pane = OpenDraft(shell, isNew: false);
        var detail = shell.Shell.EntriesInView!.Detail!;
        var box = pane.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsEffectivelyVisible && box.Text == detail.DraftUsername);
        Assert.True(box.Focus(NavigationMethod.Tab));
        shell.Settle();
        box.CaretIndex = box.Text!.Length;
        box.ClearSelection();

        AskAndKeep(shell, PhysicalKey.Enter);
        WindowInput.Type(shell.Window, "y");

        Assert.Equal("mexy", detail.DraftUsername);
    });

    /// <summary>An agent's card that opens in the same turn as a page change keeps the keyboard, and the page's place has it once the window is in front again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_card_opening_as_the_keyboard_is_given_back_keeps_it(bool afterQuestion) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-kept-draft-card-");

        if (afterQuestion)
        {
            var pane = OpenDraft(shell, isNew: false);
            Assert.True(pane.GetVisualDescendants().OfType<TextBox>().First(box => box.IsEffectivelyVisible).Focus(NavigationMethod.Tab));
            Assert.True(shell.Shell.GoTo(2));
            shell.Settle();
            Assert.True(shell.Shell.HasDiscardPrompt);
            shell.Shell.ConfirmDiscardCommand.Execute(null);
        }
        else
        {
            Open(shell);
            Assert.True(ItemEditTests.FieldRowOf(shell, "Region").Focus(NavigationMethod.Tab));
            Assert.True(shell.Shell.GoTo(2));
        }

        BehindACard(shell);
        Assert.Equal(DestinationKind.AgentActivity, shell.Shell.Current.Kind);
        var place = Assert.IsType<ListBoxItem>(shell.Window.FocusManager!.GetFocusedElement());
        Assert.Contains(":focus-visible", place.Classes);
    });

    /// <summary>A save that ends while a card is in front closes its dialog without taking the card's keys, and the window has its keyboard once it is in front again.</summary>
    [Theory]
    [InlineData("folder")]
    [InlineData("saved search")]
    public Task A_dialog_its_save_closes_behind_a_card_leaves_it_the_keyboard(string dialog) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-dialog-card-closes-");
        Open(shell);
        Assert.True(ItemEditTests.FieldRowOf(shell, "Region").Focus(NavigationMethod.Tab));
        OpenDialog(shell, dialog);
        shell.Settle();
        Task saving;
        ApprovalWindow card;

        using (new HeldSave(shell))
        {
            if (dialog == "folder")
            {
                shell.Shell.FolderPrompt!.Name = "Cloud";
                saving = shell.Shell.FolderPrompt.ConfirmCommand.ExecuteAsync(null);
            }
            else
            {
                saving = shell.Shell.SmartGroupEditor!.SaveCommand.ExecuteAsync(null);
            }

            card = CardInFront(shell);
            Assert.True(shell.Shell.HasFolderPrompt || shell.Shell.HasSmartGroupEditor);
        }

        saving.Finish();
        shell.Settle();
        Assert.False(shell.Shell.HasFolderPrompt || shell.Shell.HasSmartGroupEditor);
        AssertCardKeepsTheKeyboard(shell);
        ComeBackFrom(card, shell);

        if (dialog == "folder")
        {
            var row = ItemEditTests.FieldRowOf(shell, "Region");
            Assert.True(row.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
            Assert.Contains(":focus-visible", row.Classes);
        }
        else
        {
            // The page changed to the saved search's items, so the field went with it.
            Assert.True(shell.Window.IsKeyboardFocusWithin, "the keyboard is on nothing");
        }
    });

    /// <summary>A folder whose deletion is refused opens its dialog again, which waits for the window's turn when a card is in front.</summary>
    [Fact]
    public Task A_refused_deletion_asks_again_without_taking_a_cards_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-dialog-card-opens-", vault =>
        {
            vault.CreateGroup(string.Empty, "Work", out _);
            vault.AddEntry(new VaultEntry { Title = "console", Username = "ops", Password = "aws", GroupPath = "Work" });
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "console");
        shell.Settle();
        entries.Detail!.EditCommand.Execute(null);
        shell.Settle();
        entries.Detail.DraftUsername += "x";
        shell.Shell.DeleteFolder(shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work"));
        shell.Settle();
        shell.Shell.FolderPrompt!.ConfirmCommand.ExecuteAsync(null).Finish();
        shell.Settle();
        Assert.True(shell.Shell.HasDiscardPrompt);
        ApprovalWindow card;
        ReadOnlyMark mark;

        using (new HeldSave(shell))
        {
            shell.Shell.ConfirmDiscardCommand.Execute(null);
            card = CardInFront(shell);
            Assert.False(shell.Shell.HasFolderPrompt);
            mark = ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!);
        }

        using (mark)
        {
            Assert.True(SpinWait.SpinUntil(
                () =>
                {
                    RenderedShell.Drain();
                    return shell.Shell.HasFolderPrompt;
                },
                TimeSpan.FromSeconds(20)), "the refusal did not open the dialog again");
            shell.Settle();
            AssertCardKeepsTheKeyboard(shell);
            ComeBackFrom(card, shell);
            Assert.True(shell.Named<Button>("CancelFolder").IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
        }
    });

    /// <summary>Each dialog that closes over an edit gives the box it was opened from its caret back too.</summary>
    [Theory]
    [InlineData("folder")]
    [InlineData("saved search")]
    public Task A_dialog_over_an_edit_leaves_the_caret_where_it_was(string dialog) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-dialog-caret-");
        OpenDraft(shell, isNew: false);
        var box = shell.Named<TextBox>("DraftTitle");
        Assert.True(box.Focus(NavigationMethod.Tab));
        shell.Settle();
        box.ClearSelection();
        box.CaretIndex = 2;
        OpenDialog(shell, dialog);
        shell.Settle();
        Assert.False(box.IsFocused);

        CloseDialog(shell, dialog);
        shell.Settle();
        WindowInput.Type(shell.Window, "y");

        Assert.Equal("giythub", box.Text);
    });

    /// <summary>A save that fails turns the edit on again. If the box's text changed meanwhile, the next key adds to it at the caret and replaces nothing.</summary>
    [Theory]
    [InlineData(0, 10, "githuby")]
    [InlineData(10, 10, "githuby")]
    [InlineData(1, 3, "gityhub")]
    public Task Text_changed_during_a_save_is_never_replaced_by_the_next_key(int start, int end, string expected) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-save-caret-");
        OpenDraft(shell, isNew: false);
        var detail = shell.Shell.EntriesInView!.Detail!;
        var box = shell.Named<TextBox>("DraftTitle");
        detail.DraftTitle = "  github  ";
        Assert.True(box.Focus(NavigationMethod.Tab));
        shell.Settle();
        box.CaretIndex = end;
        box.SelectionStart = start;
        box.SelectionEnd = end;
        Task saving;
        ReadOnlyMark mark;

        using (new HeldSave(shell))
        {
            saving = detail.SaveCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(detail.IsSaving);
            Assert.False(box.IsEffectivelyEnabled);
            detail.DraftTitle = detail.DraftTitle.Trim();
            mark = ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!);
        }

        using (mark)
        {
            saving.Finish();
            shell.Settle();
            Assert.True(detail.IsEditing);
            Assert.True(box.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
            WindowInput.Type(shell.Window, "y");
            Assert.Equal(expected, box.Text);
        }
    });

    /// <summary>Saving takes a tag still being typed out of its box. A save that fails leaves the box empty, and what is typed next is a new tag.</summary>
    [Fact]
    public Task A_tag_the_save_took_leaves_its_box_ready_to_type_in() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-save-tag-");
        Open(shell);
        var detail = shell.Shell.EntriesInView!.Detail!;
        detail.EditCommand.Execute(NewItemField.Tags);
        shell.Settle();
        Assert.True(shell.Named<AutoCompleteBox>("EditTag").GetVisualDescendants().OfType<TextBox>().First().Focus(NavigationMethod.Tab));
        shell.Settle();
        WindowInput.Type(shell.Window, "work");
        Assert.Equal("work", detail.DraftTag);

        using (ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!))
        {
            detail.SaveCommand.ExecuteAsync(null).Finish();
            shell.Settle();
            Assert.True(detail.IsEditing);
            Assert.Equal(string.Empty, detail.DraftTag);
            WindowInput.Type(shell.Window, "ab");
            Assert.Equal("ab", detail.DraftTag);
        }
    });

    private static void OpenDialog(RenderedShell shell, string dialog)
    {
        if (dialog == "folder")
        {
            shell.Shell.NewFolder(null);
            Assert.True(shell.Shell.HasFolderPrompt);
        }
        else
        {
            shell.Shell.BeginSmartGroup(shell.Shell.VaultInView, null, SmartGroups.New("Sites", [new SmartCondition(SmartRule.WebsiteContains, "github")]));
            Assert.True(shell.Shell.HasSmartGroupEditor);
        }
    }

    private static void CloseDialog(RenderedShell shell, string dialog)
    {
        if (dialog == "folder")
        {
            shell.Shell.FolderPrompt!.CancelCommand.Execute(null);
        }
        else
        {
            shell.Shell.SmartGroupEditor!.CancelCommand.Execute(null);
        }
    }

    // Before anything the window queued runs, as a card that opens in the same turn does.
    private static void BehindACard(RenderedShell shell)
    {
        var card = CardInFront(shell);
        shell.Settle();
        AssertCardKeepsTheKeyboard(shell);
        ComeBackFrom(card, shell);
    }

    private static ApprovalWindow CardInFront(RenderedShell shell)
    {
        var card = new ApprovalWindow(new ApprovalViewModel(ApprovalPrompt.For("claude-code", new EntryName("billing", "STRIPE_KEY"), "password", "Needed to run the tests.", "claude-code")));
        card.Show();
        WindowInput.PutInFront(card, shell.Window);
        return card;
    }

    private static void AssertCardKeepsTheKeyboard(RenderedShell shell)
    {
        var held = shell.Window.FocusManager!.GetFocusedElement();
        Assert.False(held is Visual focused && HeldKeys.WindowOf(focused) == shell.Window, $"the window behind the card took the keyboard to {held}");
    }

    private static void ComeBackFrom(ApprovalWindow card, RenderedShell shell)
    {
        card.Close();
        WindowInput.ActivateFromAnotherApp(shell.Window);
        shell.Settle();
    }

    private static void AskAndKeep(RenderedShell shell, PhysicalKey keep)
    {
        Assert.True(shell.Shell.GoTo(2));
        shell.Settle();
        Assert.True(shell.Shell.HasDiscardPrompt);
        Assert.True(shell.Named<Button>("KeepDraft").IsFocused);
        shell.Window.KeyPressQwerty(keep, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(keep, RawInputModifiers.None);
        shell.Settle();
        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.Equal(DestinationKind.Entries, shell.Shell.Current.Kind);
    }

    private static void Open(RenderedShell shell)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        shell.Settle();
    }

    private static Control OpenDraft(RenderedShell shell, bool isNew)
    {
        Open(shell);
        var entries = shell.Shell.EntriesInView!;

        if (isNew)
        {
            entries.BeginAddCommand.Execute(null);
            shell.Settle();
            entries.NewItem!.Title = "box";
        }
        else
        {
            entries.Detail!.EditCommand.Execute(null);
            shell.Settle();
            entries.Detail.DraftUsername += "x";
        }

        shell.Settle();
        Assert.NotNull(entries.UnsavedDraft);
        return shell.Named<Control>(isNew ? "NewItemPane" : "EntryPane");
    }

    private static string Called(Control control) =>
        control.GetSelfAndVisualAncestors().OfType<Control>().Select(at => at.Name).FirstOrDefault(name => name is { Length: > 0 } && !name.StartsWith("PART_", StringComparison.Ordinal)) ?? control.GetType().Name;
}
