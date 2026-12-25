using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>The app's keys while a place's sheet covers the window, or a question its item: none acts on the page behind it.</summary>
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
        AssertActsAgain(shell, key, onItem: false);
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
        // An agent gets the field without asking, so Security lists it though a Secret is held for it.
        shell.LetHaveSecrets("claude-code");
        Assert.Null(shell.Session.ConfirmTypes(_database, [("DB_HOST", FieldType.Secret)]));
        var security = shell.Show<RecommendationsViewModel>(DestinationKind.Recommendations);
        await security.Checking;
        shell.Settle();
        security.ChosenSection = security.Sections.Single(section => section.Finding?.Page is GuessedFieldRow { Field: "DB_HOST" });
        shell.Settle();
        shell.Tap(shell.Named<Button>("ConfirmGuessedType"));
        Assert.True(security.ShowsLoosening);

        AssertNothingHappens(shell, key, "CancelLoosening");
        Assert.True(security.ShowsLoosening);

        security.Loosening!.Cancel.Execute(null);
        shell.Settle();
        AssertActsAgain(shell, key, onItem: false);
    });

    [Theory]
    [MemberData(nameof(Keys))]
    public Task Item_type_question_keeps_the_keys_from_the_item_behind(PhysicalKey key) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-type-keys-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.Single(row => row.Title == "github");
        shell.Settle();
        var detail = items.Detail!;
        detail.Fields.Single(row => row.Name == "API_TOKEN").TypeAndRulesCommand!.Execute(null);
        var asText = detail.TypeAndRules!.Menu.Options.Single(option => option.Type == FieldType.Text);
        asText.Command.Execute(asText);
        shell.Settle();
        Assert.True(detail.ShowsLoosening);

        AssertNothingHappens(shell, key, "CancelLoosening");
        Assert.True(detail.ShowsLoosening);
        Assert.Same(detail, items.Detail);
        Assert.Single(items.Rows, row => row.Title == "github");

        detail.Loosening!.Cancel.Execute(null);
        shell.Settle();
        AssertActsAgain(shell, key, onItem: true);
    });

    [Theory]
    [MemberData(nameof(Keys))]
    public Task Sign_in_sheet_keeps_the_keys_from_Settings_behind(PhysicalKey key) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-sign-in-keys-");
        var settings = shell.Show<SettingsViewModel>(DestinationKind.Settings);
        settings.Section = SettingsSectionChoice.Account;
        shell.Settle();

        // Only the service's answer starts a wait, so the test sets the state that answer leaves.
        var waiting = typeof(AccountSignInViewModel).GetProperty(nameof(AccountSignInViewModel.IsWaiting), BindingFlags.Instance | BindingFlags.NonPublic)!;
        waiting.SetValue(settings.Account!.SignIn, true);
        shell.Settle();

        AssertNothingHappens(shell, key, "AccountCancelSignIn");

        waiting.SetValue(settings.Account.SignIn, false);
        shell.Settle();
        AssertActsAgain(shell, key, onItem: false);
    });

    [Theory]
    [MemberData(nameof(Keys))]
    public Task Crash_report_sheet_keeps_the_keys_from_Diagnostics_behind(PhysicalKey key) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-report-keys-");
        shell.Shell.Crashes!.SetSending(true);
        shell.Shell.Crashes.Crash(new InvalidOperationException("sample"));
        var report = Assert.Single(shell.Show<DiagnosticsViewModel>(DestinationKind.Diagnostics).Reports);
        report.ViewCommand.Execute(null);
        shell.Settle();

        AssertNothingHappens(shell, key, "CrashReportJson");
        Assert.True(report.IsViewing);

        report.CloseViewCommand.Execute(null);
        shell.Settle();
        AssertActsAgain(shell, key, onItem: false);
    });

    /// <summary>A one-time code's setup is counted by the window as a sheet, and the question before a field is deleted as a form of the item's.</summary>
    [Theory]
    [MemberData(nameof(Keys))]
    public Task Code_setup_keeps_the_keys_from_the_item_behind(PhysicalKey key) =>
        AssertItemWaits(key, "NewTotp", detail => detail.BeginSetTotpCommand.Execute(null), detail => detail.IsSettingTotp, detail => detail.CancelSetTotpCommand.Execute(null));

    [Theory]
    [MemberData(nameof(Keys))]
    public Task Delete_question_keeps_the_keys_from_the_item_behind(PhysicalKey key) =>
        AssertItemWaits(key, "KeepField", detail => detail.BeginRemoveField(detail.Fields.Single(row => row.Name == "API_TOKEN")), detail => detail.IsRemovingField, detail => detail.CancelRemoveFieldCommand.Execute(null));

    private static Task AssertItemWaits(PhysicalKey key, string part, Action<EntryDetailViewModel> open, Func<EntryDetailViewModel, bool> isOpen, Action<EntryDetailViewModel> close) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-keys-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.Single(row => row.Title == "github");
        shell.Settle();
        var detail = items.Detail!;
        open(detail);
        shell.Settle();
        Assert.True(isOpen(detail));

        AssertNothingHappens(shell, key, part);
        Assert.True(isOpen(detail));
        Assert.Same(detail, items.Detail);
        Assert.Single(items.Rows, row => row.Title == "github");

        close(detail);
        shell.Settle();
        Assert.False(isOpen(detail));
        AssertActsAgain(shell, key, onItem: true);
    });

    private static void AssertNothingHappens(RenderedShell shell, PhysicalKey key, string part)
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
        Assert.Contains(shell.Window.GetVisualDescendants().OfType<Control>(), control => control.Name == part && control.IsEffectivelyVisible);
    }

    // Move to Trash and Duplicate act on an item in the list, which only its own page has.
    private static void AssertActsAgain(RenderedShell shell, PhysicalKey key, bool onItem)
    {
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        var (gesture, held, acts) = key switch
        {
            PhysicalKey.N => (Key.N, command, true),
            PhysicalKey.F => (Key.F, command, true),
            PhysicalKey.Digit1 => (Key.D1, command, true),
            PhysicalKey.D => (Key.D, command, onItem),
            _ => OperatingSystem.IsMacOS() ? (Key.Back, command, onItem) : (Key.Delete, KeyModifiers.None, onItem),
        };
        Assert.Equal(acts, shell.Commands.ForChord(gesture, held) is not null);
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
