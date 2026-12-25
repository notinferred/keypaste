using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Clipboard;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Clipboard;

/// <summary>
/// Every surface that holds a secret copies it the same way and loses it the same way:
/// the current password, an env value and a history revision. Each copy, and the opening
/// of a web address, fills in the value's KeePass placeholders from its own item, and one keypaste
/// cannot fill leaves the clipboard as it was.
/// </summary>
/// <remarks>
/// <para>
/// Driven through the rendered shell: the drawn Copy button is pressed with the keyboard, the
/// shell's own countdown puts the value on the clipboard through <see cref="AvaloniaClipboard"/>,
/// and the headless platform's clipboard is what is read back. The countdown's rules have their own
/// tests; what these hold is that each surface reaches them.
/// </para>
/// <para>
/// The lock is performed as <c>App.ShowUnlock</c> performs it: the session locks and the shell is
/// disposed, which is what gives the clipboard back.
/// </para>
/// </remarks>
[Trait("Level", "UI")]
public sealed class SecretCopyParityTests
{
    private const string _master = "correct horse battery staple";
    private const string _current = "SENTINEL-CURRENT-PASSWORD-5e1d7a";
    private const string _superseded = "SENTINEL-OLD-PASSWORD-4b8e21";
    private const string _envValue = "SENTINEL-ENV-VALUE-7d5e08";
    private const string _fieldValue = "SENTINEL-FIELD-VALUE-3a9c51";
    private const string _plainFieldValue = "SENTINEL-PLAIN-FIELD-6b2e40";
    private const string _deployKey = "SENTINEL-DEPLOY-KEY-8c3f17";
    private const string _dbPassword = "SENTINEL-DB-PASSWORD-2e94b6";
    private const string _before = "SENTINEL-ON-THE-CLIPBOARD-BEFORE-91d4a0";

    public static TheoryData<string> Surfaces => ["current", "env", "revision", "field", "plain-field"];

    public static TheoryData<string> Fills => ["current", "username", "url", "field", "revision", "env"];

    public static TheoryData<string, string> Refusals => new()
    {
        { "current", "holds the KeePass placeholder {REF:…}, which keypaste does not fill in" },
        { "username", "holds the KeePass placeholder {TOTP}, which keypaste does not fill in" },
        { "url", "holds the KeePass placeholder {TOTP}, which keypaste does not fill in" },
        { "field", "holds the KeePass placeholder {S:…}, which names no field of its item" },
        { "revision", "holds the KeePass placeholder {UUID}, which keypaste does not fill in" },
    };

    /// <summary>
    /// The preflight the rest depend on: the headless platform's clipboard holds what the adapter
    /// wrote, so the assertions below are about a clipboard and not about a stub that drops writes.
    /// </summary>
    [Fact]
    public Task The_headless_clipboard_round_trips_a_secret() => HeadlessSession.On(async () =>
    {
        var window = new Window();
        window.Show();
        var clipboard = new AvaloniaClipboard(window);

        Assert.True(await clipboard.TrySetSecretAsync(_current));
        Assert.Equal(ClipboardContents.Hash(_current), await ClipboardContents.HashAsync(window));

        Assert.True(await clipboard.TryClearAsync());
        Assert.NotEqual(ClipboardContents.Hash(_current), await ClipboardContents.HashAsync(window));

        window.Close();
    });

    [Theory]
    [MemberData(nameof(Surfaces))]
    public Task Each_surface_copies_with_the_countdown_and_the_countdown_clears_it(string surface) =>
        HeadlessSession.On(async () =>
        {
            using var screen = new ShellScreen();
            var value = await screen.Copy(surface);

            Assert.Equal(ClipboardContents.Hash(value), await ClipboardContents.HashAsync(screen.Window));
            Assert.True(screen.Shell.Clipboard.IsCounting);

            screen.Clock.Advance(ClipboardClear.DefaultWindow);
            await screen.Settle();

            Assert.False(screen.Shell.Clipboard.IsCounting);
            Assert.NotEqual(ClipboardContents.Hash(value), await ClipboardContents.HashAsync(screen.Window));
        });

