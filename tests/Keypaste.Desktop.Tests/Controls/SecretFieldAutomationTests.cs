using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Items;
using Keypaste.Desktop.Views.Projects;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>
/// The item, custom-field, API-key and env value fields, asked the same questions the master-password fields are asked, and
/// asked what the paste gesture actually does.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why not lean on <see cref="MaskedInputAutomationTests"/>.</b> These are the same control, and
/// that is exactly why they need their own evidence: a field inherits the class and its template,
/// not the surface it ends up with. Most of these live inside <c>DataTemplate</c>s, beside
/// labels, notes and buttons that the unlock screen does not have, and the sweep runs over the
/// whole screen.
/// </para>
/// <para>
/// <b>The gesture is driven through the window rather than through
/// <see cref="ISecretSink.Paste"/>.</b> Calling the view model directly would prove nothing about
/// the binding, the modifier or the editor the field hands the keyboard to, and it is those three that
/// decide whether the unlock field can be pasted into.
/// </para>
/// </remarks>
[Trait("Level", "UI")]
public sealed class SecretFieldAutomationTests
{
    private const string _master = "correct horse battery staple";

    // Same length, no character in common: two secrets whose automation surfaces must be equal.
    private const string _alpha = "aaaaaaaaaaaaaaaa";
    private const string _beta = "bbbbbbbbbbbbbbbb";

    private const string _fixture = "SENTINEL-ENTRY-SECRET-9c41ba";

    [Fact]
    public Task The_new_entry_password_surface_depends_on_the_length_and_not_the_characters() =>
        HeadlessSession.On(() =>
        {
            using var screen = new EntriesScreen();
            screen.BeginAdd();

            Assert.Equal(_alpha.Length, Differential(screen.Window, screen.NewEntryPassword).Length);
        });

    [Fact]
    public Task The_new_api_key_value_surface_depends_on_the_length_and_not_the_characters() =>
        HeadlessSession.On(() =>
        {
            using var screen = new EntriesScreen();
            screen.BeginAddKey();

            Assert.Equal(_alpha.Length, Differential(screen.Window, screen.NewItemKeyValue).Length);
        });

    [Fact]
    public Task The_replacement_password_surface_depends_on_the_length_and_not_the_characters() =>
        HeadlessSession.On(() =>
        {
            using var screen = new EntriesScreen();
            screen.BeginEdit();

            Assert.Equal(_alpha.Length, Differential(screen.Window, screen.ReplacementPassword).Length);
        });

    [Fact]
    public Task The_new_field_value_surface_depends_on_the_length_and_not_the_characters() =>
        HeadlessSession.On(() =>
        {
            using var screen = new EntriesScreen();
            screen.BeginAddField();

            Assert.Equal(_alpha.Length, Differential(screen.Window, screen.NewFieldValue).Length);
        });

    [Fact]
    public Task The_edited_field_value_surface_depends_on_the_length_and_not_the_characters() =>
        HeadlessSession.On(() =>
        {
            using var screen = new EntriesScreen();
            screen.BeginEditField();

            Assert.Equal(_alpha.Length, Differential(screen.Window, screen.EditedFieldValue).Length);
        });

    [Fact]
    public Task The_new_keys_value_surface_depends_on_the_length_and_not_the_characters() =>
        HeadlessSession.On(() =>
        {
            using var screen = new EnvScreen();
            screen.BeginAdd();

            Assert.Equal(_alpha.Length, Differential(screen.Window, screen.NewKeyValue).Length);
        });

    [Fact]
    public Task The_edited_cells_value_surface_depends_on_the_length_and_not_the_characters() =>
        HeadlessSession.On(() =>
        {
            using var screen = new EnvScreen();
            screen.BeginCell();

            Assert.Equal(_alpha.Length, Differential(screen.Window, screen.CellValue).Length);
        });

