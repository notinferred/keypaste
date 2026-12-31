using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Keypaste.Core;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.Views.Generator;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Generator;

/// <summary>
/// A page in a browser asks for a new password and the app's one generator comes up over that browser: only Apply gives the page a value,
/// only while it waits, and the window says in one sentence where nothing was filled.
/// </summary>
[Trait("Level", "UI")]
public sealed class PageGeneratorTests
{
    private const nint _browser = 42;

    [Fact]
    public Task It_names_the_site_over_the_browser_and_Close_gives_nothing_and_hands_the_keyboard_back() => On((shell, open) =>
    {
        var page = open("https://shop.example/signup?name=Bank+of+Somewhere", null);

        Assert.IsType<GeneratorWindow>(shell.Front);
        Assert.Null(shell.Front.Owner);
        Assert.False(shell.Shell.IsCovered);
        Assert.Equal(1, shell.Keyboard.Taken);
        Assert.Equal(("shop.example", "in Chrome"), Place(shell));
        Assert.True(shell.Named<Button>("UseGenerated").IsEffectivelyVisible);
        Assert.Null(page.Ask());

        shell.Tap(shell.Named<Button>("CloseGenerator"));

        AssertEnded(PageGeneratorEnd.Closed, page);
        Assert.Null(page.Ask());
        Assert.Null(shell.Shell.Generators.Shown);
        Assert.Equal(_browser, shell.Keyboard.GivenTo);
        Assert.Empty(History(shell));
    });

    [Theory]
    [InlineData("http://shop.example/", "http://shop.example")]
    [InlineData("https://shop.example:8443/", "shop.example:8443")]
    [InlineData("https://xn--pple-43d.example/", "xn--pple-43d.example")]
    public Task A_site_shows_what_sets_it_apart(string url, string shown) => On((shell, open) =>
    {
        open(url, null);
        Assert.Equal(shown, Place(shell).Name);
    });

    [Fact]
    public Task Apply_keeps_the_value_and_waits_for_the_page_to_take_it() => On((shell, open) =>
    {
        var page = open("https://shop.example/signup", null);
        var shown = shell.Shell.Generators.Shown!.Reveal()!;

        Apply(shell);

        var given = page.Ask();
        Assert.Equal(shown, given?.Value);
        var kept = Assert.Single(History(shell));
        Assert.Equal((given!.Value.Kept, "laptop"), (kept.Id, kept.Browser));
        Assert.IsType<GeneratorWindow>(shell.Front);

        page.End(PageGeneratorEnd.Given);
        RenderedShell.Drain();

        Assert.Null(shell.Shell.Generators.Shown);
        Assert.Equal(_browser, shell.Keyboard.GivenTo);
    });