    [Theory]
    [MemberData(nameof(Surfaces))]
    public Task Each_surface_is_cleared_by_clear_now(string surface) => HeadlessSession.On(async () =>
    {
        using var screen = new ShellScreen();
        var value = await screen.Copy(surface);
        Assert.Equal(ClipboardContents.Hash(value), await ClipboardContents.HashAsync(screen.Window));

        screen.Press(screen.Window.GetVisualDescendants().OfType<Button>()
            .Single(button => Equals(button.Content, "Clear now")));
        await screen.Settle();

        Assert.NotEqual(ClipboardContents.Hash(value), await ClipboardContents.HashAsync(screen.Window));
    });

    [Theory]
    [MemberData(nameof(Surfaces))]
    public Task Each_surface_is_cleared_by_the_lock(string surface) => HeadlessSession.On(async () =>
    {
        using var screen = new ShellScreen();
        var value = await screen.Copy(surface);
        Assert.Equal(ClipboardContents.Hash(value), await ClipboardContents.HashAsync(screen.Window));

        screen.Session.Lock(VaultLockReason.Manual);
        screen.Window.Content = null;
        screen.Shell.Dispose();
        await screen.Settle();

        Assert.NotEqual(ClipboardContents.Hash(value), await ClipboardContents.HashAsync(screen.Window));
    });

    /// <summary>
    /// Each copy hands on its value with its placeholders filled in from its own item, a revision
    /// from that revision's own fields, and counts it down, since what it filled in may be a secret.
    /// </summary>
    [Theory]
    [MemberData(nameof(Fills))]
    public Task Each_copy_fills_in_its_own_items_placeholders_and_counts_it_down(string surface) =>
        HeadlessSession.On(async () =>
        {
            using var screen = new ShellScreen();
            var value = await screen.CopyFilled(surface);

            Assert.Equal(ClipboardContents.Hash(value), await ClipboardContents.HashAsync(screen.Window));
            Assert.True(screen.Shell.Clipboard.IsCounting);
        });

    [Theory]
    [MemberData(nameof(Refusals))]
    public Task A_value_keypaste_cannot_fill_in_leaves_the_clipboard_as_it_was_and_says_why(string surface, string reason) =>
        HeadlessSession.On(async () =>
        {
            using var screen = new ShellScreen();
            Assert.True(await screen.Clipboard.TrySetPlainAsync(_before));

            var subject = await screen.CopyRefused(surface);

            Assert.False(screen.Shell.Clipboard.IsCounting);
            Assert.Equal(ClipboardContents.Hash(_before), await ClipboardContents.HashAsync(screen.Window));
            Assert.Equal($"{subject} {reason}, so it was not copied. Edit the item so keypaste can fill it in.", screen.Error);
        });

    /// <summary>A variable whose link gives no value shows its reason and no Copy button, and Copy value in either menu copies nothing and says why.</summary>
    [Theory]
    [InlineData("right-click")]
    [InlineData("menu bar")]
    public Task A_variable_whose_link_gives_no_value_says_why_and_its_menus_copy_nothing(string menu) =>
        HeadlessSession.On(async () =>
        {
            using var screen = new ShellScreen();
            Assert.True(await screen.Clipboard.TrySetPlainAsync(_before));
            var row = screen.OpenVariable("relay", "API_KEY");

            Assert.Equal("Its link lacks the item's ID; choose the item again", AutomationProperties.GetName(Assert.Single(Drawn<TextBlock>(row), text => text.Name == "BrokenWords")));
            Assert.Equal(["LinkVariable"], Drawn<Button>(row).Select(button => button.Name));
            Assert.Null(screen.Error);

            if (menu == "right-click")
            {
                screen.RightClickCopyValue(row);
            }
            else
            {
                screen.MenuBarCopyValue(row);
            }

            await screen.Settle();

            Assert.False(screen.Shell.Clipboard.IsCounting);
            Assert.Equal(ClipboardContents.Hash(_before), await ClipboardContents.HashAsync(screen.Window));
            Assert.Equal("API_KEY holds the KeePass placeholder {REF:…}, which keypaste does not fill in, so it was not copied. Edit the item so keypaste can fill it in.", screen.Error);
        });

    [Fact]
    public Task Opening_a_web_address_fills_it_in() => HeadlessSession.On(() =>
    {
        using var screen = new ShellScreen();

        // A ⌘-click, or a Ctrl-click off macOS, on the website opens it.
        screen.CommandClickUrl(screen.OpenEntry("ci"));

        Assert.Equal(["https://example.test/ci-bot"], screen.Launcher.Opened.Select(uri => uri.AbsoluteUri));
    });

