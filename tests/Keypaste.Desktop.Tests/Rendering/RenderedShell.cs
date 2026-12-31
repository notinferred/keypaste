using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.GlobalShortcuts;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.GlobalShortcuts;
using Keypaste.Desktop.Tests.Platform;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.Tests.Views.Items;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Generator;
using Keypaste.Desktop.Views.Projects;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The unlocked shell in the app's own window, drawn by Skia, with the chords launch binds and the
/// lock launch performs.
/// </summary>
/// <remarks>
/// <para>
/// <b>The lock is <c>App.ShowUnlock</c>'s, performed here.</b> <c>Ctrl/Cmd+L</c> reaches the
/// session through <see cref="App.Bind"/>, and the session's <c>Locked</c> event is answered as the
/// app answers it: posted to the UI thread, the shell disposed and the window's root swapped for
/// the unlock screen. <c>ShowUnlock</c> itself is private to the running app, which the headless
/// session does not compose, so this is a copy of it rather than a call to it.
/// </para>
/// <para>
/// The window is taller than <see cref="MainWindow"/>'s default so the entry pane's history, the
/// lowest surface checked, is inside the frame; <see cref="DrawnFrame.Of"/> fails if it is not.
/// </para>
/// </remarks>
internal sealed class RenderedShell : IDisposable
{
    internal const string Master = "correct horse battery staple";
    internal const string Current = "SENTINEL-CURRENT-PASSWORD-5e1d7a";
    internal const string Superseded = "SENTINEL-OLD-PASSWORD-4b8e21";
    internal const string EnvValue = "SENTINEL-ENV-VALUE-7d5e08";
    internal const string FieldValue = "SENTINEL-FIELD-VALUE-3a9c51";
    internal const string PlainFieldValue = "SENTINEL-PLAIN-FIELD-6b2e40";

    private static readonly RawInputModifiers _command =
        OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private readonly string _directory;
    private readonly Shortcuts _shortcuts;
    private readonly GeneratorWindows? _generator;

    /// <summary>The keyboard a window over a browser takes and gives back.</summary>
    internal FakeWindowKeyboard Keyboard { get; } = new();
    private readonly CrashReporting _crashes;
    private readonly SearchShortcut _search;
    private OpenVaults? _vaults;
    private ShellViewModel? _shell;
    private UnlockViewModel? _unlock;
    private AgentsSample? _agents;

