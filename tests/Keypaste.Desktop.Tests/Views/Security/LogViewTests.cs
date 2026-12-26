using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Browser;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.Views.Security;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Security;

/// <summary>
/// The one claim about the activity view that is only true of a real visual tree: its XAML parses, its theme
/// resources resolve, and it draws the rows the core's reader parsed and the core's sentence about the file.
/// </summary>
/// <remarks>
/// A compiled binding to a property that does not exist is already a build error, so this is not here to check
/// binding paths. A missing resource key or control is a runtime failure, and this is where it surfaces first.
/// </remarks>
[Trait("Level", "UI")]
public sealed class LogViewTests
{
    private const string _vault = "0123456789abcdef";

    [Fact]
    public Task The_view_shows_the_rows_the_core_read() => HeadlessSession.On(() =>
    {
        using var home = new TempAuditHome();
        home.Append("env/dev/STRIPE_KEY");

        var model = new LogViewModel(home.Home);
        var window = new Window { Content = new LogView { DataContext = model } };

        window.Show();

        var shown = window.GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(block => block.Text)
            .ToList();

        Assert.Contains("STRIPE_KEY", model.Rows[0].Subject, StringComparison.Ordinal);
        Assert.Contains(model.Status, shown);
        Assert.Equal(model.Rows[0].Sentence, ToolTip.GetTip(Sentences(window).Single()));
        Assert.Contains("STRIPE_KEY", model.Rows[0].Sentence, StringComparison.Ordinal);
        Assert.EndsWith(model.Rows[0].Result, model.Rows[0].Sentence, StringComparison.Ordinal);
        Assert.Equal(model.LogPath, ToolTip.GetTip(window.GetVisualDescendants().OfType<Grid>().Single(panel => panel.Name == "LogStatus")));
    });

