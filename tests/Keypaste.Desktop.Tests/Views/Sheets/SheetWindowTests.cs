using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Terms;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Terms;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.Views.Sheets;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Sheets;

[Trait("Level", "UI")]
public sealed class SheetWindowTests
{
    [Fact]
    public Task Each_window_hosts_one_sheet_at_the_sheet_width() => HeadlessSession.On(() => ForEachWindow(window =>
    {
        var sheet = Assert.Single(window.GetVisualDescendants().OfType<SheetBox>());
        Assert.Equal(520, sheet.Bounds.Width);
        Assert.Equal(new Thickness(24, 22, 24, 18), sheet.Padding);
        Assert.Equal(new CornerRadius(12), sheet.CornerRadius);
        Assert.Equal(new Thickness(24), sheet.Margin);
        Assert.Equal(default, sheet.BorderThickness);
        Assert.Contains(Enumerable.Range(0, sheet.BoxShadow.Count).Select(i => sheet.BoxShadow[i]), shadow => shadow is { Spread: 1, Blur: 0, IsInset: false });
        Assert.Equal(568, window.ClientSize.Width);
    }));

    [Fact]
    public Task A_long_text_scrolls_without_shrinking_the_title_or_actions_at_double_zoom() => HeadlessSession.On(() =>
    {
        var asking = new TermsAgreementViewModel(TermsOfUse.Carried, string.Join(' ', Enumerable.Repeat(Resources.Strings.AgreeingTurnsCrashReportsOn, 40)), () => { });
        InterfaceZoom.Set(200);
        var window = new TermsAgreementWindow { DataContext = asking, OpensOn = () => new ScreenArea(new PixelRect(0, 0, 860, 480), 1) };
        window.Show();
        try
        {
            WindowInput.Drain();
            DrawnFrame.Capture(window);
            var done = window.FindControl<Button>("Deny")!;
            Assert.True(done.IsFocused);
            Assert.Equal(done.Bounds.Height * 2, InWindow(done, window).Height, 1);
            Assert.True(window.Bounds.Width <= 860 && window.Bounds.Height <= 480, window.Bounds.ToString());
            var scroll = Assert.Single(window.GetVisualDescendants().OfType<ScrollViewer>());
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Assert.True(scroll.Viewport.Height > 0);
            Assert.True(InWindow(scroll, window).Bottom <= InWindow(done, window).Top);
            Assert.True(InWindow(done, window).Bottom <= window.Bounds.Height);
            Key(window, PhysicalKey.Tab);
            Assert.True(window.FindControl<Button>("Agree")!.IsFocused);
            Key(window, PhysicalKey.Tab);
            Assert.True(scroll.IsFocused);
            Key(window, PhysicalKey.PageDown);
            Assert.True(scroll.Offset.Y > 0);
            WindowInput.Escape(window);
            Assert.False(window.IsVisible);
        }
        finally
        {
            window.Close();
            InterfaceZoom.ActualSize();
        }
    });

    [Theory]
    [InlineData("long")]
    [InlineData("rtl")]
    public Task A_small_work_area_keeps_the_scroller_and_footer_in_view(string locale) => HeadlessSession.On(() =>
    {
        using var culture = PseudoLocale.Named(locale);
        InterfaceZoom.Set(200);
        try
        {
            ForEachWindow(window =>
            {
                Assert.True(window.Bounds.Width <= 720 && window.Bounds.Height <= 480, $"{window.Title} at {window.Bounds}");
                Assert.Empty(ReachableControls.Problems(window));
                var body = Assert.Single(window.GetVisualDescendants().OfType<ScrollViewer>());
                Assert.True(body.Viewport.Height > 0, $"{window.Title} left no room for its text");
                var footer = Assert.Single(window.GetVisualDescendants().OfType<Grid>(), grid => grid.Classes.Contains("sheet-foot"));
                Assert.True(InWindow(body, window).Bottom <= InWindow(footer, window).Top);
                if (window is LegalTextWindow)
                {
                    var rule = Assert.Single(window.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("terms-foot"));
                    Assert.True(InWindow(body, window).Bottom <= InWindow(rule, window).Top);
                }
            }, new ScreenArea(new PixelRect(0, 0, 720, 480), 1));
        }
        finally
        {
            InterfaceZoom.ActualSize();
        }
    });