    internal RenderedShell(string directoryPrefix = "keypaste-drawn-", Action<Vault>? seed = null, string fileName = "vault.kdbx", string? secondVault = null, Func<ComputerRemovalViewModel?>? computerRemoval = null, FakeVaultFilePicker? picker = null, Func<DesktopPreferences, SiteIcons>? siteIcons = null, Action<Vault>? seedSecond = null, HttpMessageHandler? shareTransport = null, bool keepsFiles = false, Action<string>? written = null)
    {
        _directory = Directory.CreateTempSubdirectory(directoryPrefix).FullName;
        var path = Path.Combine(_directory, fileName);

        using (var vault = ClaimedVault.Create(path, Master))
        {
            vault.AddEntry(new VaultEntry { Title = "github", Username = "me", Password = Superseded, Url = "https://github.com/login" });
            vault.SetFields(new EntryName(string.Empty, "github"), [new FieldWrite("API_TOKEN", FieldValue), new FieldWrite("Region", PlainFieldValue, Protect: false)]);
            vault.UpdateEntry(new VaultEntry { Title = "github", Username = "me", Password = Current, Url = "https://github.com/login" });
            ProjectVariables.Set(vault, "billing", "STRIPE_KEY", EnvValue);
            seed?.Invoke(vault);
            vault.Save();
        }

        written?.Invoke(path);

        // The unlock screen this vault was opened from remembers it, so the lock screen offers it again.
        Core.Recent.RecentVaults.Save(KeypasteHome.RecentPath(_directory), [new Core.Recent.RecentVault(path, AppClock.Start)]);

        // One preferences for the session, the shell and the shortcut, as the app composes them, so a choice in Settings reaches each.
        var preferences = new DesktopPreferences(_directory);
        Session = new AppVaultSession(CheapKeyDerivation.Policy, SessionClock, home: _directory) { Internet = preferences.Internet };
        var second = secondVault is null ? null : OpenSecond(secondVault, seedSecond);

        using (var master = TempVault.Secret(Master))
        {
            Assert.Equal(UnlockOutcome.Opened, Session.TryUnlock(path, master.Value));

            if (second is not null)
            {
                Assert.Equal(UnlockOutcome.Opened, second.Value.Session.TryUnlock(second.Value.Path, master.Value));
            }
        }

        Window = new MainWindow { Height = 1000 };
        // Crash reports composed as launch composes them, so Settings shows their switch and Diagnostics their list.
        _crashes = new CrashReporting(_directory, new DesktopPreferences(_directory), endpoint: null);
        // Its default chord taken, so General draws the row with the note it is longest with.
#pragma warning disable CA2000 // The search shortcut owns the system's chord.
        var system = new FakeGlobalShortcut();
        system.Taken.Add(GlobalChord.Default(OperatingSystem.IsMacOS()));
        _search = new SearchShortcut(system, preferences, () => { });
#pragma warning restore CA2000
        _shell = new ShellViewModel(Session, _directory, null, clipboard: Clipboard, clock: Clock, preferences: preferences, picker: picker, generators: new Generators(preferences, Clock)) { Crashes = _crashes, Vaults = _vaults, ProjectFiles = keepsFiles ? null : Files, GlobalSearch = _search, ComputerRemoval = computerRemoval ?? (() => null), SiteIcons = siteIcons?.Invoke(preferences), ShareTransport = shareTransport, AgentsOf = _ => (_agents ??= new AgentsSample(), _agents) };
        _shortcuts = App.Bind(Window, Session, () => _unlock, () => _shell, () => _generator?.IsInFront == true);
        Root.Content = new ShellView { DataContext = _shell, Commands = _shortcuts.Commands };
        Session.Locked += OnLocked;
        _generator = new GeneratorWindows(_shell.Generators, () => Window, made =>
        {
            made.Clock = Clock;
            made.SetValue(CopyableValue.ClockProperty, Window.GetValue(CopyableValue.ClockProperty));
            var chords = new Shortcuts(made, _shortcuts.Commands);
            made.Closed += (_, _) => chords.Dispose();
        }, Keyboard);

        Window.Show();

        // The unlock's check lands on the UI thread whenever its scan ends, and changes Settings when it does: a test starts once it has.
        Assert.True(RunUntil(_shell.Recommendations.Checking, TimeSpan.FromSeconds(30)), "the unlock's recommendations check did not finish");
        Drain();
    }

    /// <summary>Opens a second vault, with one login, into the local account beside <see cref="Session"/>, which the open vaults then own.</summary>
    private (AppVaultSession Session, string Path)? OpenSecond(string title, Action<Vault>? seed)
    {
        var path = Path.Combine(_directory, title + ".kdbx");

        using (var vault = ClaimedVault.Create(path, Master))
        {
            vault.AddEntry(new VaultEntry { Title = "example", Username = "ops", Password = "example-password" });
            seed?.Invoke(vault);
            vault.Save();
        }

        var clock = new ManualClock(AppClock.Start);
#pragma warning disable CA2000 // The open vaults own every session and authority made here.
        _vaults = new OpenVaults(
            Session,
            () => new AppVaultSession(CheapKeyDerivation.Policy, clock, home: _directory),
            (open, session) => new AppAuthority(session, approverOverride: null, () => new Tests.Session.NobodyToAsk(), turns: open.Turns, otherKeys: () => open.KeysBesides(session), pairings: open.Pairings));
#pragma warning restore CA2000
        return (_vaults.Add(path).Session, path);
    }