    [Fact]
    public Task An_edited_record_has_its_own_warning_and_explanation() => HeadlessSession.On(() =>
    {
        using var home = new TempAuditHome();
        home.Append("env/dev/STRIPE_KEY", "env/prod/GITHUB_TOKEN");
        home.Alter();
        var model = new LogViewModel(home.Home);
        var window = new Window { Width = 1100, Height = 800, Content = new LogView { DataContext = model } };
        window.Show();
        try
        {
            DrawnFrame.AssertDrawn(window);
            var row = Assert.Single(model.Rows, record => record.Edited);
            var edited = Assert.Single(window.GetVisualDescendants().OfType<TagChip>(), chip => chip.IsEffectivelyVisible);
            Assert.Same(row, edited.DataContext);
            Assert.Contains("danger", edited.Classes);
            Assert.Equal(row.EditedWords, ToolTip.GetTip(edited));
            Assert.Contains(edited.GetVisualDescendants().OfType<KpIcon>(), icon => icon.Icon == "alert-triangle");
            var label = Assert.Single(edited.GetVisualDescendants().OfType<TextBlock>());
            Assert.Equal("Edited", label.Text);
            Assert.Equal(edited.Foreground, label.Foreground);
            Assert.Contains("Edited", row.RowName, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>An empty log's words stand in the middle of the drawn 420, or of a page shorter than that, so they are in view without scrolling (A40, empty).</summary>
    [Theory]
    [InlineData(700, 210)]
    [InlineData(240, 108)]
    public Task An_empty_logs_words_stand_in_the_middle_of_their_room(double height, double middle) => HeadlessSession.On(() =>
    {
        using var home = new TempAuditHome();
        var model = new LogViewModel(home.Home);
        var window = new Window { Width = 720, Height = height, Content = new LogView { DataContext = model } };
        window.Show();
        WindowInput.Drain();
        var empty = window.GetVisualDescendants().OfType<EmptyState>().Single(state => state.Name == "Empty");

        Assert.True(model.IsEmpty);
        Assert.Equal(middle, empty.TranslatePoint(new Point(0, empty.Bounds.Height / 2), window)!.Value.Y, 0.51);

        home.Append("env/dev/STRIPE_KEY");
        model.Refresh();
        WindowInput.Drain();
        Assert.False(empty.IsEffectivelyVisible);
        window.Close();
    });

    /// <summary>What Check history found, its sentence where it has one, and its links stand on one line where they fit, and none is cut where they don't.</summary>
    [Theory]
    [InlineData(760, true)]
    [InlineData(300, false)]
    public Task What_a_check_found_and_its_links_share_a_line_where_they_fit(double width, bool oneLine) => HeadlessSession.On(() =>
    {
        using var home = new TempAuditHome();
        home.Append("env/dev/STRIPE_KEY");
        using var clipboard = new ClipboardCountdown(new Tests.Clipboard.FakeClipboard(), new ManualClock(AppClock.Start));
        var model = new LogViewModel(home.Home, clipboard: clipboard);
        var window = new Window { Width = width, Height = 800, Content = new LogView { DataContext = model } };
        window.Show();
        model.VerifyCommand.Press();
        WindowInput.Drain();
        var line = window.GetVisualDescendants().OfType<WrapPanel>().Single(panel => panel.Name == "VerdictLine");
        var parts = line.Children.Where(part => part.IsVisible).Select(part => (part.Name, Bounds: part.Bounds)).ToList();

        Assert.Equal(["VerdictHeadline", "CopyHash", "LearnMore"], parts.Select(part => part.Name));
        Assert.Equal(oneLine, parts.Select(part => part.Bounds.Center.Y).Max() - parts.Select(part => part.Bounds.Center.Y).Min() < 4);
        Assert.All(parts, part => Assert.InRange(part.Bounds.Right, 1, line.Bounds.Width + 0.5));
        window.Close();
    });

    [Fact]
    public Task A_sentence_on_two_lines_keeps_the_room_one_line_has() => HeadlessSession.On(() =>
    {
        using var home = new TempAuditHome();
        home.Append("env/dev/STRIPE_KEY");
        var window = new Window { Width = 1100, Height = 800, Content = new LogView { DataContext = new LogViewModel(home.Home) } };
        window.Show();
        DrawnFrame.AssertDrawn(window);
        var row = window.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("log-row") && border.IsEffectivelyVisible);
        var one = Room();
        Assert.Equal(33, row.Bounds.Height);

        window.Width = 480;
        DrawnFrame.AssertDrawn(window);
        var two = Room();

        Assert.Equal(1, one.Lines);
        Assert.Equal(2, two.Lines);
        Assert.InRange(two.Above, one.Above - 1, one.Above + 1);
        Assert.InRange(two.Below, one.Below - 1, one.Below + 1);
        window.Close();

        (int Lines, double Above, double Below) Room()
        {
            var sentence = Assert.Single(Sentences(window));
            var top = sentence.TranslatePoint(new Point(0, sentence.Padding.Top), row)!.Value.Y;
            return (sentence.TextLayout.TextLines.Count, top, row.Bounds.Height - top - sentence.TextLayout.Height);
        }
    });

    [Fact]
    public Task The_log_divider_follows_the_whole_expanded_row() => HeadlessSession.On(() =>
    {
        using var home = new TempAuditHome();
        home.Append("env/dev/STRIPE_KEY");
        var window = new Window { Width = 1100, Height = 800, Content = new LogView { DataContext = new LogViewModel(home.Home) } };
        window.Show();
        DrawnFrame.AssertDrawn(window);
        var rows = window.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "Rows");
        var row = Assert.IsType<ListBoxItem>(rows.ContainerFromIndex(0));
        Assert.Equal(34, row.Bounds.Height);

        rows.SelectedIndex = 0;
        DrawnFrame.AssertDrawn(window);
        Assert.True(row.IsSelected);
        var fill = row.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
        Assert.True(window.TryFindResource("KpSel", window.ActualThemeVariant, out var token));
        Assert.Equal(((ISolidColorBrush)token!).Color, ((ISolidColorBrush)fill.Background!).Color);
        var summary = row.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("log-row"));
        var detail = row.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("log-detail"));
        Assert.True(detail.IsEffectivelyVisible);
        var bottom = fill.TranslatePoint(new Point(0, fill.Bounds.Height), row)!.Value.Y;
        Assert.Equal(0, summary.BorderThickness.Bottom);
        var rule = row.GetVisualDescendants().OfType<Separator>().Single(line => line.IsEffectivelyVisible);
        Assert.True(rule.TranslatePoint(default, row)!.Value.Y >= bottom);
        Assert.Equal(1, rule.Bounds.Height);
        Assert.Equal(summary.TranslatePoint(default, row)!.Value.X, rule.TranslatePoint(default, row)!.Value.X);
        Assert.Equal(summary.Bounds.Width, rule.Bounds.Width);
        window.Close();
    });

