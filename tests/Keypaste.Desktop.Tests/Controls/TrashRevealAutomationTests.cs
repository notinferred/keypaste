using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>A deleted item's password in Trash: dots until its eye shows it, and a screen that says nothing different while it does.</summary>
/// <remarks>As <see cref="HistoryRevealAutomationTests"/> does for a revision, this proves the screen around the shared masked control.</remarks>
[Trait("Level", "UI")]
public sealed class TrashRevealAutomationTests
{
    private const string _master = "correct horse battery staple";
    private const string _password = "SENTINEL-TRASH-PASSWORD-6a1d";
    private const string _notes = "SENTINEL-TRASH-NOTES-93be";

    [Fact]
    public Task Revealing_a_deleted_items_password_changes_nothing_the_accessibility_bus_can_read() => HeadlessSession.On(() =>
    {
        using var screen = new TrashScreen();
        var cell = screen.Cell("Password");
        Assert.Equal(new string('•', RevealedValue.MaskDots), cell.Rendered);
        Assert.Equal(new string('•', RevealedValue.MaskDots), screen.Cell("Notes").Rendered);
        var atRest = AutomationSurface.OutsideTheToggles(screen.Window);

        screen.Toggle("Password").Toggle();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(_password, cell.Rendered);
        Assert.Equal(atRest, AutomationSurface.OutsideTheToggles(screen.Window));
        Assert.Contains(atRest, entry => entry.Text.Contains("newsletter@acme.dev", StringComparison.Ordinal));
        AutomationSurface.AssertNothingExposes(screen.Window, _password);
        AutomationSurface.AssertNothingExposes(screen.Window, _notes);
        Assert.IsType<NoneAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(cell));

        screen.Toggle("Password").Toggle();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new string('•', RevealedValue.MaskDots), cell.Rendered);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Letting_go_of_the_item_or_locking_takes_a_shown_password_off_the_screen(bool locks) => HeadlessSession.On(() =>
    {
        using var screen = new TrashScreen();
        var cell = screen.Cell("Password");
        cell.BeginReveal();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(_password, cell.Rendered);

        if (locks)
        {
            screen.Context.Session.Lock(VaultLockReason.Manual);
            screen.Trash.Dispose();
        }
        else
        {
            screen.Trash.CloseDetailCommand.Execute(null);
        }

        Dispatcher.UIThread.RunJobs();

        Assert.False(cell.IsRevealed);
        Assert.NotEqual(_password, cell.Rendered);
        AutomationSurface.AssertNothingExposes(screen.Window, _password);
    });

    /// <summary>A row takes the item pane's reading keys, Return to copy and the reveal chord, and nothing on it can be typed in.</summary>
    [Fact]
    public Task A_row_is_read_from_the_keyboard_and_can_not_be_edited() => HeadlessSession.On(() =>
    {
        using var screen = new TrashScreen();
        var row = screen.Row("Password");
        row.Focus(NavigationMethod.Tab);
        Dispatcher.UIThread.RunJobs();

        screen.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        screen.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(_password, screen.Context.Clipboard.Content);

        Assert.DoesNotContain(screen.Window.GetVisualDescendants(), control => control is TextBox or SecretEditor);
        Assert.Equal("newsletter@acme.dev", screen.Row("Username").GetVisualDescendants().OfType<SelectableValueText>().First(text => text.IsEffectivelyVisible).Text);
    });

    private sealed class TrashScreen : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-trash-reveal-").FullName;

        internal TrashScreen()
        {
            var path = Path.Combine(_directory, "vault.kdbx");

            using (var vault = ClaimedVault.Create(path, _master))
            {
                vault.AddEntry(new VaultEntry { Title = "old-newsletter-key", Username = "newsletter@acme.dev", Password = _password, Notes = _notes });
                Assert.True(vault.SetNoteHidden(new EntryName(string.Empty, "old-newsletter-key"), "Notes", hidden: true));
                Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName(string.Empty, "old-newsletter-key")));
                vault.Save();
            }

            Context = new UnlockedScreens(path, _master);
            Trash = new TrashViewModel(Context.Session, Context.Countdown);
            Window = new Window { Width = 1000, Height = 700, Content = new TrashView { DataContext = Trash } };
            Window.Show();
            Trash.Selected = Trash.Rows[0];
            Dispatcher.UIThread.RunJobs();
        }

        internal UnlockedScreens Context { get; }

        internal TrashViewModel Trash { get; }

        internal Window Window { get; }

        internal FieldRow Row(string label) => Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.Label == label && row.IsEffectivelyVisible);

        internal RevealedValue Cell(string label) => Row(label).GetVisualDescendants().OfType<RevealedValue>().First(cell => cell.IsEffectivelyVisible);

        internal RevealButton Toggle(string label) => Row(label).GetVisualDescendants().OfType<CopyableValue>().First(value => value.IsEffectivelyVisible).RevealToggle;

        public void Dispose()
        {
            Window.Close();
            Trash.Dispose();
            Context.Dispose();
            Directory.Delete(_directory, recursive: true);
        }
    }
}