    /// <summary>Runs the window's work, idle between jobs rather than spinning, until <paramref name="task"/> completes or <paramref name="limit"/> passes.</summary>
    internal static bool RunUntil(Task task, TimeSpan limit)
    {
        // Read here, on the session's thread: read on a pool thread between tests, UIThread binds a new dispatcher to that thread.
        var dispatcher = Dispatcher.UIThread;
        var frame = new DispatcherFrame();
        void Stop(Task _) => dispatcher.Post(() => frame.Continue = false);
        using var timeout = new CancellationTokenSource();
        _ = task.ContinueWith(Stop, TaskScheduler.Default);
        _ = Task.Delay(limit, timeout.Token).ContinueWith(Stop, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        dispatcher.PushFrame(frame);
        timeout.Cancel();
        return task.IsCompleted;
    }

    /// <summary>Every secret in the vault, for a frame that should hold none of them.</summary>
    internal static IReadOnlyList<string> Secrets { get; } = [Current, Superseded, EnvValue, FieldValue, PlainFieldValue];

    /// <summary>The project folders' files the window shows, unless it keeps real ones.</summary>
    internal MadeUpProjectFiles Files { get; } = new();

    internal string Home => _directory;

    internal AppVaultSession Session { get; }

    internal FakeClipboard Clipboard { get; } = new();

    /// <summary>The shell's clock, which times what the app does after a while, such as Hide a revealed value after.</summary>
    internal ManualClock Clock { get; } = new(AppClock.Start);

    /// <summary>The first vault's session's clock, which a refused save waits on between its attempts.</summary>
    internal ManualClock SessionClock { get; } = new(AppClock.Start);

    internal MainWindow Window { get; }

    /// <summary>The generator's window while it is open, else the app's: the one a person's keys and clicks reach.</summary>
    internal Window Front => _generator?.Window ?? (Window)Window;

    internal AppCommands Commands => _shortcuts.Commands;

    internal ShellViewModel Shell => _shell ?? throw new InvalidOperationException("the shell has locked");

    internal ContentControl Root => Window.FindControl<ContentControl>("Root")!;

    internal bool IsLocked => Root.Content is UnlockView;

    internal static void Drain() => WindowInput.Drain();

    internal DrawnFrame Frame() => DrawnFrame.Capture(Window);

    /// <summary>The cell a surface draws its secret in, with the value it draws there.</summary>
    internal (RevealedValue Cell, string Value) Open(string surface) => surface switch
    {
        "current" => (OpenEntry("CurrentPassword"), Current),
        "revision" => (OpenRevision(), Superseded),
        "env" => (OpenEnv(), EnvValue),
        "field" => (OpenCustomField("API_TOKEN"), FieldValue),
        "plain-field" => (OpenCustomField("Region"), PlainFieldValue),
        _ => throw new ArgumentOutOfRangeException(nameof(surface)),
    };

    /// <summary>Navigates to where the masked field <paramref name="name"/> is showing, and returns it.</summary>
    internal MaskedInput OpenField(string name)
    {
        switch (name)
        {
            case "CurrentPassword" or "AccessNewPassword" or "AccessConfirmPassword":
                var settings = Show<SettingsViewModel>(DestinationKind.Settings);
                settings.Section = SettingsSectionChoice.ThisVault;
                settings.Access.ChangeMethodCommand.Execute(UnlockMethod.Password);
                break;

            case "NewEntryPassword":
                // New item lays its rows out as the item pane does, its buttons at the row's end, so a whole long value has room only in a wide window.
                Window.Width = 1400;
                var adding = Show<EntriesViewModel>(DestinationKind.Entries);
                var form = NewItemForm.Open(adding);
                break;

            case "NewItemKeyValue":
                NewItemForm.Open(Show<EntriesViewModel>(DestinationKind.Entries), template: ItemTemplate.ApiKey);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, "no such field in the shell");
        }

        Drain();
        return Named<MaskedInput>(name);
    }

    /// <summary>Opens a cell of the open project's table to type in, as a click on it does, and returns its editor.</summary>
    internal SecretEditor OpenCell(ProjectTableViewModel table, string key, string environment)
    {
        table.BeginEdit(table.Find(key)![environment]);
        Drain();
        return Named<SecretEditor>("CellEditor");
    }

    /// <summary>Opens github and edits its stored secret <paramref name="name"/> in place, as a click on its row does, or a project's value, and returns its editor.</summary>
    internal SecretEditor OpenEditor(string name)
    {
        if (name == "CellEditor")
        {
            return OpenCell(OpenProject().Table, "STRIPE_KEY", "dev");
        }

        var entries = Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        Drain();

        Control row = name switch
        {
            "ReplacementPassword" => Named<FieldRow>("PasswordRow"),
            "EditedFieldValue" => ItemEditTests.FieldRowOf(this, "API_TOKEN"),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "no such secret editor in the shell"),
        };