    /// <summary>
    /// The anti-vacuity guard for the differentials: the mask reaches the tree, so each of
    /// them is comparing something rather than two empty lists.
    /// </summary>
    [Fact]
    public Task The_mask_reaches_the_automation_tree_for_every_new_field() => HeadlessSession.On(() =>
    {
        using var entries = new EntriesScreen();
        entries.BeginAdd();
        Type(entries.Window, entries.NewEntryPassword, _fixture);
        AssertShowsTheMask(entries.NewEntryPassword);

        entries.BeginEdit();
        Type(entries.Window, entries.ReplacementPassword, _fixture);
        AssertShowsTheMask(entries.ReplacementPassword);

        using var added = new EntriesScreen();
        added.BeginAddField();
        Type(added.Window, added.NewFieldValue, _fixture);
        AssertShowsTheMask(added.NewFieldValue);

        using var fields = new EntriesScreen();
        fields.BeginEditField();
        Type(fields.Window, fields.EditedFieldValue, _fixture);
        AssertShowsTheMask(fields.EditedFieldValue);

        using var env = new EnvScreen();
        env.BeginAdd();
        Type(env.Window, env.NewKeyValue, _fixture);
        AssertShowsTheMask(env.NewKeyValue);

        env.BeginCell();
        Type(env.Window, env.CellValue, _fixture);
        AssertShowsTheMask(env.CellValue);
    });

    /// <summary>
    /// Nothing anywhere on either screen carries what was typed, not only the field itself. A
    /// note, a label or a button that grew a binding to the value would be caught here.
    /// </summary>
    [Fact]
    public Task Nothing_on_either_screen_exposes_what_was_typed() => HeadlessSession.On(() =>
    {
        using var entries = new EntriesScreen();
        entries.BeginAdd();
        Type(entries.Window, entries.NewEntryPassword, _fixture);
        AutomationSurface.AssertNothingExposes(entries.Window, _fixture);

        // An API key's value, the other secret New item takes.
        using var key = new EntriesScreen();
        key.BeginAddKey();
        Type(key.Window, key.NewItemKeyValue, _fixture);
        AutomationSurface.AssertNothingExposes(key.Window, _fixture);

        entries.BeginEdit();
        Type(entries.Window, entries.ReplacementPassword, _fixture);
        AutomationSurface.AssertNothingExposes(entries.Window, _fixture);

        using var added = new EntriesScreen();
        added.BeginAddField();
        Type(added.Window, added.NewFieldValue, _fixture);
        AutomationSurface.AssertNothingExposes(added.Window, _fixture);

        using var fields = new EntriesScreen();
        fields.BeginEditField();
        Type(fields.Window, fields.EditedFieldValue, _fixture);
        AutomationSurface.AssertNothingExposes(fields.Window, _fixture);

        using var env = new EnvScreen();
        env.BeginAdd();
        Type(env.Window, env.NewKeyValue, _fixture);
        AutomationSurface.AssertNothingExposes(env.Window, _fixture);

        env.BeginCell();
        Type(env.Window, env.CellValue, _fixture);
        AutomationSurface.AssertNothingExposes(env.Window, _fixture);
    });

    /// <summary>
    /// The gesture itself: the platform's paste keystroke fills the buffer behind the field, and
    /// nothing of what arrived is on the screen afterwards.
    /// </summary>
    [Fact]
    public Task The_paste_gesture_fills_the_field_it_was_pressed_in() => HeadlessSession.On(async () =>
    {
        using var screen = new EntriesScreen();
        screen.Clipboard.Plant(_fixture);
        screen.BeginAdd();

        await Paste(screen.Window, screen.NewEntryPassword);

        Assert.Equal(1, screen.Clipboard.ReadCount);
        Assert.Equal(_fixture.Length, screen.Model.NewItem!.Password.MaskedLength);
        AutomationSurface.AssertNothingExposes(screen.Window, _fixture);
    });

