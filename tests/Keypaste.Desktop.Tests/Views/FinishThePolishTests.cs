using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views;
using Keypaste.Desktop.Views.Projects;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>The app's finish: titles, the hand, toasts, scroll bars, the theme's place, right to left, the wider tight widths and asking for permission calmly.</summary>
[Trait("Level", "UI")]
public sealed class FinishThePolishTests
{
    [Fact]
    public Task The_window_names_the_place_and_nothing_of_the_vault() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-title-", vault =>
        {
            vault.CreateGroup(string.Empty, "secret-group", out _);
            ProjectVariables.Set(vault, "secret-project", "dev", "KEY", "value");
        });

        Assert.Equal("All items - keypaste", shell.Window.Title);

        shell.Show<TrashViewModel>(DestinationKind.Trash);
        Assert.Equal("Trash - keypaste", shell.Window.Title);

        shell.Show<SettingsViewModel>(DestinationKind.Settings);
        Assert.Equal("Settings - keypaste", shell.Window.Title);

        shell.Show<LogViewModel>(DestinationKind.Log);
        Assert.Equal("Activity log - keypaste", shell.Window.Title);

        shell.Shell.SelectedSidebarRow = shell.Shell.ProjectRowNamed("secret-project");
        shell.Frame();
        Assert.Equal("Projects - keypaste", shell.Window.Title);
    });

    /// <summary>The place keeping projects is called Projects wherever a person reads it, never Environments, as keypaste 1.0.0 called it.</summary>
    [Fact]
    public Task The_place_keeping_projects_is_called_Projects_in_the_sidebar_list_menu_and_title() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-projects-place-", vault => ProjectVariables.Set(vault, "billing", "dev", "KEY", "value"));

        var place = Assert.Single(shell.Shell.SidebarRows.OfType<SectionRow>(), row => row.Place == ItemPlace.Environments);
        Assert.Equal("Projects", place.Title);

        shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        Assert.Equal("Projects - keypaste", shell.Window.Title);
        // The projects' own list, which shows while no project is open, is called Projects too.
        Assert.Equal("Projects", shell.Named<TextBlock>("EnvironmentsTitle").Text);
        Assert.Equal("Projects", AutomationProperties.GetName(shell.Named<ListBox>("EnvironmentRows")));
        Assert.Equal("billing", shell.Named<TextBlock>("ProjectTitle").Text);

        var drawn = shell.Window.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? string.Empty);
        Assert.DoesNotContain(drawn, text => text.Contains("Environment", StringComparison.OrdinalIgnoreCase));
    });

    [Fact]
    public Task A_title_goes_back_to_the_bare_name_when_the_shell_leaves_the_window() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-title-lock-");
        Assert.Equal("All items - keypaste", shell.Window.Title);

        ShellViewOf(shell).DataContext = null;
        var content = shell.Window.Content;
        shell.Window.Content = null;

        Assert.Equal("keypaste", shell.Window.Title);
        shell.Window.Content = content;
    });

    [Theory]
    [InlineData(nameof(DestinationKind.Settings))]
    [InlineData(nameof(DestinationKind.AgentActivity))]
    public Task The_pointing_hand_stays_on_links(string kind) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-hand-", vault => ProjectVariables.Set(vault, "billing", "dev", "KEY", "value"));
        shell.Shell.Current = Destinations.Of(Enum.Parse<DestinationKind>(kind));
        shell.Frame();

        var controls = shell.Window.GetVisualDescendants().OfType<Control>().ToList();
        var pressable = controls.Where(control => control is ToggleSwitch or RadioButton or CheckBox or ToggleButton or Button).ToList();

        Assert.NotEmpty(pressable);
        Assert.All(pressable.Where(control => !control.Classes.Contains("link")), control => Assert.Null(control.Cursor));
    });

    [Fact]
    public Task A_link_keeps_the_pointing_hand() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-hand-link-");
        var link = new Button { Classes = { "link" }, Content = "Learn more" };
        shell.Window.Content = link;
        shell.Frame();

        Assert.NotNull(link.Cursor);
    });

    [Theory]
    [InlineData(720, 100)]
    [InlineData(720, 200)]
    [InlineData(840, 100)]
    [InlineData(1280, 100)]
    public Task One_toast_sits_at_the_windows_foot_clear_of_the_lists_head_and_the_search(int width, int percent) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(percent);
        using var shell = new RenderedShell("keypaste-toast-place-");
        shell.Window.Width = width * percent / 100d;
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();
        shell.Shell.ShowToast("Saved a very long toast that wraps and goes on for a little while so that it is tall and wide.", ToastTone.Success);
        shell.Shell.ShowToast("And a second one under it.", ToastTone.Information);
        shell.Frame();

        var stack = shell.Named<StackPanel>("ToastStack");
        var root = (Visual)shell.Window.GetVisualDescendants().OfType<ShellView>().Single();
        var toasts = BoundsIn(root, stack);

        // At the foot, so a toast never covers the list's head or its first rows, where a press lands (F.130; BACKLOG's centred toasts).
        Assert.Equal("And a second one under it.", Assert.Single(shell.Shell.Toasts.Shown).Message);
        Assert.True(toasts.Bottom >= root.Bounds.Height - WindowChrome.NoticeMargin.Bottom - 1, $"toasts end at {toasts.Bottom} of {root.Bounds.Height}, above the window's foot");
        Assert.True(toasts.Top >= WindowChrome.TitleBarHeight, $"toasts start at {toasts.Top}, in the titlebar");
        Assert.False(toasts.Intersects(BoundsIn(root, shell.Named<TextBox>("TitleSearch"))), "a toast covers the search");
        Assert.False(toasts.Intersects(BoundsIn(root, shell.Named<TextBlock>("ListTitle"))), "a toast covers the list's head");
    });

    /// <summary>
    /// A toast floats over the content as 313, 423 and 424 draw it: the content and the list keep their whole height, rows still
    /// drawn under the toast, and the list takes the toast's reach as room under its last row, so that row scrolls clear of it.
    /// </summary>
    [Fact]
    public Task A_toast_floats_over_the_content_and_the_lists_last_row_scrolls_clear_of_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-toast-over-", vault =>
        {
            for (var n = 0; n < 40; n++)
            {
                vault.AddEntry(new VaultEntry { Title = $"filler-{n:00}" });
            }
        });
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();
        var root = (Visual)shell.Window.GetVisualDescendants().OfType<ShellView>().Single();
        var content = shell.Named<Border>("ContentArea");
        var whole = BoundsIn(root, content);
        var list = shell.Named<ListBox>("Rows").GetVisualDescendants().OfType<ScrollViewer>().First();
        var extent = list.Extent.Height;
        var viewport = list.Viewport.Height;

        shell.Shell.ShowToast("fabrikam.com moved to Trash", ToastTone.Success);
        shell.Frame();
        var toast = BoundsIn(root, shell.Named<StackPanel>("ToastStack"));

        Assert.Equal(whole, BoundsIn(root, content));
        Assert.True(toast.Intersects(whole), "the toast does not stand over the content");
        Assert.Equal(viewport, list.Viewport.Height);
        Assert.True(BoundsIn(root, list).Bottom >= toast.Bottom, $"the list ends at {BoundsIn(root, list).Bottom}, above the toast's foot at {toast.Bottom}");

        // A row level with the toast, beside it, is still drawn: nothing clips the list above the toast.
        var beside = list.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.Classes.Contains("row-title") && text.IsEffectivelyVisible)
            .First(text => BoundsIn(root, text) is var at && at.Center.Y > toast.Top && at.Center.Y < toast.Bottom && at.Right < toast.Left);
        var frame = shell.Frame();
        Assert.True(frame.Shows(beside.Text!, TextStyle.Of(beside), frame.Of(beside, shell.Window)), $"{beside.Text}, level with the toast, is not drawn");
        Assert.True(list.Extent.Height > extent, "the list gained no room under its last row");

        list.ScrollToEnd();
        shell.Frame();
        var last = list.GetVisualDescendants().OfType<ListBoxItem>().Where(row => row.IsEffectivelyVisible).MaxBy(row => BoundsIn(root, row).Bottom)!;
        Assert.True(BoundsIn(root, last).Bottom <= toast.Top, $"the last row ends at {BoundsIn(root, last).Bottom}, under the toast from {toast.Top}");

        Assert.Single(shell.Shell.Toasts.Shown).CloseCommand.Execute(null);
        shell.Frame();
        Assert.Equal(extent, list.Extent.Height);
    });

    /// <summary>A notice lies at the window's foot over the content, which keeps its whole height, so nothing under it moves (F.130).</summary>
    [Fact]
    public Task A_notice_lies_over_the_content_at_the_windows_foot_and_moves_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-notice-foot-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = null;
        entries.Chosen = [];
        shell.Frame();
        var root = (Visual)shell.Window.GetVisualDescendants().OfType<ShellView>().Single();
        var head = BoundsIn(root, shell.Named<TextBlock>("ListTitle"));
        var content = BoundsIn(root, shell.Named<Border>("ContentArea"));

        Assert.False(entries.MoveChosenAsync("Work").Finish());
        shell.Frame();
        Assert.Equal(content, BoundsIn(root, shell.Named<Border>("ContentArea")));

        var error = shell.Named<ToastBox>("EntriesError");
        Assert.True(error.IsEffectivelyVisible, "the refusal was not said");
        Assert.Equal(head, BoundsIn(root, shell.Named<TextBlock>("ListTitle")));
        Assert.True(BoundsIn(root, error).Bottom >= root.Bounds.Height - WindowChrome.NoticeMargin.Bottom - 1, $"the notice ends at {BoundsIn(root, error).Bottom} of {root.Bounds.Height}, above the window's foot");
    });

    [Fact]
    public Task Scroll_bars_follow_what_the_system_says() => HeadlessSession.On(() =>
    {
        var app = Assert.IsType<App>(Application.Current);
        using var shell = new RenderedShell("keypaste-scrollbars-");
        shell.Show<SettingsViewModel>(DestinationKind.Settings);
        shell.Frame();

        try
        {
            Assert.All(Bars(shell), bar => Assert.True(bar.AllowAutoHide));

            app.ScrollBarsAutoHide = false;
            shell.Frame();
            Assert.All(Bars(shell), bar => Assert.False(bar.AllowAutoHide));
        }
        finally
        {
            app.ScrollBarsAutoHide = true;
        }
    });

    [Fact]
    public async Task Reading_the_systems_scroll_bars_with_no_bus_says_they_hide()
    {
        if (OperatingSystem.IsLinux())
        {
            Assert.True(await SystemScrollBars.AutoHideAsync(null));
        }
        else
        {
            _ = await SystemScrollBars.AutoHideAsync(null);
        }
    }

    [Theory]
    [InlineData("ar-SA")]
    [InlineData("he-IL")]
    [InlineData("fa-IR")]
    [InlineData("ur-PK")]
    [InlineData("en-US")]
    public void Windows_run_left_to_right_while_no_translation_exists(string culture) =>
        Assert.Equal(FlowDirection.LeftToRight, ReadingDirection.Of(CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void A_right_to_left_language_with_a_translation_mirrors()
    {
        IReadOnlySet<string> translated = new HashSet<string>(StringComparer.Ordinal) { "ar" };

        Assert.Equal(FlowDirection.RightToLeft, ReadingDirection.Of(CultureInfo.GetCultureInfo("ar-SA"), translated));
        Assert.Equal(FlowDirection.LeftToRight, ReadingDirection.Of(CultureInfo.GetCultureInfo("he-IL"), translated));
        Assert.Equal(FlowDirection.LeftToRight, ReadingDirection.Of(CultureInfo.GetCultureInfo("en-US"), translated));
    }

    [Fact]
    public Task Settings_offers_no_theme_since_the_app_is_dark_only() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-theme-none-");
        shell.Show<SettingsViewModel>(DestinationKind.Settings);
        shell.Frame();
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<ListBox>(), box => box.Name == "ThemeChoice");
    });

    [Theory]
    [InlineData("[[settings]]\ntheme = \"light\"\n")]
    [InlineData("[[settings]]\ntheme = \"dark\"\n")]
    [InlineData("[[settings]]\ntheme = \"system\"\n")]
    public Task An_earlier_theme_choice_leaves_the_app_dark(string line) => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        Directory.CreateDirectory(fixture.Home);
        File.WriteAllText(KeypasteHome.SettingsPath(fixture.Home), line);
        var app = Assert.IsType<App>(Application.Current);

        try
        {
            using var session = app.Compose(new DesktopPreferences(fixture.Home), new ManualClock(AppClock.Start));
            PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Light);
            Assert.Equal(Avalonia.Styling.ThemeVariant.Dark, app.ActualThemeVariant);
            Assert.Equal(line, File.ReadAllText(KeypasteHome.SettingsPath(fixture.Home)));
        }
        finally
        {
            PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Dark);
        }
    });

    [Theory]
    [InlineData(840, 100, true)]
    [InlineData(900, 100, true)]
    [InlineData(976, 100, true)]
    [InlineData(999, 100, true)]
    [InlineData(1000, 100, true)]
    [InlineData(840, 200, true)]
    [InlineData(840, 100, false)]
    [InlineData(976, 100, false)]
    [InlineData(999, 100, false)]
    [InlineData(1000, 100, false)]
    [InlineData(840, 200, false)]
    public Task The_activity_logs_sentence_reads_whole_between_840_and_1000(int width, int percent, bool barsHide) => HeadlessSession.On(() =>
    {
        using var bars = new ScrollBarsSetting(barsHide);
        InterfaceZoom.Set(percent);
        using var shell = new RenderedShell("keypaste-tight-log-");
        using var home = new TempAuditHome();
        home.Append("env/dev/STRIPE_KEY");
        Directory.CreateDirectory(Path.GetDirectoryName(KeypasteHome.AuditPath(shell.Home))!);
        File.Copy(home.LogPath, KeypasteHome.AuditPath(shell.Home), overwrite: true);
        shell.Window.Width = width * percent / 100d;
        var log = shell.Show<LogViewModel>(DestinationKind.Log);
        log.RefreshCommand.Press();
        shell.Frame();

        var scroll = shell.Named<Grid>("LogPage").FindAncestorOfType<ScrollViewer>()!;
        Assert.True(scroll.Extent.Width <= scroll.Viewport.Width, $"the log scrolls sideways at {width}");
        var sentence = shell.Window.GetVisualDescendants().OfType<TextBlock>().First(block => block.IsEffectivelyVisible && block.Name == "RowSentence");
        Assert.All(sentence.TextLayout.TextLines, line => Assert.False(line.HasCollapsed, $"{log.Rows[0].Sentence} is cut at {width}"));
    });

    [Theory]
    [InlineData(840, 100, true)]
    [InlineData(900, 100, true)]
    [InlineData(999, 100, true)]
    [InlineData(1000, 100, true)]
    [InlineData(1100, 100, true)]
    [InlineData(1280, 100, true)]
    [InlineData(840, 200, true)]
    [InlineData(840, 100, false)]
    [InlineData(1000, 100, false)]
    [InlineData(840, 200, false)]
    public Task An_environments_note_stays_whole_between_840_and_1000(int width, int percent, bool barsHide) => HeadlessSession.On(() =>
    {
        using var bars = new ScrollBarsSetting(barsHide);
        InterfaceZoom.Set(percent);
        using var shell = new RenderedShell("keypaste-tight-env-", vault =>
        {
            ProjectVariables.Set(vault, "billing", "dev", "SHARED", "value");
            ProjectVariables.Set(vault, "billing", "staging", "SHARED", "value");
            ProjectVariables.Set(vault, "billing", "prod", "SHARED", "other");
        });
        shell.Window.Width = width * percent / 100d;
        shell.Shell.SelectedSidebarRow = shell.Shell.ProjectRowNamed("billing");
        shell.Frame();

        var note = shell.Window.GetVisualDescendants().OfType<TextBlock>().First(block => block.IsEffectivelyVisible && block.Text == "Same as staging");
        Assert.All(note.TextLayout.TextLines, line => Assert.False(line.HasCollapsed, $"the note is cut at {width}"));
        var overprints = ReachableControls.Problems(shell.Window).Where(problem => problem.Contains("overprints", StringComparison.Ordinal)).ToList();
        Assert.True(overprints.Count == 0, string.Join(Environment.NewLine, overprints));

        var root = (Visual)ShellViewOf(shell);
        // The stage's name and project in its header keep clear of its actions.
        var heading = BoundsIn(root, shell.Named<TextBlock>("StageTitle")).Union(BoundsIn(root, shell.Named<TextBlock>("StageSubtitle")));
        foreach (var action in new[] { Named("More actions"), Named("Copy as .env") })
        {
            var actionBounds = BoundsIn(root, action);
            Assert.False(heading.Intersects(actionBounds), $"The stage's heading at {heading} overlaps {AutomationProperties.GetName(action)} at {actionBounds} at {width}");
        }

        // The toolbar over Projects has its own More actions, so look only inside the screen's stage header.
        Button Named(string name) => shell.Window.GetVisualDescendants().OfType<EnvSetsView>().Single().GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && AutomationProperties.GetName(button) == name);
    });

    [Fact]
    public Task The_content_is_tight_only_beside_the_rail_below_824() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tight-wide-");
        shell.Window.Width = WindowChrome.RailBelow;
        shell.Frame();
        Assert.False(shell.Shell.ContentIsTight);

        shell.Window.Width = 824;
        shell.Frame();
        Assert.True(shell.Shell.ShowsRail);
        Assert.False(shell.Shell.ContentIsTight);

        shell.Window.Width = 823;
        shell.Frame();
        Assert.True(shell.Shell.ContentIsTight);

        shell.Window.Width = 1280;
        shell.Shell.ToggleSidebarCommand.Execute(null);
        shell.Frame();
        Assert.False(shell.Shell.ContentIsTight);
    });

    [Fact]
    public void Permission_is_asked_once_at_a_calm_moment_and_never_beside_a_prompt()
    {
        using var notifications = new FakeNotifications();
        var waiting = true;
        var calm = new CalmPermission(notifications, () => waiting);

        calm.Offer();
        Assert.Equal(0, notifications.PermissionAsks);

        waiting = false;
        calm.Offer();
        calm.Offer();
        Assert.Equal(1, notifications.PermissionAsks);
    }

    /// <summary>A request the UI thread has not taken up yet is a prompt about to appear, and the system's dialog must not land beside it.</summary>
    [Fact]
    public Task A_request_on_its_way_to_the_screen_holds_the_permission_back() => HeadlessSession.On(async () =>
    {
        using var notifications = new FakeNotifications();
        using var withdraw = new CancellationTokenSource();
        var clock = new ManualClock(AppClock.Start);
        var screen = new SharedPromptScreen(clock);
        var channel = new WindowApprovalChannel(clock, TimeSpan.FromSeconds(45), screen: screen);
        var calm = new CalmPermission(notifications, () => screen.IsAsking);

        var answer = channel.AskAsync(ApprovalPrompt.For("claude-code", new EntryName("env/ci", "DEPLOY_KEY"), "password", "deploying", "work laptop"), withdraw.Token);

        Assert.True(screen.IsAsking);
        calm.Offer();
        Assert.Equal(0, notifications.PermissionAsks);

        WindowInput.Drain();
        Assert.True(screen.IsAsking);
        calm.Offer();
        Assert.Equal(0, notifications.PermissionAsks);

        await withdraw.CancelAsync();
        await answer;
        WindowInput.Drain();
        Assert.False(screen.IsAsking);
        calm.Offer();
        Assert.Equal(1, notifications.PermissionAsks);
    });

    [Theory]
    [InlineData(nameof(DestinationKind.AgentActivity), true)]
    [InlineData(nameof(DestinationKind.Settings), true)]
    [InlineData(nameof(DestinationKind.Trash), false)]
    public Task Opening_Agents_or_Settings_is_a_calm_moment(string kind, bool asks) => HeadlessSession.On(() =>
    {
        var told = 0;
        using var context = new RenderedShell("keypaste-calm-");
        using var shell = new ShellViewModel(context.Session, context.Home, null, clock: new ManualClock(AppClock.Start)) { CalmMoment = () => told++ };

        shell.Current = Destinations.Of(Enum.Parse<DestinationKind>(kind));

        Assert.Equal(asks ? 1 : 0, told);
    });

    /// <summary>The system's scroll bar setting, as a test sets it, restored at the end, since the app outlives the test.</summary>
    private sealed class ScrollBarsSetting : IDisposable
    {
        private readonly App _app = Assert.IsType<App>(Application.Current);

        internal ScrollBarsSetting(bool autoHide) => _app.ScrollBarsAutoHide = autoHide;

        public void Dispose() => _app.ScrollBarsAutoHide = true;
    }

    private static List<ScrollBar> Bars(RenderedShell shell) =>
        [.. shell.Window.GetVisualDescendants().OfType<ScrollBar>()];

    private static ShellView ShellViewOf(RenderedShell shell) =>
        shell.Window.GetVisualDescendants().OfType<ShellView>().Single();

    private static Rect BoundsIn(Visual root, Control control)
    {
        var at = control.TranslatePoint(default, root)!.Value;
        return new Rect(at, control.Bounds.Size);
    }
}