        row.Focus();
        Assert.True(RowKeys.Begin(row), $"{name}'s row did not open Edit");
        Drain();
        // In Edit every secret is open, so a field's editor is the one for that field.
        var editor = name == "EditedFieldValue"
            ? Window.GetVisualDescendants().OfType<SecretEditor>().Single(found => found.Name == name && found.IsEffectivelyVisible && found.DataContext is EditedFieldRow { OpenedName: "API_TOKEN" })
            : Named<SecretEditor>(name);
        Assert.True(editor.IsFocused, $"{name} did not take the keyboard");
        return editor;
    }

    /// <summary>Gives the shown login a private key, the one type under which an agent gets less than under Text.</summary>
    internal static void AddPrivateKey(Vault vault)
    {
        Assert.True(vault.AddField(new EntryName(string.Empty, "github"), new FieldWrite(PrivateKeyField, FieldValue, Type: FieldType.PrivateKey)));
        TempVault.Sees(vault);
    }

    internal const string PrivateKeyField = "Deploy key";

    internal T Show<T>(DestinationKind kind)
    {
        Shell.Current = Destinations.All.Single(d => d.Kind == kind);
        Drain();
        return Assert.IsType<T>(Shell.Content);
    }

    internal void Hover(Visual control) => WindowInput.Hover(Window, control);

    /// <summary>A mouse press on the window at the centre of <paramref name="control"/>, hit-tested by the platform.</summary>
    internal void Press(Visual control) => WindowInput.Press(Window, control);

    internal void Release(Visual control) => WindowInput.Release(Window, control);

    /// <summary>A click on the window at the centre of <paramref name="control"/>, hit-tested by the platform.</summary>
    /// <summary>Clicks <paramref name="control"/>, and returns once a save it started has finished, as a person waits for Saved.</summary>
    internal void Tap(Visual control)
    {
        WindowInput.Tap(TopLevel.GetTopLevel(control) ?? Window, control);
        Settle();
    }

    /// <summary>A click on the window's bottom-left corner, outside any popover, as a person dismisses one by clicking away.</summary>
    internal void TapOutside()
    {
        var corner = new Point(2, Window.Bounds.Height - 2);
        DrawnFrame.AssertDrawn(Window);
        Window.MouseDown(corner, MouseButton.Left);
        Window.MouseUp(corner, MouseButton.Left);
        Settle();
    }

    /// <summary>Runs the window's queued work until no write the window started is still saving, then once more for what follows it.</summary>
    internal void Settle()
    {
        Eventually.Holds(
            () =>
            {
                Drain();
                return !Session.IsWriting;
            },
            TimeSpan.FromSeconds(30),
            "a save the window started had not finished after 30 seconds");
        Drain();
    }

    /// <summary>What shows and hides <paramref name="cell"/> on purpose, which every cell has: its eye. Failing here means a value cannot be reached.</summary>
    internal RevealButton ToggleOf(RevealedValue cell)
    {
        // A project's cell builds its eye for the pointer or the keyboard in it.
        if (cell.FindAncestorOfType<TableCellView>() is { } inTable)
        {
            inTable.Focus();
            Drain();
        }

        var toggles = (TopLevel.GetTopLevel(cell) ?? Window).GetVisualDescendants().OfType<RevealButton>()
            .Where(toggle => toggle.IsEffectivelyVisible && (ReferenceEquals(toggle.Target, cell) || (toggle.Target is null && ReferenceEquals(toggle.TargetSource, cell.Source))));
        return Assert.Single(toggles);
    }

    /// <summary>Shows or hides a cell from what <see cref="ToggleOf"/> gave: a click on its eye.</summary>
    internal void Toggle(Control toggle) => Tap(toggle);

    internal void PressLock()
    {
        PressCommand(PhysicalKey.L);
        UntilLocked();
    }

    /// <summary>Presses <paramref name="key"/> with this system's command key, ⌘ or Ctrl.</summary>
    internal void PressCommand(PhysicalKey key)
    {
        Send(front => front.KeyPressQwerty(key, _command));
        Send(front => front.KeyReleaseQwerty(key, _command));

        void Send(Action<Window> stroke)
        {
            var front = Front;

            try
            {
                stroke(front);
            }
            catch (ObjectDisposedException) when (front != Window && !front.IsVisible)
            {
                // A lock runs off this thread, so it can close the generator's window under either stroke of the key that asked for it.
            }
        }
    }

    /// <summary>Runs the window's work until a person's lock, which runs off the UI thread, has put the unlock screen up.</summary>
    internal void UntilLocked() =>
        Eventually.Holds(
            () =>
            {
                Drain();
                return IsLocked;
            },
            TimeSpan.FromSeconds(10),
            "the lock did not put the unlock screen up");

    /// <summary>The control of that name; where a row's template repeats it, the one that shows.</summary>
    internal T Named<T>(string name)
        where T : Control
    {
        var named = Window.GetVisualDescendants().Concat(_generator?.Window?.GetVisualDescendants() ?? []).OfType<T>().Where(control => control.Name == name).ToList();
        return named.Count == 1 ? named[0] : Assert.Single(named, control => control.IsEffectivelyVisible);
    }

    /// <summary>Opens the menu the named button holds, as pressing it does, and gives back the menu and the window it is drawn in.</summary>
    internal (MenuFlyout Menu, TopLevel Drawn) OpenMenu(string button) => Menus.Open(Named<Button>(button));

    public void Dispose()
    {
        _agents?.Dispose();
        Session.Locked -= OnLocked;
        _shortcuts.Dispose();
        _generator?.Dispose();
        _shell?.Dispose();
        _unlock?.Dispose();
        _crashes.Dispose();
        _search.Dispose();

        if (_vaults is null)
        {
            Session.Dispose();
        }
        else
        {
            _vaults.Dispose();
        }

        Window.Close();

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private RevealedValue OpenEntry(string cell)
    {
        var entries = Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        Drain();

        return Named<RevealedValue>(cell);
    }

    internal EntryDetailViewModel OpenPane()
    {
        OpenEntry("CurrentPassword");
        return Assert.IsType<EntriesViewModel>(Shell.Content).Detail!;
    }

    private RevealedValue OpenCustomField(string name)
    {
        OpenPane();

        return Window.GetVisualDescendants().OfType<RevealedValue>()
            .Single(cell => cell.DataContext is EntryFieldRow row && row.Name == name);
    }

    private RevealedValue OpenRevision()
    {
        OpenEntry("CurrentPassword");
        var history = Assert.IsType<EntriesViewModel>(Shell.Content).Detail!.History;
        history.ToggleCommand.Press();
        Drain();
        history.Selected = history.Rows[0];
        Drain();

        // The revision's rows open at the pane's foot, which a system face taller than macOS's, as Windows' is, leaves below the window's fold.
        var cell = Named<RevealedValue>("RevisionPassword");
        WindowInput.Reveal(Window, cell.FindAncestorOfType<FieldRow>()!);
        return cell;
    }

    internal EnvProjectViewModel OpenProject(string name = "billing")
    {
        // An environment's column has room for a whole long mask only in a wide window.
        Window.Width = 1400;
        var env = Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        env.OpenCommand.Press(name);
        Drain();

        return env.OpenProject!;
    }

    private RevealedValue OpenEnv()
    {
        OpenProject();

        return Window.GetVisualDescendants().OfType<RevealedValue>().Single(cell => cell.Source is TableCell);
    }

    /// <summary>The one line the app says after the unlock about an edit the last lock dropped, read as the app reads it before the shell goes.</summary>
    internal DroppedEdit? EditDroppedByLock { get; private set; }

    private void OnLocked(object? sender, VaultLockReason reason) =>
        UiThread.Post(() =>
        {
            EditDroppedByLock = _shell?.EditDroppedByLock ?? EditDroppedByLock;
            _shell?.Dispose();
            _shell = null;

            _unlock?.Dispose();
            _unlock = new UnlockViewModel(Session, _directory, new FakeVaultFilePicker(), () => { });
            Root.Content = new UnlockView { DataContext = _unlock };
        });
}