    [Fact]
    public Task The_paste_gesture_fills_the_cell_being_edited() => HeadlessSession.On(async () =>
    {
        using var screen = new EnvScreen();
        screen.Clipboard.Plant(_fixture);
        screen.BeginCell();

        await Paste(screen.Window, screen.CellValue);

        Assert.Equal(1, screen.Clipboard.ReadCount);
        Assert.Equal(_fixture.Length, screen.Project.Table.EditText!.MaskedLength);
    });

    /// <summary>
    /// The master-password field answers the gesture through its own form rather than a sink: one
    /// trailing line break goes, and nothing of what arrived is on the screen.
    /// </summary>
    /// <remarks>
    /// The field is typed into afterwards and the length required to rise again, so the paste left
    /// the field taking keystrokes after it.
    /// </remarks>
    [Fact]
    public Task The_unlock_field_takes_the_paste_gesture() => HeadlessSession.On(async () =>
    {
        using var screen = new UnlockScreen();
        screen.Clipboard.Plant(_master + "\n");

        await Paste(screen.Window, screen.Password);

        Assert.True(screen.Password.CanPaste);
        Assert.Same(screen.Model.MasterInput, screen.Password.Sink);
        Assert.Equal(1, screen.Clipboard.ReadCount);
        Assert.Equal(_master.Length, screen.Model.MaskedLength);
        AutomationSurface.AssertNothingExposes(screen.Window, _master);

        screen.Window.KeyTextInput(_alpha);
        Assert.Equal(_master.Length + _alpha.Length, screen.Model.MaskedLength);
    });

    /// <summary>What no keyboard can type is refused whole, and the screen says so.</summary>
    [Fact]
    public Task The_unlock_field_refuses_a_paste_no_keyboard_could_type() => HeadlessSession.On(async () =>
    {
        using var screen = new UnlockScreen();
        screen.Clipboard.Plant("correct\thorse");

        await Paste(screen.Window, screen.Password);

        Assert.Equal(0, screen.Model.MaskedLength);
        Assert.Equal(SecretField.NoteFor(PasteOutcome.Refused), screen.Model.Message);
    });

    /// <summary>
    /// The differential itself: one secret, cleared, then another, with the two surfaces required
    /// to match.
    /// </summary>
    /// <returns>What was typed the second time, so a caller can assert the field was not empty.</returns>
    private static string Differential(Window window, Control field)
    {
        AssertNamedByPurpose(field);

        // An editor in place starts from the stored value, so both secrets are typed from empty.
        if (field is SecretEditor { Sink: { } stored })
        {
            stored.Clear();
        }

        Type(window, field, _alpha);
        var first = AutomationSurface.Of(field);
        AssertNamedByPurpose(field);

        // Through the sink: Escape would also cancel the form the field stands in, or restore the field being edited.
        var sink = field is SecretEditor editor ? editor.Sink! : ((MaskedInput)field).Sink!;
        sink.Clear();
        Assert.Equal(0, field is SecretEditor ? ((SecretEditor)field).Sink!.Length : ((MaskedInput)field).MaskedLength);

        window.KeyTextInput(_beta);
        var second = AutomationSurface.Of(field);
        AssertNamedByPurpose(field);

        Assert.Equal(first, second);
        return _beta;
    }

    // A stored secret's editor is named by its field, which its view sets; a masked input as AutomationSurface holds every one.
    private static void AssertNamedByPurpose(Control field)
    {
        if (field is MaskedInput masked)
        {
            AutomationSurface.AssertNamedByPurpose(masked);
            return;
        }

        var name = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(field).GetName();
        Assert.False(string.IsNullOrWhiteSpace(name), $"{field.Name} has no accessible name");
        Assert.Equal(Avalonia.Automation.AutomationProperties.GetName(field), name);
    }

