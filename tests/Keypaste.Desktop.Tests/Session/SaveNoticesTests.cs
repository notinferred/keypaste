using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>The notice of how a save ended: one that worked goes by itself, one that didn't stays with its reason, and a lock takes away what names a value.</summary>
[Trait("Level", "UI")]
public sealed class SaveNoticesTests
{
    private static readonly SaveEnd _saved = new("claude-code", "PAYMENTS_KEY", "shopfront dev", InProject: true);

    private readonly ManualClock _clock = new(AppClock.Start);
    private int _opened;

    [Fact]
    public Task A_save_that_worked_says_so_without_taking_the_keyboard_and_goes_by_itself() => HeadlessSession.On(() =>
    {
        var notices = Notices();
        notices.Tell(_saved);
        WindowInput.Drain();

        var window = notices.Shown!;
        Assert.False(window.ShowActivated);
        Assert.Equal(("Saved PAYMENTS_KEY", "in shopfront dev"), (Text(window, "TitleText"), Detail(window)));
        Assert.Equal(["shopfront"], window.FindControl<WordsText>("DetailText")!.Words!.Where(word => word.IsName).Select(word => word.Text));
        Assert.False(window.FindControl<Button>("Dismiss")!.IsEffectivelyVisible);
        Assert.Equal("Claude Code", ((SaveNoticeViewModel)window.DataContext!).Agent);
        Assert.Equal(Marks.OfTool("claude-code"), window.FindControl<KpIcon>("ToolMark")!.Mark);
        Assert.Equal("Saved PAYMENTS_KEY in shopfront dev.", ((SaveNoticeViewModel)window.DataContext!).Spoken);

        _clock.Advance(SaveNotices.SavedStays);
        WindowInput.Drain();
        Assert.False(window.IsVisible);
        Assert.Null(notices.Shown);
    });

    [Fact]
    public Task A_save_that_left_no_earlier_version_says_so_and_stays_until_it_is_dismissed() => HeadlessSession.On(() =>
    {
        var notices = Notices();
        notices.Tell(_saved with { HistoryDropped = true });
        WindowInput.Drain();

        var window = notices.Shown!;
        Assert.Equal(("Saved PAYMENTS_KEY", "in shopfront dev", Model.HistoryWords.NotKept), (Text(window, "TitleText"), Detail(window), Text(window, "HistoryNote")));
        Assert.Equal($"Saved PAYMENTS_KEY in shopfront dev. {Model.HistoryWords.NotKept}", ((SaveNoticeViewModel)window.DataContext!).Spoken);
        _clock.Advance(TimeSpan.FromMinutes(5));
        WindowInput.Drain();
        Assert.Same(window, notices.Shown);

        Assert.True(window.FindControl<Button>("Dismiss")!.IsEffectivelyVisible);
        ((SaveNoticeViewModel)window.DataContext!).DismissCommand.Execute(null);
        WindowInput.Drain();
        Assert.Null(notices.Shown);
    });

    [Fact]
    public Task A_save_that_failed_stays_with_its_reason_and_the_next_waits_for_it() => HeadlessSession.On(() =>
    {
        var notices = Notices();
        notices.Tell(_saved with { Problem = "the disk is full" });
        notices.Tell(_saved with { Field = "OTHER_KEY" });
        WindowInput.Drain();

        var window = notices.Shown!;
        Assert.Equal(("PAYMENTS_KEY wasn't saved", "The disk is full."), (Text(window, "TitleText"), Detail(window)));
        _clock.Advance(TimeSpan.FromMinutes(5));
        WindowInput.Drain();
        Assert.Same(window, notices.Shown);

        window.Activate();
        Key(window, PhysicalKey.Escape);
        WindowInput.Drain();
        Assert.False(window.IsVisible);
        Assert.Equal("Saved OTHER_KEY", Text(notices.Shown!, "TitleText"));
        _clock.Advance(SaveNotices.SavedStays);
        WindowInput.Drain();
        Assert.Null(notices.Shown);
    });

    [Fact]
    public Task Open_keypaste_shows_the_window_and_takes_the_notice_away() => HeadlessSession.On(() =>
    {
        var notices = Notices();
        notices.Tell(_saved with { Problem = "the disk is full" });
        WindowInput.Drain();

        ((SaveNoticeViewModel)notices.Shown!.DataContext!).OpenKeypasteCommand.Execute(null);
        WindowInput.Drain();

        Assert.Equal(1, _opened);
        Assert.Null(notices.Shown);
    });

    [Fact]
    public Task A_lock_takes_away_what_was_said_before_it_and_a_save_it_cut_off_says_so() => HeadlessSession.On(() =>
    {
        var notices = Notices();
        notices.Tell(_saved with { Problem = "the disk is full" });
        notices.Tell(_saved with { Problem = "the vault locked first", Locked = true });
        WindowInput.Drain();

        notices.Lock();
        WindowInput.Drain();

        var said = (SaveNoticeViewModel)notices.Shown!.DataContext!;
        Assert.Equal("PAYMENTS_KEY wasn't saved. The vault locked first.", said.Spoken);
        said.DismissCommand.Execute(null);
        WindowInput.Drain();
        Assert.Null(notices.Shown);
    });

    [Fact]
    public Task A_notice_stands_clear_of_a_card_and_stays_on_the_screen() => HeadlessSession.On(() =>
    {
        var area = new PixelRect(0, 0, 1440, 900);
        var alone = new PixelRect(1000, 700, 400, 120);
        Assert.Equal(alone.Position, CardPlacement.ClearOf(area, alone, new PixelRect(1000, 100, 400, 300), 12));

        foreach (var card in new[] { new PixelRect(1000, 40, 400, 300), new PixelRect(1000, 400, 400, 460), new PixelRect(1000, 10, 400, 880) })
        {
            var notice = new PixelRect(1000, 40, 400, 120);
            var placed = new PixelRect(CardPlacement.ClearOf(area, notice, card, 12), notice.Size);
            Assert.False(placed.Intersects(card), $"{placed} lies over {card}");
            Assert.True(area.Contains(placed), $"{placed} leaves the screen");
        }
    });

    private static string Detail(Window window) => Core.Agents.Word.Join(window.FindControl<WordsText>("DetailText")!.Words!);

    private SaveNotices Notices() => new(_clock, new SharedPromptScreen(_clock), () => _opened++);
}
