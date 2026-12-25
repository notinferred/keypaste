using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>The app's keys while a sheet of Trash or Security covers the window: none acts on the page behind it.</summary>
[Trait("Level", "UI")]
public sealed class CommandsBehindSheetsTests
{
    private static readonly EntryName _database = new("services", "Database");

    // Move to Trash, Duplicate, New item, Find and the first place's.
    public static TheoryData<PhysicalKey> Keys { get; } = [PhysicalKey.Backspace, PhysicalKey.D, PhysicalKey.N, PhysicalKey.F, PhysicalKey.Digit1];

    [Theory]
    [MemberData(nameof(Keys))]
    public Task Trash_question_keeps_the_keys_from_the_page_behind(PhysicalKey key) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-trash-keys-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "one", Password = RenderedShell.Current });
            vault.RemoveEntry(new EntryName(string.Empty, "one"));
        });
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        trash.Selected = trash.Rows[0];
        shell.Settle();
        shell.Tap(shell.Named<Button>("PurgeButton"));

        AssertNothingHappens(shell, key, "CancelTrashConfirmation");
        Assert.True(trash.IsConfirming);

        trash.CancelConfirmCommand.Execute(null);
        shell.Settle();
        AssertActsAgain(shell, key);
    });

    [Theory]
    [MemberData(nameof(Keys))]
    public Task Guessed_type_question_keeps_the_keys_from_the_page_behind(PhysicalKey key) => HeadlessSession.On(async () =>
    {
        // With a second vault the session has a home, where the type an agent goes by is kept.
        using var shell = new RenderedShell("keypaste-security-keys-", vault =>
        {
            vault.AddEntry(new VaultEntry { GroupPath = _database.GroupPath, Title = _database.Title, Password = RenderedShell.Current });
            vault.SetFields(_database, [new FieldWrite("DB_HOST", "db.internal", Protect: false, Type: FieldType.Text, TypeGuessed: true)]);
        }, secondVault: "other");
        Assert.Null(shell.Session.ConfirmTypes(_database, [("DB_HOST", FieldType.Secret)]));
        var security = shell.Show<RecommendationsViewModel>(DestinationKind.Recommendations);
        await security.Checking;
        shell.Settle();
        security.ChosenSection = security.Sections.Single(section => section.Finding?.Page is GuessedFieldRow);
        shell.Settle();
        shell.Tap(shell.Named<Button>("ConfirmGuessedType"));
        Assert.True(security.ShowsLoosening);

        AssertNothingHappens(shell, key, "CancelLoosening");
        Assert.True(security.ShowsLoosening);

        security.Loosening!.Cancel.Execute(null);
        shell.Settle();
        AssertActsAgain(shell, key);
    });

    private static void AssertNothingHappens(RenderedShell shell, PhysicalKey key, string cancel)
    {
        var (page, menus) = (shell.Shell.Content, 0);
        void Count(object? sender, EventArgs e) => menus++;
        shell.Shell.NewMenuRequested += Count;
        var focused = shell.Window.FocusManager!.GetFocusedElement();
        PressKey(shell, key);
        shell.Shell.NewMenuRequested -= Count;

        Assert.Equal(0, menus);
        Assert.Same(page, shell.Shell.Content);
        Assert.Same(focused, shell.Window.FocusManager!.GetFocusedElement());
        Assert.Contains(shell.Window.GetVisualDescendants().OfType<Button>(), button => button.Name == cancel && button.IsEffectivelyVisible);
    }

    // Move to Trash and Duplicate act on an item in the list, which neither page has.
    private static void AssertActsAgain(RenderedShell shell, PhysicalKey key)
    {
        var (gesture, acts) = key switch
        {
            PhysicalKey.N => (Key.N, true),
            PhysicalKey.F => (Key.F, true),
            PhysicalKey.Digit1 => (Key.D1, true),
            PhysicalKey.D => (Key.D, false),
            _ => (Key.Back, false),
        };
        Assert.Equal(acts, shell.Commands.ForChord(gesture, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) is not null);
    }

    private static void PressKey(RenderedShell shell, PhysicalKey key)
    {
        // Move to Trash is Command+Backspace on a Mac and Delete alone elsewhere.
        if (key == PhysicalKey.Backspace && !OperatingSystem.IsMacOS())
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        }
        else
        {
            shell.PressCommand(key);
        }

        shell.Settle();
    }
}
