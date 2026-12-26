using System.Globalization;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Linking;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Core.Removal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>The presses that bring Settings to its drawn asks, forms and sheets, and the browsers, links and tools they show.</summary>
internal static partial class ScreenDrawing
{
    // As many characters as the drawn dots; the first isn't the vault's password, since no drawing changes it.
    private const string _drawnCurrentPassword = "otter-417";

    private const string _drawnNewPassword = "quartz-lamp-0417";

    private static readonly HostBrowser[] _browsersSwitchedOn = [HostBrowser.Edge, HostBrowser.Firefox];

    private static void Press(Drawing drawing, string button) => WindowInput.Tap(drawing.Window, drawing.Named<Button>(button));

    // Scrolls a page until the row is the first the window shows.
    private static void ScrollTo(Drawing drawing, string label)
    {
        var row = drawing.Row(label);
        var page = row.FindAncestorOfType<ScrollViewer>()!;
        page.Offset = new Vector(0, page.Offset.Y + row.TranslatePoint(default, page)!.Value.Y);
        WindowInput.Drain();
    }

    private static void ReduceTransparency(Drawing drawing)
    {
        if (!SettingsViewModel.OffersReduceTransparency)
        {
            throw new UnseededException("Reduce transparency is offered on macOS alone");
        }

        WindowInput.Tap(drawing.Window, drawing.Named<ToggleSwitch>("ReduceTransparency"));
        // The app passes the setting on to its window, which here has no app.
        Assert.IsType<MainWindow>(drawing.Window).AskForVibrancy(reduceTransparency: true);
        WaitOutTheKnob(drawing.Named<ToggleSwitch>("ReduceTransparency"));
    }

    // A pressed switch's knob slides across, so it is drawn once it has arrived.
    private static void WaitOutTheKnob(ToggleSwitch toggle)
    {
        var travel = toggle.GetVisualDescendants().OfType<Canvas>().Single(part => part.Name == "PART_SwitchKnob");
        var knob = travel.Children.Single();
        bool Arrived() => Math.Abs(Canvas.GetLeft(knob) - (toggle.IsChecked == true ? travel.Width : 0)) < 0.01;

        for (var tick = 0; tick < 40 && !Arrived(); tick++)
        {
            Thread.Sleep(25);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            WindowInput.Drain();
        }

        Assert.True(Arrived(), $"the switch's knob stopped at {Canvas.GetLeft(knob)} of {travel.Width}");
    }

    private static void TypeCurrentPassword(Drawing drawing)
    {
        Press(drawing, "ChangePassword");
        TypeMasked(drawing, "CurrentPassword", _drawnCurrentPassword);
    }

    private static void FillPasswords(Drawing drawing)
    {
        TypeCurrentPassword(drawing);
        TypeMasked(drawing, "AccessNewPassword", _drawnNewPassword);
        TypeMasked(drawing, "AccessConfirmPassword", _drawnNewPassword);
    }

    private static void AskToChangePassword(Drawing drawing)
    {
        FillPasswords(drawing);
        Press(drawing, "ReviewAccessChange");
    }

    // The change waits for another write of the vault, which is held for as long as the frame is drawn.
    private static void ChangePassword(Drawing drawing)
    {
        AskToChangePassword(drawing);
        using var holding = new ManualResetEventSlim();
        var release = new TaskCompletionSource();
        var other = Task.Run(() => drawing.Session.Write(
            _ =>
            {
                holding.Set();
                release.Task.GetAwaiter().GetResult();
                return false;
            },
            changed => changed));
        holding.Wait();
        Press(drawing, "ConfirmAccessChange");
        var access = Assert.IsType<SettingsViewModel>(drawing.Shell.Content).Access;
        Assert.True(access.Busy);
        drawing.Ended.Add(() =>
        {
            release.SetResult();
            Wait(other);
            Until(() => !access.Busy);
        });
    }

    private static void TypeMasked(Drawing drawing, string field, string typed)
    {
        Focus(drawing.Named<MaskedInput>(field));
        WindowInput.Type(drawing.Window, typed);
        WindowInput.Drain();
    }

    private static void PressReport(Drawing drawing, string button)
    {
        WindowInput.Tap(drawing.Window, drawing.Named<ItemsControl>("CrashReportRows").GetVisualDescendants().OfType<Button>().First(row => row.IsEffectivelyVisible && row.Content as string == button));
        WindowInput.Drain();
    }

    private static void SendSignIn(Drawing drawing)
    {
        Focus(drawing.Named<TextBox>("SignInEmail"));
        WindowInput.Type(drawing.Window, drawing.Sample.Text.First(run => run.StartsWith("sam@", StringComparison.Ordinal)));
        Press(drawing, "AccountSendSignInLink");
        Until(() => Assert.IsType<SettingsViewModel>(drawing.Shell.Content).Account!.SignIn.IsWaiting);
        Focus(drawing.Named<TextBox>("SignInCode"));
        WindowInput.Type(drawing.Window, "417");
    }

    private static void PointAtBrowser(Drawing drawing, int row) => WindowInput.Hover(drawing.Window, Browsers(drawing, "PairingsList")[row]);