    /// <summary>The unread reason's warning carries its sentence itself, beside the result, so no footnote explains it.</summary>
    [Fact]
    public Task The_unread_reasons_warning_says_its_sentence_on_the_row() => HeadlessSession.On(() =>
    {
        using var home = new TempAuditHome();
        home.Write(Release(AuditMethod.Prompt, "run the migration"), Release(AuditMethod.AlwaysAllowed, "send it somewhere else"));

        var model = new LogViewModel(home.Home);
        Assert.True(model.Rows[0].ReasonUnread);
        Assert.False(model.Rows[1].ReasonUnread);
        var window = new Window { Content = new LogView { DataContext = model } };
        window.Show();

        var mark = Assert.Single(window.GetVisualDescendants().OfType<Border>(), border => border is { Name: "UnreadReason", IsEffectivelyVisible: true });
        Assert.Equal(Resources.Strings.ServedFromAnEarlierApprovalUnderAXde6ddd, ToolTip.GetTip(mark));
        Assert.Equal(Resources.Strings.ServedFromAnEarlierApprovalUnderAXde6ddd, Avalonia.Automation.AutomationProperties.GetName(mark));
        Assert.DoesNotContain(Resources.Strings.ServedFromAnEarlierApprovalUnderAXde6ddd, window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
    });

    /// <summary>
    /// The rows sit inside the page's scroller with their own vertical scrolling off, and nothing caps how many lines the log
    /// holds, so the list must still realise only the rows the window shows rather than a container for every line.
    /// </summary>
    [Fact]
    public Task A_long_log_realises_only_the_rows_in_view() => HeadlessSession.On(() =>
    {
        using var home = new TempAuditHome();
        home.Write([.. Enumerable.Range(0, 1_000).Select(i => Release(AuditMethod.Prompt, $"release {i}"))]);

        var model = new LogViewModel(home.Home);
        Assert.Equal(1_000, model.Rows.Count);
        var window = new Window { Width = 1200, Height = 800, Content = new LogView { DataContext = model } };
        window.Show();

        Assert.InRange(window.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 100);
    });

    /// <summary>
    /// The log has one control for the browser's lookups, Your browser under Everyone's menu, which lists them; and at the width
    /// Security gives it each row's sentence reads whole, its result included.
    /// </summary>
    [Fact]
    public Task Your_browser_lists_the_lookups_and_each_sentence_reads_whole() => HeadlessSession.On(() =>
    {
        using var home = new TempAuditHome();
        home.Write(
            RequestRecords.Browser(BrowserIdentity.ChromeWebStore, "Chrome on studio", BrowserAct.List, AuditDecision.Granted, AuditMethod.Exposure, "listed 2 login(s) by name, no password, on https://github.com", "session-one", _vault),
            RequestRecords.BrowserFill(BrowserIdentity.ChromeWebStore, "Chrome on studio", new EntryName("Work", "GitHub"), "https://github.com", AuditDecision.Granted, AuditMethod.Picked, "filled", "session-one", _vault),
            Release(AuditMethod.AlwaysAllowed, "run the migration"));

        var model = new LogViewModel(home.Home);
        // The window less the 52 px rail, as Security › Activity log sits at the renderer's 1280.
        var window = new Window { Width = 1280 - 52, Height = 800, Content = new LogView { DataContext = model } };
        window.Show();
        window.UpdateLayout();

        Assert.DoesNotContain(window.GetVisualDescendants().OfType<CheckBox>(), box => box.IsEffectivelyVisible);
        var sentences = Sentences(window);
        Assert.Contains(sentences, block => ((string)ToolTip.GetTip(block)!).EndsWith("You picked it in the page", StringComparison.Ordinal));
        Assert.All(sentences, block => Assert.False(block.TextLayout.TextLines.Any(line => line.HasCollapsed), $"{ToolTip.GetTip(block)} is cut off"));
        Assert.DoesNotContain(model.Rows, row => row.IsLookup);

        model.Show(LogFilter.Browser);
        window.UpdateLayout();

        Assert.Contains(model.Rows, row => row.IsLookup);
        Assert.Contains(Sentences(window), block => ((string)ToolTip.GetTip(block)!).StartsWith("Listed logins by name", StringComparison.Ordinal));
    });

    [Fact]
    public Task A_refresh_while_the_item_filter_is_open_keeps_the_choice_on_the_same_item() => HeadlessSession.On(() =>
    {
        using var home = new TempAuditHome();
        home.Append("env/dev/MY_KEY");
        var model = new LogViewModel(home.Home);
        var window = new Window { Width = 1100, Height = 760, Content = new LogView { DataContext = model } };
        window.Show();
        WindowInput.Drain();

        var filter = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "LogItem");
        var (menu, _) = Menus.Open(filter);
        var target = model.ItemChoices.Single(choice => choice.Item is not null);
        home.Append("env/dev/ANOTHER_KEY");
        model.Refresh();
        WindowInput.Drain();
        Assert.Equal(3, model.ItemChoices.Count);
        var current = model.ItemChoices.Single(choice => choice.Item == target.Item);
        Assert.NotSame(target, current);
        if (!menu.IsOpen)
        {
            (menu, _) = Menus.Open(filter);
        }

        var row = Menus.Rows(menu).Single(item => Equals(item.Header, target.Label));
        Menus.Choose(menu, row);
        Assert.Same(current, Assert.Single(model.ItemChoices, choice => choice.IsChosen));
        Assert.Same(current, model.Item);
        Assert.Contains("MY_KEY", Assert.Single(model.Rows).Subject, StringComparison.Ordinal);

        model.Item = new LogChoice(LogFilter.All, "no-longer-listed", "old item", "old item only", _ => { });
        Assert.Same(current, model.Item);
        Assert.Same(current, Assert.Single(model.ItemChoices, choice => choice.IsChosen));
        window.Close();
    });