    /// <summary>The anti-vacuity guard: a masked input publishes its mask, so the sweep compares something; an editor in place publishes no mask at all, so its buffer is what shows the keys arrived.</summary>
    private static void AssertShowsTheMask(Control field)
    {
        if (field is SecretEditor editor)
        {
            Assert.True(editor.Sink!.Length >= _fixture.Length, "the keys typed did not reach the editor's buffer");
            Assert.DoesNotContain(AutomationSurface.Of(field), entry => entry.Text.Contains('•', StringComparison.Ordinal));
            return;
        }

        var surface = AutomationSurface.Of(field).Select(entry => entry.Text).ToList();

        Assert.Contains(_fixture.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), surface, StringComparer.Ordinal);
    }

    private static void Type(Window window, Control field, string text)
    {
        field.Focus();
        window.KeyTextInput(text);
    }

    private static async Task Paste(Window window, Control field)
    {
        field.Focus();
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();

        await (field is SecretEditor editor ? editor.PasteCompleted : ((MaskedInput)field).PasteCompleted);
    }

    /// <summary>A vault with an entry and a project, and a session holding it open.</summary>
    private abstract class Screen : IDisposable
    {
        private readonly string _directory;

        protected Screen()
        {
            _directory = Directory.CreateTempSubdirectory("keypaste-secret-field-").FullName;
            var path = Path.Combine(_directory, "vault.kdbx");

            using (var vault = ClaimedVault.Create(path, _master))
            {
                vault.AddEntry(new VaultEntry { Title = "github", Username = "me", Password = "gh" });
                vault.SetFields(new EntryName(string.Empty, "github"), [new FieldWrite("API_TOKEN", "tok")]);
                ProjectVariables.Set(vault, "billing", "STRIPE_KEY", "sk");
                vault.Save();
            }

            Session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, Session.TryUnlock(path, master.Value));
            }

            Clipboard = new FakeClipboard();
            Countdown = new ClipboardCountdown(Clipboard, new ManualClock(AppClock.Start));
        }

        internal AppVaultSession Session { get; }

        internal ClipboardCountdown Countdown { get; }

        internal FakeClipboard Clipboard { get; }

        internal Window Window { get; private set; } = null!;

        public virtual void Dispose()
        {
            Countdown.Dispose();
            Session.Dispose();

            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        /// <summary>Shows a view over this session's vault and lets the dispatcher settle.</summary>
        protected void Show(Control content)
        {
            Window = new Window { Content = content };
            Window.Show();
            Drain();
        }

        /// <summary>
        /// Runs the posted work a template materialization leaves behind, so a field that has just
        /// become visible is in the tree by the time it is looked for.
        /// </summary>
        protected static void Drain() => Dispatcher.UIThread.RunJobs();

        // A row's template repeats a name in every row, so where it does, the one that shows.
        protected MaskedInput Field(string name)
        {
            var named = Window.GetVisualDescendants().OfType<MaskedInput>().Where(input => input.Name == name).ToList();
            return named.Count == 1 ? named[0] : named.Single(input => input.IsEffectivelyVisible);
        }
    }

    private sealed class EntriesScreen : Screen
    {
        internal EntriesScreen()
        {
            Model = new EntriesViewModel(Session, Countdown);
            // New item and a field's edit both open in place in the item pane.
            Show(new EntriesView { DataContext = Model });
        }

        internal EntriesViewModel Model { get; }

        internal MaskedInput NewEntryPassword => Field("NewEntryPassword");

        internal MaskedInput NewItemKeyValue => Field("NewItemKeyValue");

        internal SecretEditor ReplacementPassword => Editor("ReplacementPassword");

        /// <summary>The value of the field Add field adds in place.</summary>
        internal SecretEditor NewFieldValue =>
            Window.GetVisualDescendants().OfType<SecretEditor>().Single(input => input.Name == "EditedFieldValue" && input.DataContext is EditedFieldRow { IsNew: true });

        internal SecretEditor EditedFieldValue => Editor("EditedFieldValue");

        private SecretEditor Editor(string name) =>
            Window.GetVisualDescendants().OfType<SecretEditor>().Single(input => input.Name == name && input.IsEffectivelyVisible);

        /// <summary>Selects an entry and chooses Add field, which starts a new field in place that, unnamed, starts hidden (SECURITY, the desktop app).</summary>
        internal void BeginAddField()
        {
            Model.Selected = Model.Rows.Single(row => row.Title == "github");
            Drain();
            Model.Detail!.BeginAddFieldCommand.Press();
            Drain();
            Assert.Equal(Keypaste.Core.FieldType.Secret, Model.Detail.EditedFields.Single(row => row.IsNew).Type);
        }

        /// <summary>Selects an entry and edits its one custom field in place.</summary>
        internal void BeginEditField()
        {
            Model.Selected = Model.Rows.Single(row => row.Title == "github");
            Drain();
            Model.Detail!.EditCommand.Press();
            Drain();
        }

        /// <summary>Opens the add form with generation off, which is what shows the field.</summary>
        internal void BeginAdd()
        {
            var form = NewItemForm.Open(Model);
            form.GeneratePassword = false;
            Drain();
        }

        /// <summary>Opens New item on the API key template, which shows the key's value field.</summary>
        internal void BeginAddKey()
        {
            NewItemForm.Open(Model, template: ItemTemplate.ApiKey);
            Drain();
        }

        /// <summary>Selects an entry and edits its password in place.</summary>
        internal void BeginEdit()
        {
            Model.Selected = Model.Rows.Single(row => row.Title == "github");
            Drain();
            Model.Detail!.EditCommand.Press();
            Drain();
        }

        public override void Dispose()
        {
            Model.Dispose();
            base.Dispose();
        }
    }

    private sealed class EnvScreen : Screen
    {
        internal EnvScreen()
        {
            Model = new EnvSetsViewModel(Session, Countdown);
            Show(new EnvSetsView { DataContext = Model });
            Model.OpenCommand.Press("billing");
            Drain();
        }

        internal EnvSetsViewModel Model { get; }

        internal EnvProjectViewModel Project => Model.OpenProject!;

        internal SecretEditor NewKeyValue => Window.GetVisualDescendants().OfType<TableNewKey>().Single().GetVisualDescendants().OfType<SecretEditor>().First();

        internal SecretEditor CellValue => Window.GetVisualDescendants().OfType<SecretEditor>().Single(input => input.Name == "CellEditor");

        internal void BeginAdd()
        {
            Project.Table.AddKey("NEW_KEY");
            Drain();
        }

        internal void BeginCell()
        {
            Project.Table.CancelNewKey();
            Project.Table.BeginEdit(Project.Table.Find("STRIPE_KEY")!["dev"]);
            Project.Table.EditText!.Clear();
            Drain();
        }

        public override void Dispose()
        {
            Model.Dispose();
            base.Dispose();
        }
    }

    /// <summary>
    /// The unlock screen, with a vault remembered so its password field is live.
    /// </summary>
    /// <remarks>
    /// Built on a locked session rather than on <see cref="Screen"/>: the field only accepts a
    /// keystroke when there is a vault to unlock, and a screen whose session was already open would
    /// make the refusal below true for the wrong reason.
    /// </remarks>
    private sealed class UnlockScreen : IDisposable
    {
        private readonly TempVault _fixture = new();
        private readonly AppVaultSession _session;

        internal UnlockScreen()
        {
            _fixture.RememberSelf();
            _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
            Model = new UnlockViewModel(_session, _fixture.Home, new FakeVaultFilePicker(), () => { }, paste: Clipboard.TryPasteIntoAsync);

            Window = new Window { Content = new UnlockView { DataContext = Model } };
            Window.Show();

            // Focus is posted at Background priority, so let the dispatcher drain before typing.
            Dispatcher.UIThread.RunJobs();
        }

        internal FakeClipboard Clipboard { get; } = new();

        internal Window Window { get; }

        internal UnlockViewModel Model { get; }

        internal MaskedInput Password =>
            Window.GetVisualDescendants().OfType<MaskedInput>().Single(input => input.Name == "Password");

        public void Dispose()
        {
            Model.Dispose();
            _session.Dispose();
            _fixture.Dispose();
        }
    }
}