    /// <summary>Neither the page nor the clipboard, by the button, the keys or Return, gets the value while the vault still saves it.</summary>
    [Fact]
    public Task A_page_waits_until_the_value_is_kept() => On((shell, open) =>
    {
        var page = open("https://shop.example/signup", null);
        using var release = new ManualResetEventSlim();
        _ = shell.Session.WritingAsync(() => release.Wait(TimeSpan.FromSeconds(20)));
        var shown = shell.Shell.Generators.Shown!;
        shell.Named<Button>("CopyBesideGenerated").Command!.Execute(null);
        shell.Front.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
        shell.Named<Control>("LengthSlider").Focus();
        shell.Front.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Null(shell.Clipboard.Content);
        Assert.Null(page.Ask());
        Assert.Empty(History(shell));

        release.Set();
        shell.Settle();
        Assert.Equal(shown.Reveal(), shell.Clipboard.Content);
        Assert.Equal(Assert.Single(History(shell)).Id, page.Ask()?.Kept);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_page_that_went_leaves_the_value_to_copy_and_the_window_says_nothing_was_filled(bool applied) => On((shell, open) =>
    {
        var page = open("https://shop.example/signup", null);

        if (applied)
        {
            Apply(shell);
        }

        shell.Clock.Advance(PageGenerator.Lease);
        RenderedShell.Drain();

        AssertEnded(PageGeneratorEnd.Left, page);
        Assert.Null(shell.Shell.Generators.Shown!.Place);
        Assert.Equal("shop.example stopped waiting, so nothing was filled.", shell.Named<TextBlock>("GeneratorNote").Text);
        Assert.False(shell.Named<Button>("UseGenerated").IsEffectivelyVisible);
        Assert.True(shell.Shell.Generators.Shown!.HasValue);
        Assert.True(shell.Named<Button>("CopyGenerated").IsEffectivelyEnabled);
        Assert.Null(page.Ask());
    });

    [Fact]
    public Task A_second_page_takes_the_window_which_says_so_and_a_press_meant_for_the_first_never_fills_it() => On((shell, open) =>
    {
        open("https://shop.example/signup", null);
        var second = Opened(shell, "https://other.example/join", null);

        Assert.Equal("other.example", Place(shell).Name);
        Assert.Equal("Nothing was filled on shop.example.", shell.Named<TextBlock>("GeneratorNote").Text);
        Apply(shell);
        Assert.Null(second.Ask());

        shell.Clock.Advance(Generators.Settles);
        Apply(shell);
        Assert.NotNull(second.Ask());
    });

    [Fact]
    public Task It_starts_from_what_the_site_takes_and_makes_nothing_the_site_refuses() => On((shell, open) =>
    {
        var page = open("https://shop.example/signup", "maxlength: 16; allowed: lower, digit;");
        var shown = shell.Shell.Generators.Shown!;
        Assert.Equal(16, shown.Value.MaskedLength);
        Assert.All(shown.Reveal()!, c => Assert.True(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c)));

        shown.Generator.Length = 17;
        RenderedShell.Drain();

        Assert.Equal("This site takes at most 16 characters.", shell.Named<TextBlock>("GeneratorNote").Text);
        Assert.False(shell.Named<Button>("UseGenerated").IsEffectivelyEnabled);
        Apply(shell);
        Assert.Null(page.Ask());

        shown.Generator.Length = 12;
        RenderedShell.Drain();
        Apply(shell);
        Assert.Equal(12, page.Ask()?.Value.Length);
    });

    [Theory]
    [InlineData("maxlength: 8; allowed: digit;", false)]
    [InlineData(null, true)]
    public Task Only_a_window_that_starts_from_the_persons_own_settings_remembers_them(string? rules, bool remembered) => On((shell, open) =>
    {
        var generators = shell.Shell.Generators;
        generators.Close();
        var before = generators.Preferences!.Current.Generator;
        open("https://shop.example/signup", rules);
        generators.Shown!.Generator.AvoidsLookalikes = true;
        shell.Tap(shell.Named<Button>("CloseGenerator"));

        Assert.Equal(remembered, generators.Preferences.Current.Generator != before);
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Settle();
        Assert.Equal(PasswordRecipe.DefaultLength, generators.Shown.Value.MaskedLength);
        Assert.Equal(remembered, generators.Shown.Generator.AvoidsLookalikes);
    });

    [Fact]
    public Task Nothing_pressed_as_it_opens_applies_and_a_key_held_since_before_does_not_until_let_go() => On((shell, _) =>
    {
        var page = Opened(shell, "https://shop.example/signup", null);
        shell.Named<Button>("UseGenerated").Command!.Execute(null);
        shell.Settle();
        Assert.Null(page.Ask());

        // Its repeats come as presses of their own, with no release.
        shell.Front.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        shell.Clock.Advance(Generators.Settles);
        shell.Front.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        shell.Settle();
        Assert.Null(page.Ask());

        shell.Front.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        shell.Front.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        shell.Settle();
        Assert.NotNull(page.Ask());
    });

    [Fact]
    public Task A_long_site_is_cut_at_its_start_so_whose_it_is_always_shows() => On((shell, open) =>
    {
        const string site = "accounts.google.com.signin.oauth.identifier.continue.session.evil.example";
        var page = open($"https://{site}/", null);
        AssertEndShown(shell);

        // Once it has gone the note names it whole, on as many lines as it takes.
        page.End(PageGeneratorEnd.Left);
        shell.Settle();
        var note = shell.Named<TextBlock>("GeneratorNote");
        Assert.Equal($"{site} stopped waiting, so nothing was filled.", note.Text);
        Assert.All(note.TextLayout.TextLines, line => Assert.False(line.HasCollapsed || line.Width > note.Bounds.Width + 1));

        open($"https://{site}/", null);
        open("https://other.example/", null);
        Assert.Equal("Nothing was filled on evil.example.", shell.Named<TextBlock>("GeneratorNote").Text);

        static void AssertEndShown(RenderedShell shell)
        {
            var name = shell.Named<TextBlock>("GeneratorPlaceName");
            var drawn = string.Concat(name.TextLayout.TextLines[0].TextRuns.Select(run => run.Text.ToString()));
            Assert.Equal(site, name.Text);
            Assert.EndsWith(".evil.example", drawn, StringComparison.Ordinal);
            Assert.DoesNotContain("accounts", drawn, StringComparison.Ordinal);
        }
    });

    [Fact]
    public Task An_old_extension_gets_the_window_with_what_to_update_and_only_Copy() => On((shell, open) =>
    {
        var page = open("https://shop.example/signup", null);
        page.End(PageGeneratorEnd.Outdated);
        RenderedShell.Drain();

        Assert.Equal("shop.example can’t be filled until you update keypaste in Chrome.", shell.Named<TextBlock>("GeneratorNote").Text);
        Assert.False(shell.Named<Button>("UseGenerated").IsEffectivelyVisible);
    });

    [Fact]
    public Task A_lock_closes_it_with_its_value_and_the_page_gets_nothing() => On((shell, open) =>
    {
        var page = open("https://shop.example/signup", null);
        var shown = shell.Shell.Generators.Shown!;

        shell.PressLock();

        Assert.Same(shell.Window, shell.Front);
        Assert.True(shown.Value.IsZeroed);
        Assert.True(page.Ended.IsCompleted);
        Assert.Null(page.Ask());
    });

    private static void AssertEnded(PageGeneratorEnd how, PageGenerator page)
    {
        Assert.True(page.Ended.IsCompleted);
        Assert.Equal(how, page.Ended.Result);
    }

    private static void Apply(RenderedShell shell)
    {
        shell.Shell.Generators.Shown!.UseCommand.Execute(null);
        shell.Settle();
    }

    private static (string? Name, string? Detail) Place(RenderedShell shell) =>
        (shell.Named<TextBlock>("GeneratorPlaceName").Text, shell.Named<TextBlock>("GeneratorPlaceDetail").Text);

    private static IReadOnlyList<GeneratedValue> History(RenderedShell shell)
    {
        using var read = shell.Session.Read();
        return read.Vault!.ReadGeneratorHistory();
    }

    private static Task On(Action<RenderedShell, Func<string, string?, PageGenerator>> test) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-page-generator-");
        shell.Keyboard.App = _browser;
        test(shell, (url, rules) =>
        {
            var page = Opened(shell, url, rules);
            shell.Clock.Advance(Generators.Settles);
            return page;
        });
    });

    private static PageGenerator Opened(RenderedShell shell, string url, string? rules)
    {
        Assert.True(LoginLookup.TryRead(url, null, httpAuthentication: false, out var lookup, out _));
        Assert.True(PagePasswordRules.TryRead(lookup.Page.Host, rules ?? string.Empty, null, null, string.Empty, out var limits, out _));
        var vault = VaultIdentity.Of(shell.Session.Home, shell.Session.VaultPath!);
        var page = new PageGenerator("laptop", "Chrome", lookup.Page, vault, limits, shell.Clock);
        shell.Shell.Generators.OpenFor(page, shell.Session, shell.Shell.Clipboard);
        shell.Settle();
        return page;
    }
}