    private static void PressOnBrowser(Drawing drawing, int row, string button)
    {
        PointAtBrowser(drawing, row);
        WindowInput.Tap(drawing.Window, Browsers(drawing, "PairingsList")[row].GetVisualDescendants().OfType<Button>().First(shown => shown.IsEffectivelyVisible && shown.Content as string == button));
        WindowInput.Drain();
    }

    private static void AskToReplace(Drawing drawing)
    {
        // A browser another program answers opens the list of its own accord.
        Assert.True(drawing.Named<Expander>("BrowserHostsDisclosure").IsExpanded);
        WindowInput.Tap(drawing.Window, Browsers(drawing, "BrowserHostsList").First(row => AutomationProperties.GetName(row) == "Chrome").GetVisualDescendants().OfType<ToggleSwitch>().First());
        WindowInput.Drain();
    }

    private static void OpenPerType(Drawing drawing)
    {
        WindowInput.Tap(drawing.Window, drawing.Named<Expander>("PerKind").GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First());
        WindowInput.Drain();
    }

    // A section the rules file doesn't have, on the line the note names.
    private static void SpoilRules(Drawing drawing)
    {
        File.WriteAllText(AgentRulesFile.For(drawing.Directory, drawing.Session.Identity!).Path, "# agent rules\n\n[[client]]\n");
        Assert.IsType<AgentActivityViewModel>(drawing.Shell.Content).Refresh();
    }

    // A look ends within the frame that starts it, so the list is told it goes on.
    private static void KeepLooking(Drawing drawing)
    {
        var agents = Assert.IsType<AgentActivityViewModel>(drawing.Shell.Content);
        SetDrawnState(agents, nameof(agents.IsLooking), true);
        agents.Refresh();
    }

    private static List<FieldRow> Browsers(Drawing drawing, string list) => [.. drawing.Named<ItemsControl>(list).GetVisualDescendants().OfType<FieldRow>()];