    [Fact]
    public Task The_three_filter_names_and_checks_follow_the_selection_and_refresh() => HeadlessSession.On(() =>
    {
        using var home = new TempAuditHome();
        home.Append("env/dev/STRIPE_KEY");
        var model = new LogViewModel(home.Home);
        var window = new Window { Width = 1100, Height = 760, Content = new LogView { DataContext = model } };
        window.Show();
        WindowInput.Drain();

        Button Filter(string name) => window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

        var who = Filter("LogWho");
        var item = Filter("LogItem");
        var events = Filter("LogEvents");
        foreach (var button in new[] { who, item, events })
        {
            Assert.DoesNotContain("quiet", button.Classes);
            Assert.Equal(12.5, button.GetVisualDescendants().OfType<TextBlock>().Single().FontSize);
            Assert.Equal(12, button.Padding.Left);
            Assert.Equal(12, button.GetVisualDescendants().OfType<KpIcon>().Single().Size);
            var words = button.GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.True(button.GetVisualDescendants().OfType<KpIcon>().Single().TranslatePoint(default, button)!.Value.X > words.TranslatePoint(new Point(words.Bounds.Width, 0), button)!.Value.X, "the arrow is not beside the words");
            Assert.Equal(button.GetVisualDescendants().OfType<TextBlock>().Single().Text, AutomationProperties.GetName(button));
        }

        Assert.True(who.Focus(NavigationMethod.Tab));
        var (menu, windowOfMenu) = Menus.Open(who);
        Menus.WaitOutTheEntrance();
        var first = Menus.Rows(menu).First();
        Assert.True(first.Focus(NavigationMethod.Tab));
        windowOfMenu.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        windowOfMenu.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        WindowInput.Drain();
        windowOfMenu.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        windowOfMenu.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        WindowInput.Drain();
        Menus.WaitOutTheExit(menu);
        Assert.False(menu.IsOpen);
        Assert.Equal(LogFilter.Agents, model.Who.Filter);
        Assert.Equal(model.Who.Label, ControlAutomationPeer.CreatePeerForElement(who).GetName());

        foreach (var button in new[] { item, events })
        {
            var (choices, _) = Menus.Open(button);
            Menus.Choose(choices, Menus.Rows(choices).Skip(1).First());
        }

        Assert.Equal(LogFilter.Denied, model.Event.Filter);
        Assert.Contains("STRIPE_KEY", model.Item.Label, StringComparison.Ordinal);
        var previous = model.Item;
        home.Append("env/dev/ANOTHER_KEY");
        model.Refresh();
        WindowInput.Drain();
        Assert.NotSame(previous, model.Item);
        Assert.Equal(previous.Item, model.Item.Item);
        Assert.True(model.FilterEmpty);

        foreach (var (button, choice) in new[] { (who, model.Who), (item, model.Item), (events, model.Event) })
        {
            Assert.Equal(choice.Label, ControlAutomationPeer.CreatePeerForElement(button).GetName());
            var (choices, _) = Menus.Open(button);
            if (button == item)
            {
                Assert.Equal(model.ItemChoices, Menus.Rows(choices).Select(row => Assert.IsType<LogChoice>(row.DataContext)));
            }

            var chosen = Menus.Rows(choices).Single(row => row.IsChecked);
            Assert.Same(choice, chosen.DataContext);
            Assert.Equal(choice.Label, ControlAutomationPeer.CreatePeerForElement(chosen).GetName());
            Assert.Equal("Chosen", AutomationProperties.GetItemStatus(chosen));
            var check = Menus.Presenter(choices).GetVisualDescendants().OfType<KpIcon>().Single(icon => icon.Icon == "check" && icon.IsEffectivelyVisible);
            Assert.Same(chosen, check.FindAncestorOfType<MenuItem>());
            var words = chosen.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == choice.Label);
            var mark = check.TranslatePoint(default, chosen)!.Value;
            var label = words.TranslatePoint(default, chosen)!.Value;
            Assert.Equal(10, mark.X);
            Assert.Equal(14, check.Bounds.Width);
            Assert.Equal(9, label.X - mark.X - check.Bounds.Width);
            choices.Hide();
            Menus.WaitOutTheExit(choices);
        }

        model.Show(LogFilter.All);
        WindowInput.Drain();
        Assert.Equal("Everyone", AutomationProperties.GetName(who));
        Assert.Equal("All items", AutomationProperties.GetName(item));
        Assert.Equal("All events", AutomationProperties.GetName(events));
        window.Close();
    });

    /// <summary>A name too long for its column ends in it, a gap short of the sentence, and its tooltip has the rest.</summary>
    [Theory]
    [InlineData(600)]
    [InlineData(976)]
    public Task A_long_agents_name_stays_clear_of_the_sentence(int width) => HeadlessSession.On(() =>
    {
        const string name = "windsurf-cascade-background-agent";
        using var home = new TempAuditHome();
        home.Write(Release(AuditMethod.Prompt, "approved once") with { Client = new AuditClient(AuditActor.Agent, name, "0.9.2", null) });
        var window = new Window { Width = width, Height = 600, Content = new LogView { DataContext = new LogViewModel(home.Home) } };
        window.Show();
        WindowInput.Drain();

        var actor = window.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == name);
        var sentence = Sentences(window).Single();
        var end = actor.TranslatePoint(new Point(actor.Bounds.Width, 0), window)!.Value.X;
        var start = sentence.TranslatePoint(default, window)!.Value.X;
        Assert.Contains(actor.TextLayout.TextLines, line => line.HasCollapsed);
        Assert.True(end <= start - 8, $"the name ends at {end} and the sentence starts at {start}");
        Assert.Equal(name, ToolTip.GetTip(actor));
        window.Close();
    });

    private static List<TextBlock> Sentences(Window window) =>
        [.. window.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsEffectivelyVisible && block.Name == "RowSentence")];

    private static AuditRecord Release(AuditMethod method, string reason) => new()
    {
        Tool = "request_credential",
        Client = new AuditClient(AuditActor.Agent, "claude-code", "1.2.3", null),
        Args = AuditArgs.ForCredentialRequest("env/dev/STRIPE_KEY", "password", reason),
        Decision = AuditDecision.Granted,
        Method = method,
        Reason = reason,
    };
}