    [Fact]
    public Task Coming_back_to_the_question_starts_on_Cancel_even_after_Agree_had_focus() => HeadlessSession.On(() =>
    {
        var agreed = 0;
        var asking = new TermsAgreementViewModel(TermsOfUse.Carried, Resources.Strings.AgreeingSendsYourSignInLink, () => agreed++);
        var window = new TermsAgreementWindow { DataContext = asking };
        window.Show();
        try
        {
            WindowInput.Drain();
            var sheet = Assert.Single(window.GetVisualDescendants().OfType<SheetBox>());
            var cancel = window.FindControl<Button>("Deny")!;
            Assert.True(cancel.IsFocused);
            Key(window, PhysicalKey.Tab);
            Assert.True(window.FindControl<Button>("Agree")!.IsFocused);
            var before = sheet.Bounds;
            var active = sheet.BoxShadow;
            WindowInput.Deactivate(window);
            Assert.False(window.IsActive);
            Assert.NotEqual(active, sheet.BoxShadow);
            Assert.Equal(before, sheet.Bounds);
            window.Activate();
            WindowInput.Drain();
            Assert.Equal(active, sheet.BoxShadow);
            Assert.True(cancel.IsFocused);
            WindowInput.Enter(window);
            Assert.False(window.IsVisible);
            Assert.False(asking.Agreed);
            Assert.Equal(0, agreed);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Each_window_has_named_keyboard_stops_with_visible_focus() => HeadlessSession.On(() => ForEachWindow(window =>
    {
        var heading = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), block => block.Classes.Contains("dialog-title"));
        Assert.Equal(1, ControlAutomationPeer.CreatePeerForElement(heading).GetHeadingLevel());
        // Start with no ring so the walk can see the first ring appear.
        window.FocusManager!.Focus(null);
        WindowInput.Drain();
        string[] expected = window switch
        {
            LegalTextWindow => ["Terms of use", "Open on keypaste.com", "Close"],
            TermsAgreementWindow => ["Read the terms", "Source code", "Cancel", "Agree"],
            _ => throw new InvalidOperationException(window.Title),
        };
        Assert.Equal("order: " + string.Join(" → ", expected.Select(name => $"\"{name}\"")), Assert.Single(StateChecks.Walk(window)));
    }, new ScreenArea(new PixelRect(0, 0, 1280, 800), 1)));

    /// <summary>141: the terms say when they were last updated, a line that stays as they scroll, and open where they are published, leaving the sheet up.</summary>
    [Fact]
    public Task The_terms_say_when_they_were_updated_and_open_on_keypaste_com() => HeadlessSession.On(() =>
    {
        var window = new LegalTextWindow { DataContext = LegalText.Terms };
        List<Uri> opened = [];
        window.OpenAddress = opened.Add;
        window.Show();
        WindowInput.Drain();

        var words = "Last updated " + TermsOfUse.Carried.Updated.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        var updated = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == words);
        Assert.False(window.FindControl<ScrollViewer>("LegalText")!.IsVisualAncestorOf(updated));

        WindowInput.Tap(window, window.FindControl<Button>("OpenOnline")!);

        Assert.Equal([new Uri("https://keypaste.com/terms")], opened);
        Assert.True(window.IsVisible);
        window.Close();
    });

    [Fact]
    public Task The_reader_refits_when_zoom_or_the_working_area_changes() => HeadlessSession.On(() =>
    {
        var room = new ScreenArea(new PixelRect(0, 0, 1440, 900), 1);
        var window = new LegalTextWindow { DataContext = LegalText.Terms, OpensOn = () => room };
        window.Show();
        try
        {
            WindowInput.Drain();
            var sheet = Assert.Single(window.GetVisualDescendants().OfType<SheetBox>());
            Assert.Equal(520, InWindow(sheet, window).Width);
            InterfaceZoom.Set(200);
            WindowInput.Drain();
            DrawnFrame.Capture(window);
            Assert.Equal(1040, InWindow(sheet, window).Width);
            room = new ScreenArea(new PixelRect(1440, 0, 860, 480), 1);
            window.Position = room.WorkingArea.Position;
            WindowInput.Drain();
            DrawnFrame.Capture(window);
            Assert.True(window.Bounds.Width <= 860 && window.Bounds.Height <= 480, window.Bounds.ToString());
            Assert.Empty(ReachableControls.Problems(window));
        }
        finally
        {
            window.Close();
            InterfaceZoom.ActualSize();
        }
    });

    [Fact]
    public Task A_window_without_transparency_gives_the_sheet_its_whole_area() => HeadlessSession.On(() =>
    {
        var window = new LegalTextWindow { DataContext = LegalText.Terms };
        window.Show();
        try
        {
            WindowInput.Drain();
            window.Classes.Add("opaque");
            WindowInput.Drain();
            var sheet = Assert.Single(window.GetVisualDescendants().OfType<SheetBox>());
            Assert.Equal(new Rect(window.ClientSize), InWindow(sheet, window));
            Assert.Equal(default(CornerRadius), sheet.CornerRadius);
            Assert.Equal(0, sheet.BoxShadow.Count);
            Assert.Equal(new Thickness(1), sheet.BorderThickness);
            Assert.True(window.FindControl<ScrollViewer>("LegalText")!.IsFocused);
            WindowInput.Escape(window);
            Assert.False(window.IsVisible);
        }
        finally
        {
            window.Close();
        }
    });

    private static void Key(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        WindowInput.Drain();
    }

    private static void ForEachWindow(Action<SheetWindow> check, ScreenArea? room = null)
    {
        foreach (var window in Windows())
        {
            if (room is not null)
            {
                window.OpensOn = () => room;
            }

            window.Show();
            try
            {
                WindowInput.Drain();
                DrawnFrame.Capture(window);
                check(window);
            }
            finally
            {
                window.Close();
            }
        }
    }

    private static IEnumerable<SheetWindow> Windows()
    {
        yield return new LegalTextWindow { DataContext = LegalText.Terms };
        yield return new TermsAgreementWindow { DataContext = new TermsAgreementViewModel(TermsOfUse.Carried, Resources.Strings.AgreeingTurnsCrashReportsOn, () => { }) };
    }

    private static Rect InWindow(Visual control, Window window) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(window)!.Value);
}