    [Fact]
    public Task A_web_address_keypaste_cannot_fill_in_is_not_opened() => HeadlessSession.On(() =>
    {
        using var screen = new ShellScreen();
        var entries = screen.OpenEntry("legacy");

        screen.CommandClickUrl(entries);

        Assert.Empty(screen.Launcher.Opened);
        Assert.Equal(
            "The URL holds the KeePass placeholder {TOTP}, which keypaste does not fill in, so it was not opened. Edit the item so keypaste can fill it in.",
            entries.Error);
    });

    /// <summary>
    /// A revision list read before an edit names a different revision at the same index, and
    /// copying from it puts nothing on the clipboard.
    /// </summary>
    [Fact]
    public Task A_stale_revision_is_refused_and_the_list_read_again() => HeadlessSession.On(async () =>
    {
        using var screen = new ShellScreen();
        var entries = screen.OpenRevision("github");
        var stale = entries.Detail!.History.Selected!;

        entries.Detail.EditCommand.Press();
        entries.Detail.DraftUsername = "someone else";
        entries.Detail.SaveCommand.Press();
        ShellScreen.Drain();

        await stale.CopyPasswordCommand.PressAsync();
        await screen.Settle();

        Assert.False(screen.Shell.Clipboard.IsCounting);
        var held = await ClipboardContents.HashAsync(screen.Window);
        Assert.NotEqual(ClipboardContents.Hash(_superseded), held);
        Assert.NotEqual(ClipboardContents.Hash(_current), held);
        Assert.Contains("changed since its history was read", entries.Error ?? string.Empty, StringComparison.Ordinal);
        Assert.NotSame(stale, entries.Detail.History.Rows[0]);
    });


    /// <summary>
    /// A rendered shell over a vault with an entry that has a history and a project, an item and a
    /// project whose values fill in from their own fields, and an item and a project whose values
    /// hold placeholders keypaste does not fill in.
    /// </summary>
    private sealed class ShellScreen : IDisposable
    {
        private readonly string _directory;
        private readonly Shortcuts _shortcuts;

        internal ShellScreen()
        {
            _directory = Directory.CreateTempSubdirectory("keypaste-copy-parity-").FullName;
            var path = Path.Combine(_directory, "vault.kdbx");

            using (var vault = ClaimedVault.Create(path, _master))
            {
                vault.AddEntry(new VaultEntry { Title = "github", Username = "me", Password = _superseded });
                vault.SetFields(new EntryName(string.Empty, "github"), [new FieldWrite("API_TOKEN", _fieldValue), new FieldWrite("Region", _plainFieldValue, Protect: false)]);
                vault.UpdateEntry(new VaultEntry { Title = "github", Username = "me", Password = _current });
                ProjectVariables.Set(vault, "billing", "STRIPE_KEY", _envValue);

                var ci = new EntryName(string.Empty, "ci");
                vault.AddEntry(new VaultEntry { Title = "ci", Username = "ci-old", Password = "{USERNAME}-was" });
                vault.SetFields(ci, [new FieldWrite("DEPLOY_KEY", _deployKey), new FieldWrite("CONN", "u:{PASSWORD}@db")]);
                vault.UpdateEntry(new VaultEntry { Title = "ci", Username = "{TITLE}-bot", Password = "{S:DEPLOY_KEY}:{USERNAME}", Url = "https://example.test/{USERNAME}" });
                ProjectVariables.Set(vault, "deploy", "DB_PASSWORD", _dbPassword);
                ProjectVariables.Set(vault, "deploy", "DATABASE_URL", "postgres://u:{S:DB_PASSWORD}@db");

                var legacy = new EntryName(string.Empty, "legacy");
                vault.AddEntry(new VaultEntry { Title = "legacy", Username = "{TOTP}", Password = "{UUID}" });
                vault.SetFields(legacy, [new FieldWrite("TOKEN", "{S:MISSING}")]);
                vault.UpdateEntry(new VaultEntry { Title = "legacy", Username = "{TOTP}", Password = "{REF:P@I:0123}", Url = "https://example.test/{TOTP}" });
                ProjectVariables.Set(vault, "relay", "API_KEY", "{REF:P@I:0123}");

                vault.Save();
            }

            Session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, Session.TryUnlock(path, master.Value));
            }

