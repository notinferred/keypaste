using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>The question before a field is deleted: what it says of the value, where it stands and which keys reach past it, the same for a standard field and an added one.</summary>
[Trait("Level", "UI")]
public sealed class DeleteFieldTests
{
    private static readonly EntryName _github = new(string.Empty, "github");

    /// <summary>The vault's limits drop the item's earlier version at once when the item is larger than they allow: the question says so, and nothing then offers to bring the value back.</summary>
    [Theory]
    [InlineData("Website")]
    [InlineData("Region")]
    public Task A_value_history_will_not_keep_is_said_to_be_gone_for_good(string field) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-gone-", TooLarge);
        var entries = Open(shell);

        Ask(shell, field);
        Assert.Equal("This vault keeps no earlier version of it, so it's gone for good.", shell.Named<TextBlock>("DeleteFieldFate").Text);
        entries.Detail!.ConfirmRemoveFieldCommand.Press();
        shell.Settle();

        Assert.False(entries.Detail.IsRemovingField);
        Assert.Equal($"{field} deleted", entries.Notice);
        Assert.False(entries.UndoCommand.CanExecute(null));
        using var file = Core.Tests.ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(field == "Website", file.Fields(_github)!.Any(kept => kept.Name == "Region"));
        Assert.Equal(field != "Website", file.Find(_github)!.Url.Length > 0);
    });

    /// <summary>An item that grew past the limits after the question said its history keeps the value is not deleted on that word.</summary>
    [Fact]
    public Task A_value_said_to_be_kept_is_not_deleted_once_history_would_not_keep_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-grown-");
        var entries = Open(shell);
        Ask(shell, "Region");
        Assert.Equal("It stays in the item's history.", shell.Named<TextBlock>("DeleteFieldFate").Text);

        using (var read = shell.Session.Read())
        {
            TooLarge(read.Vault!);
        }

        entries.Detail!.ConfirmRemoveFieldCommand.Press();
        shell.Settle();

        Assert.Contains(entries.Detail!.Fields, kept => kept.Name == "Region");
        Assert.True(entries.Detail.IsRemovingField);
        Assert.Equal("This vault keeps no earlier version of it, so it's gone for good.", shell.Named<TextBlock>("DeleteFieldFate").Text);
        Assert.Null(entries.Error);
    });

    /// <summary>The app's own Delete never takes the whole item from a field's row: not where the field can't be deleted, and not while the key is held under the question.</summary>
    [Theory]
    [InlineData("Password", false)]
    [InlineData("One-time code", false)]
    [InlineData("Tags", false)]
    [InlineData("Website", true)]
    [InlineData("Region", true)]
    public Task Delete_held_on_a_field_never_reaches_the_item(string field, bool asks) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-held-", vault =>
        {
            Assert.True(vault.SetTotp(_github, "JBSWY3DPEHPK3PXP"));
            vault.AddTag(_github, "work");
        });
        var entries = Open(shell);
        var items = entries.Rows.Count;
        var (key, command) = OperatingSystem.IsMacOS() ? (PhysicalKey.Backspace, RawInputModifiers.Meta) : (PhysicalKey.Delete, RawInputModifiers.None);

        foreach (var (pressed, with) in new[] { (key, command), (PhysicalKey.Delete, RawInputModifiers.None) })
        {
            Row(shell, field).Focus(NavigationMethod.Tab);

            for (var repeat = 0; repeat < 4; repeat++)
            {
                shell.Window.KeyPressQwerty(pressed, with);
                RenderedShell.Drain();
            }

            Assert.Equal(asks, entries.Detail!.IsRemovingField);
            Assert.Equal(items, entries.Rows.Count);
            shell.Window.KeyReleaseQwerty(pressed, with);
            entries.Detail.CancelRemoveFieldCommand.Execute(null);
            shell.Settle();
        }
    });

    /// <summary>Return still held from before the question opened answers neither of its buttons.</summary>
    [Fact]
    public Task A_Return_held_since_before_the_question_answers_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-return-");
        var entries = Open(shell);
        Row(shell, "Region").Focus(NavigationMethod.Tab);
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        entries.Detail!.Fields.Single(field => field.Name == "Region").RemoveCommand!.Press();
        shell.Settle();

        foreach (var button in new[] { "KeepField", "ConfirmDeleteField" })
        {
            shell.Named<Button>(button).Focus(NavigationMethod.Tab);
            shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            shell.Settle();
            Assert.True(entries.Detail.IsRemovingField, $"a held Return pressed {button}");
        }

        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
        Assert.False(entries.Detail.IsRemovingField);
    });

    /// <summary>A stage that reads the value through a link is named, and one the item is in only for another of its fields is not.</summary>
    [Theory]
    [InlineData("Website", "username", 1, "")]
    [InlineData("Website", "url", 1, "shop1 › prod reads it.")]
    [InlineData("Username", "username", 2, "shop1 › prod and shop2 › prod read it.")]
    [InlineData("Username", "Region", 1, "shop1 › prod reads it.")]
    [InlineData("Region", "Region", 4, "shop1 › prod, shop2 › prod and 2 more read it.")]
    public Task The_question_names_the_stages_that_read_the_value(string field, string linked, int projects, string says) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-read-", vault =>
        {
            vault.AddTag(_github, "env:own:dev");
            Assert.True(vault.UpdateEntry(vault.Find(_github)! with { Url = "https://github.com" }));
            Assert.True(vault.SetFields(_github, [new FieldWrite("Region", "{USERNAME}@eu")]));

            for (var project = 1; project <= projects; project++)
            {
                var reader = new EntryName(string.Empty, $"reader{project}");
                vault.AddEntry(new VaultEntry { Title = reader.Title });
                Assert.True(vault.SetFields(reader, [new FieldWrite("API_VALUE", FieldReferences.To(_github with { Uuid = vault.EntryUuid(_github) }, linked))]));
                vault.AddTag(reader, $"env:shop{project}:prod");
            }
        });
        Open(shell);

        Ask(shell, field);

        var line = shell.Named<TextBlock>("DeleteFieldReadBy");
        Assert.Equal(says, line.Text ?? string.Empty);
        Assert.Equal(says.Length > 0, line.IsVisible);
    });

    /// <summary>The row a question is about keeps the keyboard's ring while it is open, whether a key or a menu opened it, and the question goes with its item.</summary>
    [Fact]
    public Task The_row_asked_about_is_marked_until_the_question_closes() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-marked-", vault => vault.AddEntry(new VaultEntry { Title = "other", Username = "me" }));
        var entries = Open(shell);
        var row = Row(shell, "Website");

        entries.Detail!.UrlField.RemoveCommand!.Press();
        shell.Settle();
        Assert.True(Marked(), "the row has no ring under its question");
        Assert.True(shell.Named<Button>("KeepField").IsFocused);
        entries.Detail.CancelRemoveFieldCommand.Execute(null);
        shell.Settle();
        Assert.DoesNotContain("asked", row.Classes);

        Ask(shell, "Website");
        var first = entries.Detail;
        entries.Selected = entries.Rows.OfType<EntryRow>().Single(other => other.Title == "other");
        shell.Settle();
        Assert.False(first.IsRemovingField);
        Assert.False(entries.Detail!.IsRemovingField);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Border>(), border => border is { Name: "DeleteField", IsEffectivelyVisible: true });
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<FieldRow>(), other => other.Classes.Contains("asked"));

        bool Marked() => row.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Fill").BoxShadow.Count > 0;
    });

    /// <summary>Once confirmed, nothing closes the question until its save ends, since closing it would look like the field stays.</summary>
    [Fact]
    public Task A_confirmed_question_stays_until_its_save_ends() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-saving-");
        var entries = Open(shell);
        shell.Shell.SearchBar.Text = "github";
        shell.Settle();
        Ask(shell, "Region");
        var detail = entries.Detail!;
        var question = shell.Named<Border>("DeleteField");
        var confirm = shell.Named<Button>("ConfirmDeleteField");
        var width = confirm.Bounds.Width;
        var left = shell.Named<Button>("KeepField").TranslatePoint(default, shell.Window);

        using (new HeldSave(shell))
        {
            confirm.Focus(NavigationMethod.Tab);
            Press(shell, PhysicalKey.Enter);
            Assert.Equal(["Cancel", "Deleting…"], question.GetVisualDescendants().OfType<Button>().SelectMany(button => button.GetVisualDescendants().OfType<TextBlock>()).Where(text => text.IsEffectivelyVisible).Select(text => text.Text));
            Assert.Equal("Deleting…", shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("live")).Text);
            Assert.Equal((width, left), (confirm.Bounds.Width, shell.Named<Button>("KeepField").TranslatePoint(default, shell.Window)));
            Assert.False(confirm.IsEffectivelyEnabled, "Delete still works");
            Assert.False(shell.Named<Button>("KeepField").IsEffectivelyEnabled, "Cancel still works");

            foreach (var key in new[] { PhysicalKey.Tab, PhysicalKey.ArrowDown, PhysicalKey.Enter, PhysicalKey.Space, PhysicalKey.Delete, PhysicalKey.Escape })
            {
                Press(shell, key);
                Assert.True(detail.IsRemovingField && question.IsEffectivelyVisible, $"{key} closed the question");
                Assert.True(question.IsKeyboardFocusWithin, $"{key} left the question for {shell.Window.FocusManager!.GetFocusedElement()}");
            }

            Assert.True(shell.Shell.SearchBar.HasSearch, "Escape cleared the search behind the question");
            ClickOutside(shell);
            Assert.True(detail.IsRemovingField && question.IsEffectivelyVisible, "a click outside closed the question");
            Assert.Same(entries, shell.Shell.Content);
        }

        shell.Settle();
        Assert.False(detail.IsRemovingField);
        Assert.Equal("Region deleted · kept in History", entries.Notice);
        Assert.True(shell.Window.FocusManager!.GetFocusedElement() is Control focused && shell.Named<ContentControl>("EntryPane").IsVisualAncestorOf(focused), "the keyboard left the item");
    });

    /// <summary>A save the vault refuses leaves the question open, on Cancel, and a click outside it closes it again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_refused_save_leaves_the_question_on_Cancel(bool byKeyboard) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-refused-");
        var entries = Open(shell);
        Ask(shell, "Region");
        var confirm = shell.Named<Button>("ConfirmDeleteField");

        Refused(shell, () =>
        {
            if (byKeyboard)
            {
                confirm.Focus(NavigationMethod.Tab);
                Press(shell, PhysicalKey.Enter);
            }
            else
            {
                shell.Tap(confirm);
            }
        });

        Assert.True(entries.Detail!.IsRemovingField);
        Assert.Contains(entries.Detail.Fields, kept => kept.Name == "Region");
        var cancel = shell.Named<Button>("KeepField");
        Assert.True(cancel.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
        Assert.Equal(byKeyboard, cancel.Classes.Contains(":focus-visible"));
        ClickOutside(shell);
        Assert.False(entries.Detail.IsRemovingField, "a click outside no longer closes the question");
    });

    /// <summary>Neither the window coming back in front nor keypaste going to the background closes the question while its field is being deleted.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Leaving_and_coming_back_leaves_a_waiting_question_open(bool background) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-back-");
        var entries = Open(shell);
        Ask(shell, "Region");

        using (new HeldSave(shell))
        {
            shell.Named<Button>("ConfirmDeleteField").Focus(NavigationMethod.Tab);
            Press(shell, PhysicalKey.Enter);

            if (background)
            {
                LightDismiss.CloseAll();
                Dispatcher.UIThread.RunJobs();
            }
            else
            {
                var card = new Window { Width = 200, Height = 100 };
                card.Show();
                WindowInput.PutInFront(card, shell.Window);
                WindowInput.PutInFront(shell.Window, card);
                card.Close();
                Dispatcher.UIThread.RunJobs();
            }

            Assert.True(entries.Detail!.IsDeletingField);
            Assert.True(entries.Detail.IsRemovingField && shell.Named<Border>("DeleteField").IsEffectivelyVisible, "the question closed while its field was being deleted");
        }

        shell.Settle();
        Assert.False(entries.Detail!.IsRemovingField);
    });

    /// <summary>An agent's card that comes in front during the save keeps the keyboard. As the window comes back the question closes, as any popover does, and the item has the keyboard.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public Task A_card_in_front_keeps_the_keyboard(bool refused, bool typing) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-card-");
        var entries = Open(shell);
        Ask(shell, "Region");
        var typedInCard = new TextBox();
        var card = new Window { Width = 200, Height = 100, Content = typedInCard };
        var confirm = shell.Named<Button>("ConfirmDeleteField");

        void Confirm()
        {
            using (new HeldSave(shell))
            {
                confirm.Focus(NavigationMethod.Tab);
                Press(shell, PhysicalKey.Enter);
                card.Show();
                WindowInput.PutInFront(card, shell.Window);

                if (typing)
                {
                    typedInCard.Focus();
                }

                Dispatcher.UIThread.RunJobs();
                Assert.True(entries.Detail!.IsRemovingField, "the card closed the question while its field was being deleted");
            }
        }

        if (refused)
        {
            Refused(shell, Confirm);
        }
        else
        {
            Confirm();
        }

        shell.Settle();
        Assert.Equal(refused, entries.Detail!.IsRemovingField);
        Assert.Equal(typing, typedInCard.IsFocused);
        Assert.False(shell.Window.FocusManager!.GetFocusedElement() is Visual focused && TopLevel.GetTopLevel(focused) == shell.Window, "the window took the keyboard from the card");
        card.Close();
        WindowInput.ActivateFromAnotherApp(shell.Window);
        shell.Settle();

        Assert.False(entries.Detail.IsRemovingField);
        Assert.Equal(refused, entries.Detail.Fields.Any(kept => kept.Name == "Region"));
        Assert.True(shell.Window.FocusManager!.GetFocusedElement() is Control held && shell.Named<ContentControl>("EntryPane").IsVisualAncestorOf(held), $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
    });

    /// <summary>The security key's dialog over a waiting question: a click or Tab reaches its Cancel, and as it goes the question has the keyboard again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_security_key_dialog_answers_over_the_question(bool goesFirst) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-delete-touch-");
        var entries = Open(shell);
        Ask(shell, "Region");
        var question = shell.Named<Border>("DeleteField");
        var dialog = shell.Named<SheetBox>("TouchDialog");
        var presses = 0;

        Refused(shell, () =>
        {
            using (new HeldSave(shell))
            {
                shell.Named<Button>("ConfirmDeleteField").Focus(NavigationMethod.Tab);
                Press(shell, PhysicalKey.Enter);
                Touch(true);
                Assert.Equal(0, question.Opacity);
                var cancel = dialog.GetVisualDescendants().OfType<Button>().Single();
                cancel.Click += (_, _) => presses++;
                var at = cancel.TranslatePoint(new Point(cancel.Bounds.Width / 2, cancel.Bounds.Height / 2), shell.Window)!.Value;
                shell.Window.MouseDown(at, MouseButton.Left);
                shell.Window.MouseUp(at, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, presses);

                for (var press = 0; press < 3; press++)
                {
                    Press(shell, PhysicalKey.Tab);
                    Assert.True(dialog.IsKeyboardFocusWithin, "Tab did not reach the security key's dialog, or left it");
                }

                if (goesFirst)
                {
                    Touch(false);
                    Assert.Equal(1, question.Opacity);
                    Assert.True(question.IsKeyboardFocusWithin, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
                    ClickOutside(shell);
                    Assert.True(entries.Detail!.IsRemovingField, "a click outside closed the question");
                }
            }
        });

        if (!goesFirst)
        {
            Assert.True(dialog.IsKeyboardFocusWithin, "the question took the keyboard from the dialog over it");
            Touch(false);
        }

        Assert.Equal(1, question.Opacity);
        Assert.True(shell.Named<Button>("KeepField").IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
        Press(shell, PhysicalKey.Escape);
        Assert.False(entries.Detail!.IsRemovingField, "Escape no longer closes the question");

        void Touch(bool waits)
        {
            typeof(ShellViewModel).GetProperty(nameof(ShellViewModel.IsWaitingForTouch), BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shell.Shell, waits);
            Dispatcher.UIThread.RunJobs();
        }
    });

    // Not Drain, which waits for the save these keep waiting.
    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    // The window's corner, where the sidebar begins.
    private static void ClickOutside(RenderedShell shell)
    {
        var at = new Point(40, shell.Window.Bounds.Height - 40);
        shell.Window.MouseDown(at, MouseButton.Left);
        shell.Window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    // A vault file marked read-only refuses the save, which waits between its attempts.
    private static void Refused(RenderedShell shell, Action confirm)
    {
        var file = new FileInfo(shell.Session.VaultPath!) { IsReadOnly = true };

        try
        {
            using (new Timer(_ => shell.SessionClock.Advance(TimeSpan.FromMilliseconds(100)), null, 0, 5))
            {
                confirm();
                shell.Settle();
            }
        }
        finally
        {
            file.IsReadOnly = false;
        }
    }

    private static void TooLarge(Vault vault)
    {
        var part = new byte[3_500_000];
        Random.Shared.NextBytes(part);
        using var one = new MemoryStream(part);
        using var two = new MemoryStream(part);
        Assert.True(vault.AddAttachment(_github, "one.bin", one, out _));
        Assert.True(vault.AddAttachment(_github, "two.bin", two, out _));
    }

    private static EntriesViewModel Open(RenderedShell shell)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.OfType<EntryRow>().Single(row => row.Title == _github.Title);
        shell.Settle();
        return entries;
    }

    private static FieldRow Row(RenderedShell shell, string label) =>
        shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.Label == label && row.IsEffectivelyVisible);

    private static void Ask(RenderedShell shell, string field)
    {
        Row(shell, field).Focus(NavigationMethod.Tab);
        shell.Window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        shell.Settle();
        Assert.True(shell.Named<Border>("DeleteField").IsEffectivelyVisible, "Delete did not ask");
    }
}