    // Each drawn browser paired with the open vault, its extension's version and its last use as its row says them.
    private static void PairBrowsers(OwnerPairings pairings, AppVaultSession session, DrawnSample sample)
    {
        (string Name, BrowserIdentity Identity)[] stores = [("Chrome", BrowserIdentity.ChromeWebStore), ("Edge", BrowserIdentity.EdgeAddOns), ("Firefox", BrowserIdentity.FirefoxAddOns)];

        foreach (var (name, identity) in stores)
        {
            if (sample.Table(name)?.Split(" | ")[0].Split(" · ") is not [var extension, var used])
            {
                continue;
            }

            Assert.True(pairings.File.TryAdd([Pairing(session, session.Unlocked!)], name, identity, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), _sampleNow.AddMonths(-1), out var problem), problem);
            pairings.Used(name, _sampleNow - (used switch
            {
                "used yesterday" => TimeSpan.FromDays(1),
                "used 5 days ago" => TimeSpan.FromDays(5),
                _ => TimeSpan.Zero,
            }));
            // A row drawn with Update… has an extension older than the one the app expects.
            var version = sample.Table(name)!.EndsWith(Strings.UpdateEllipsis, StringComparison.Ordinal) ? "1.0.0" : extension["extension ".Length..];
            pairings.Reported(name, extension.StartsWith("extension ", StringComparison.Ordinal) ? version : string.Empty);
        }
    }

    // The drawing's rows name hosts, as a list from an extension may, so the file is written as it holds them rather than through a choice.
    private static void NeverSaveFromSample(OwnerPairings pairings, DrawnSample sample)
    {
        var added = sample.Text.Zip(sample.Text.Skip(1)).Where(run => run.Second.StartsWith("Added ", StringComparison.Ordinal)).ToList();

        if (added.Count == 0)
        {
            return;
        }

        var rows = added.Select(run =>
        {
            var day = DateTime.ParseExact(run.Second["Added ".Length..], "d MMM", CultureInfo.InvariantCulture);
            return $$"""{"site":"{{run.First}}","added":"{{new DateTime(_sampleNow.Year, day.Month, day.Day, 12, 0, 0):yyyy-MM-ddTHH:mm:ss}}Z"}""";
        });
        File.WriteAllText(pairings.NeverSave.Path, $$"""{"v":1,"sites":[{{string.Join(',', rows)}}]}""");
        Assert.NotNull(pairings.NeverSave.Read());
    }

    private static PairingVault Pairing(AppVaultSession session, Vault vault) => new(vault, edit => SessionHost.Saved(session.Write(edit, changed => changed)));

    // Each browser starts keypaste, or Chrome starts KeePassXC where the drawing says another program answers.
    private static void SwitchOnBrowsers(TempBrowserHosts browsers, DrawnSample sample)
    {
        var hosts = browsers.Hosts();

        foreach (var browser in _browsersSwitchedOn)
        {
            Assert.Equal(HostOutcome.On, hosts.TurnOn(browser).Outcome);
        }

        browsers.Profile(HostBrowser.Chrome, withExtension: true);
        browsers.Profile(HostBrowser.Edge, withExtension: true);
        TempBrowserHosts.Made(Path.Combine(browsers.Places.ProfileFolders(HostBrowser.Firefox)[0], "drawn.default", "extensions", BrowserIdentity.FirefoxAddOns.Id + ".xpi"));

        if (sample.Text.Any(run => run.StartsWith("Another program", StringComparison.Ordinal)))
        {
            browsers.PlantOther(HostBrowser.Chrome, "/opt/KeePassXC-Browser");
        }
        else
        {
            Assert.Equal(HostOutcome.On, hosts.TurnOn(HostBrowser.Chrome).Outcome);
        }
    }

    /// <summary>The removal of a keypaste installed as the app, connected to Claude Code, Cursor and Chrome, which starts nothing.</summary>
    private static ComputerRemovalViewModel WholeRemoval(string home, TempBrowserHosts browsers)
    {
        var tools = new FakeTools(Path.Combine(home, "tools")).ClaudeCode(connected: true).Cursor(connected: true);
        browsers.Hosts().TurnOn(HostBrowser.Chrome);
        File.WriteAllText(KeypasteHome.AuditPath(home), string.Empty);
        return new ComputerRemovalViewModel(
            () => new ComputerRemoval(tools.Machine, new NothingRuns())
            {
                Browsers = browsers.Hosts(),
                TerminalLink = FakeCliLink.At(CliLinkState.ThisCopy, location: "/usr/local/bin/keypaste"),
            },
            home,
            new InstallRoute(InstalledBy.App, null, null),
            TimeProvider.System,
            () => { },
            () => { },
            () => { },
            [Path.Combine(home, "Documents", "Personal.kdbx")])
        {
            App = new RecordedRemoval().App(),
        };
    }

    /// <summary>Whether a state is the removal asked from the lock screen, which has no sidebar.</summary>
    private static bool IsRemovalOverLock(DrawnSample? sample) => sample is { Sidebar: null, Sheet.Title: { } title } && title == Strings.RemoveKeypasteFromThisComputerAsked;

    private static void DrawRemovalOverLock(string id, string output, int width, double scaling, Action<Window, string>? check)
    {
        var home = Directory.CreateTempSubdirectory("keypaste-drawn-state-").FullName;
        var userProfile = Environment.GetEnvironmentVariable("HOME");
        _vaultPass = (width, scaling, check);

        try
        {
            Environment.SetEnvironmentVariable("HOME", home);
            var files = new VaultScreenFiles(home);
            files.Remember(files.Personal);
            using var browsers = new TempBrowserHosts();
            using var session = VaultScreenSession(files);
            using var unlock = new UnlockViewModel(session, home, new FakeVaultFilePicker(), () => { }) { ComputerRemoval = () => WholeRemoval(Directory.CreateDirectory(Path.Combine(home, KeypasteHome.DirectoryName)).FullName, browsers) };
            var window = ShowInFront(new UnlockView { DataContext = unlock });

            try
            {
                unlock.AskRemoval();
                Until(() => unlock.Removal?.Stage == RemovalStage.Confirming);
                SaveState(window, output, id);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            _vaultPass = (_width, 1, null);
            Environment.SetEnvironmentVariable("HOME", userProfile);
            Directory.Delete(home, recursive: true);
        }
    }

    // The three drawn links: one unopened, one opened to its last view, one expired. The share server knows what the vault doesn't.
    private static void KeepLinks(string path, FakeShareServer shares)
    {
        using var vault = ClaimedVault.Open(path, _master);
        var store = new ShareStore(vault);

        void Keep(string what, string field, TimeSpan age, int days, int viewsLeft, DateTimeOffset? opened)
        {
            var id = System.Buffers.Text.Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
            var created = _sampleNow - age;
            var expires = created + TimeSpan.FromDays(days);
            store.Add(new ShareInfo(id, what, field, null, created, expires, 1, true, ShareEndpoint.Default.ToString()), "drawn-revoke-" + id);
            shares.Shares[id] = new FakeShareServer.Share("{}", viewsLeft, expires, FakeShareServer.Sha256("drawn-revoke-" + id));

            if (opened is { } at)
            {
                shares.Opens[id] = [(at, null)];
            }
        }

        Keep(".env.newsletter", ShareContents.WholeWord, TimeSpan.FromDays(1), 7, viewsLeft: 1, opened: null);
        Keep(".env.newsletter", "RESEND_API_KEY", _sampleNow - new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), 30, viewsLeft: 0, opened: new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
        Keep("Developer ID Application", ShareContents.WholeWord, _sampleNow - new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero), 7, viewsLeft: 0, opened: null);
        vault.Save();
    }

    private static void CheckLinks(Drawing drawing)
    {
        Press(drawing, "CheckStatus");
        Until(() => !Assert.IsType<Keypaste.Desktop.ViewModels.Security.SharingViewModel>(drawing.Shell.Content).RefreshCommand.IsRunning);
        drawing.Clock.Advance(TimeSpan.FromMinutes(2));
        WindowInput.Drain();
    }
}
