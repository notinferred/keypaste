using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Items;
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

        var asked = new ApprovalViewModel(ApprovalPrompt.For("claude-code", new EntryName("billing", "STRIPE_KEY"), "password", "Needed to run the tests.", "claude-code"));
        var card = new ApprovalWindow(asked);
        card.Show();
        WindowInput.PutInFront(card, shell.Window);
        shell.Settle();

        Assert.Equal(DestinationKind.AgentActivity, shell.Shell.Current.Kind);
        var held = shell.Window.FocusManager!.GetFocusedElement();
        Assert.False(held is Visual focused && HeldKeys.WindowOf(focused) == shell.Window, $"the window behind the card took the keyboard to {held}");

        card.Close();
        WindowInput.ActivateFromAnotherApp(shell.Window);
        shell.Settle();
        var place = Assert.IsType<ListBoxItem>(shell.Window.FocusManager!.GetFocusedElement());
        Assert.Contains(":focus-visible", place.Classes);
    });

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
