using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// New item's username box keeps to its row's end, as Edit's does, so the usernames this vault uses that hold what is typed show in a list under
/// it as one types: Down and Enter take one, Escape dismisses the list and keeps what was typed, and no secret reaches it.
/// </summary>
[Trait("Level", "UI")]
public sealed class UsernameSuggestionsKeyboardTests
{
    private const string _password = "SENTINEL-MAIL-PASSWORD-91c4e2";

    [Fact]
    public Task Typing_lists_the_matches_under_the_row_and_Down_and_Enter_take_one() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var entries, out var box);

        shell.Window.KeyTextInput("alex");
        RenderedShell.Drain();

        Assert.True(box.IsDropDownOpen, "no list of matches opened under the username");
        Assert.Null(box.CompletionShown);
        Assert.Equal("alex", entries.NewItem!.Username);
        Assert.Contains("alex@example.com", entries.NewItem.SuggestedUsernamesSpoken, StringComparison.Ordinal);
        foreach (var secret in RenderedShell.Secrets.Append(_password))
        {
            AutomationSurface.AssertNothingExposes(shell.Window, secret);
        }

        Press(shell, PhysicalKey.ArrowDown);
        Press(shell, PhysicalKey.Enter);

        Assert.False(box.IsDropDownOpen);
        Assert.Equal("alex@example.com", entries.NewItem.Username);
        Assert.True(box.IsKeyboardFocusWithin);
        Assert.True(entries.IsAdding);
    });

    [Fact]
    public Task Part_of_a_username_lists_every_match_in_the_list() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var entries, out var box);

        shell.Window.KeyTextInput("example");
        RenderedShell.Drain();

        Assert.True(box.IsDropDownOpen);
        Assert.Null(box.CompletionShown);
        Assert.Equal(["alex@example.com", "ops@example.com"], entries.NewItem!.SuggestedUsernames);
        Assert.DoesNotContain("mono", box.Classes);

        Press(shell, PhysicalKey.ArrowDown);
        Press(shell, PhysicalKey.ArrowDown);
        Press(shell, PhysicalKey.Enter);

        Assert.False(box.IsDropDownOpen);
        Assert.Equal("ops@example.com", entries.NewItem.Username);
        Assert.True(entries.IsAdding);
    });

    [Fact]
    public Task Escape_dismisses_the_list_and_keeps_what_was_typed() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var entries, out var box);

        shell.Window.KeyTextInput("alex");
        RenderedShell.Drain();
        Assert.True(box.IsDropDownOpen);

        Press(shell, PhysicalKey.Escape);

        Assert.False(box.IsDropDownOpen);
        Assert.Equal("alex", entries.NewItem!.Username);
        Assert.True(entries.IsAdding);
    });

    [Fact]
    public void The_completion_is_the_first_match_that_starts_with_what_is_typed()
    {
        string[] matching = ["ops@alex.test", "Alex@example.com", "alex.r@example.com"];

        Assert.Equal("Alex@example.com", UsernameSuggestions.Completion("alex", matching));
        Assert.Null(UsernameSuggestions.Completion("example", matching));
        Assert.Null(UsernameSuggestions.Completion(string.Empty, matching));
        Assert.Null(UsernameSuggestions.Completion("alex@example.com", ["alex@example.com"]));
        Assert.StartsWith("Completes to Alex@example.com", UsernameSuggestions.Spoken("alex", matching), StringComparison.Ordinal);
        Assert.StartsWith("3 usernames", UsernameSuggestions.Spoken("example", matching), StringComparison.Ordinal);
    }

    private static RenderedShell Open(out EntriesViewModel entries, out UsernameBox box)
    {
        var shell = new RenderedShell(
            "keypaste-username-suggestions-",
            vault =>
            {
                vault.AddEntry(new VaultEntry { Title = "mail", Username = "alex@example.com", Password = _password });
                vault.AddEntry(new VaultEntry { Title = "ops", Username = "ops@example.com", Password = _password });
            });
        entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddCommand.Execute(null);
        RenderedShell.Drain();

        box = shell.Named<UsernameBox>("NewEntryUsername");
        box.GetVisualDescendants().OfType<TextBox>().First().Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        return shell;
    }

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();
    }
}