            Window = new Window();
            Clipboard = new AvaloniaClipboard(Window);
            Shell = new ShellViewModel(Session, _directory, null, clipboard: Clipboard, clock: Clock, web: Launcher);
            _shortcuts = App.Bind(Window, Session, () => null, () => Shell);
            Window.Content = new ShellView { DataContext = Shell, Commands = _shortcuts.Commands };
            Window.Show();
            Drain();
        }

        internal AppVaultSession Session { get; }

        internal ManualClock Clock { get; } = new(AppClock.Start);

        internal Window Window { get; }

        internal AvaloniaClipboard Clipboard { get; }

        internal ShellViewModel Shell { get; }

        internal RecordingLauncher Launcher { get; } = new();

        /// <summary>What the screen showing reports.</summary>
        internal string? Error => Shell.Content switch
        {
            EntriesViewModel entries => entries.Error,
            EnvSetsViewModel env => env.Error,
            _ => null,
        };

        internal static void Drain() => Dispatcher.UIThread.RunJobs();

        /// <summary>Presses the Copy button the surface draws, and returns what it should have copied.</summary>
        internal async Task<string> Copy(string surface)
        {
            (string Value, Button Button) target = surface switch
            {
                "current" => (_current, Named(OpenEntry("github"), "CopyPasswordValue")),
                "revision" => (_superseded, Named(OpenRevision("github"), "CopyRevisionPassword")),
                "env" => (_envValue, EnvCopy("billing", "STRIPE_KEY")),
                "field" => (_fieldValue, FieldCopy("github", "API_TOKEN")),
                "plain-field" => (_plainFieldValue, FieldCopy("github", "Region")),
                _ => throw new ArgumentOutOfRangeException(nameof(surface)),
            };

            Press(target.Button);
            await Settle();

            return target.Value;
        }

        /// <summary>Presses the Copy button the surface draws for a value that fills in from its own item, and returns what it should have copied.</summary>
        internal async Task<string> CopyFilled(string surface)
        {
            (string Value, Button Button) target = surface switch
            {
                "current" => ($"{_deployKey}:ci-bot", Named(OpenEntry("ci"), "CopyPasswordValue")),
                "username" => ("ci-bot", Named(OpenEntry("ci"), "CopyUsername")),
                "url" => ("https://example.test/ci-bot", Named(OpenEntry("ci"), "CopyUrl")),
                "field" => ($"u:{_deployKey}:ci-bot@db", FieldCopy("ci", "CONN")),
                "revision" => ("ci-old-was", Named(OpenRevision("ci"), "CopyRevisionPassword")),
                "env" => ($"postgres://u:{_dbPassword}@db", EnvCopy("deploy", "DATABASE_URL")),
                _ => throw new ArgumentOutOfRangeException(nameof(surface)),
            };

            Press(target.Button);
            await Settle();

            return target.Value;
        }

        /// <summary>Presses the Copy button the surface draws for a value holding a placeholder keypaste does not fill in, and returns how its refusal should name the value.</summary>
        internal async Task<string> CopyRefused(string surface)
        {
            (string Subject, Button Button) target = surface switch
            {
                "current" => ("The password", Named(OpenEntry("legacy"), "CopyPasswordValue")),
                "username" => ("The username", Named(OpenEntry("legacy"), "CopyUsername")),
                "url" => ("The URL", Named(OpenEntry("legacy"), "CopyUrl")),
                "field" => ("TOKEN", FieldCopy("legacy", "TOKEN")),
                "revision" => RevisionCopy("legacy"),
                _ => throw new ArgumentOutOfRangeException(nameof(surface)),
            };

            Press(target.Button);
            await Settle();

            return target.Subject;
        }

        internal EntriesViewModel OpenEntry(string title)
        {
            Shell.Current = Destinations.All.Single(d => d.Kind == DestinationKind.Entries);
            Drain();

            var entries = Assert.IsType<EntriesViewModel>(Shell.Content);
            entries.Selected = entries.Rows.Single(row => row.Title == title);
            Drain();

            return entries;
        }

        internal EntriesViewModel OpenRevision(string title)
        {
            var entries = OpenEntry(title);
            entries.Detail!.History.ToggleCommand.Press();
            Drain();
            entries.Detail.History.Selected = entries.Detail.History.Rows[0];
            Drain();

            return entries;
        }

        internal void Press(Button button)
        {
            Assert.True(button.IsEffectivelyEnabled);
            button.Focus();
            Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Drain();
        }

        /// <summary>A ⌘-click, or a Ctrl-click off macOS, on the website's text.</summary>
        internal void CommandClickUrl(EntriesViewModel entries)
        {
            Assert.NotNull(entries.Detail);
            var text = Window.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "UrlText");
            Rendering.WindowInput.Reveal(Window, text);
            Rendering.WindowInput.CommandTap(Window, text);
        }

        internal async Task Settle()
        {
            Drain();
            await Shell.Clipboard.SettledAsync();
            Drain();
        }

        public void Dispose()
        {
            _shortcuts.Dispose();
            Shell.Dispose();
            Session.Dispose();
            Window.Close();

            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        /// <summary>The copy icon of the value of that name.</summary>
        internal Button Named(EntriesViewModel entries, string name)
        {
            Assert.NotNull(entries.Detail);
            return Window.GetVisualDescendants().OfType<CopyableValue>().Single(value => value.Name == name).CopyButton!;
        }

        private Button EnvCopy(string project, string key) =>
            OpenVariable(project, key).GetVisualDescendants().OfType<CopyableValue>().Single(value => value.DataContext is EnvVariableRow).CopyButton!;

        /// <summary>The row of the project's variable of that name.</summary>
        internal FieldRow OpenVariable(string project, string key)
        {
            Shell.Current = Destinations.All.Single(d => d.Kind == DestinationKind.EnvSets);
            Drain();

            var env = Assert.IsType<EnvSetsViewModel>(Shell.Content);
            env.OpenCommand.Press(project);
            Drain();

            return Drawn<FieldRow>(Window).Single(row => row.Classes.Contains("variable-row") && row.DataContext is EnvKeyRow variable && variable.Key == key);
        }

        internal void RightClickCopyValue(FieldRow row)
        {
            var centre = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), Window)!.Value;
            Window.MouseDown(centre, MouseButton.Right);
            Window.MouseUp(centre, MouseButton.Right);
            Drain();

            var menu = Assert.Single(row.GetVisualAncestors().Concat(row.GetSelfAndVisualDescendants()).OfType<Control>().Select(FlyoutBase.GetAttachedFlyout).OfType<MenuFlyout>(), menu => menu.IsOpen);
            var copy = menu.Items.OfType<MenuItem>().Single(item => item.Header as string == Strings.CopyValueMenu);
            Assert.True(copy.IsEffectivelyEnabled);
            Menus.Choose(menu, copy);
        }

        internal void MenuBarCopyValue(FieldRow row)
        {
            Assert.True(Drawn<Button>(row).First().Focus());
            var copy = _shortcuts.Commands.Menus.Single(group => group.Header == Strings.Project).Entries.OfType<AppSubmenu>()
                .Single(submenu => submenu.Header == Strings.KeyMenu).Entries().OfType<AppCommand>().Single(command => command.Header == Strings.CopyValueMenu);
            Assert.True(copy.CanRun());
            copy.Run();
            Drain();
        }

        private Button FieldCopy(string title, string field)
        {
            OpenEntry(title);

            return Window.GetVisualDescendants().OfType<CopyableValue>()
                .Single(value => value.DataContext is EntryFieldRow row && row.Name == field).CopyButton!;
        }

        private (string Subject, Button Button) RevisionCopy(string title)
        {
            var entries = OpenRevision(title);

            return ($"The password from {entries.Detail!.History.Selected!.When}", Named(entries, "CopyRevisionPassword"));
        }

    }

    private static IEnumerable<T> Drawn<T>(Visual within)
        where T : Control => within.GetVisualDescendants().OfType<T>().Where(control => control.IsEffectivelyVisible);

    /// <summary>Records each address the item pane asks the platform to open.</summary>
    private sealed class RecordingLauncher : IWebLauncher
    {
        internal List<Uri> Opened { get; } = [];

        public Task<bool> OpenAsync(Uri address)
        {
            Opened.Add(address);
            return Task.FromResult(true);
        }
    }
}
