using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.Views.Generator;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

internal static partial class ScreenDrawing
{
    /// <summary>The generator's window for each kind of place it fills and each state its settings leave it in.</summary>
    internal static void DrawGenerator(string output)
    {
        var clock = new ManualClock(AppClock.Start);
        using var clipboard = new ClipboardCountdown(new FakeClipboard(), clock);
        using var field = new SecretField(clipboard);
        var generators = new Generators(clock: clock);
        using var windows = new GeneratorWindows(generators, () => null);

        using var alone = Open(null, generators.Close);
        Save("no-place");
        var window = windows.Window!;
        var slider = window.GetVisualDescendants().OfType<Slider>().Single(slider => slider.Name == "LengthSlider");
        WindowInput.Hover(window, slider);
        Save("slider-under-the-pointer");
        var held = slider.TranslatePoint(new Point(slider.Bounds.Width * 0.7, 2), window)!.Value;
        window.MouseDown(held, MouseButton.Left);
        Save("slider-dragged");
        window.MouseUp(held, MouseButton.Left);
        window.MouseMove(default);
        Button("CloseGeneratorCross").Focus(NavigationMethod.Tab);
        Save("focus-on-close");
        alone.Generator.Length = 64;
        Save("64-characters");
        alone.Generator.Length = GeneratorViewModel.MaximumLength;
        Save("256-characters");
        alone.Generator.Uppercase = alone.Generator.Lowercase = alone.Generator.Digits = alone.Generator.Symbols = false;
        Assert.NotNull(alone.Generator.Error);
        Save("no-characters-chosen");
        alone.Generator.UseWords = true;
        Save("passphrase");
        alone.Generator.Separator = "\\";
        alone.Generator.Capitalize = alone.Generator.AddNumber = true;
        alone.Generator.WordCount = GeneratorViewModel.MaximumWords;
        Save("passphrase-of-32-words");

        using var login = Open(new GeneratorUse(new GeneratorPlace("GitHub", "Password"), GeneratorUse.Into(field)));
        Save("for-a-login");
        using var person = Open(new GeneratorUse(new GeneratorPlace("The shared account of the whole design team", "Recovery passphrase · Work"), GeneratorUse.Into(field)));
        Save("for-a-long-name");
        using var key = Open(new GeneratorUse(new GeneratorPlace("SESSION_SECRET", "shopfront › dev, staging · Work", IsMachineName: true), GeneratorUse.Into(field)));
        Save("for-a-project-key");
        using var asked = Open(new GeneratorUse(new GeneratorPlace("CRON_SECRET", "to shopfront dev, for Claude Code’s request", IsMachineName: true), GeneratorUse.Into(field)) { FromCard = true });
        Save("for-an-agents-request");
        asked.LosePlace("Claude Code’s request", "ended");
        Save("after-the-request-ended");

        using var page = Page("https://accounts.shop.example/signup", clock);
        using var site = Open(new GeneratorUse(new GeneratorPlace(page.Site, "in Chrome") { IsSite = true }, _ => false) { Page = page });
        Save("for-a-website");
        site.LosePlace(page.Site, Resources.Strings.PageLeft);
        Save("after-the-page-left");
        using var disguised = Page("https://accounts.google.com.signin.oauth.identifier.continue.evil.example/", clock);
        using var long_ = Open(new GeneratorUse(new GeneratorPlace(disguised.Site, "in Chrome") { IsSite = true }, _ => false) { Page = disguised });
        Save("for-a-long-website");
        generators.Close();

        GeneratorWindowViewModel Open(GeneratorUse? use, Action? history = null)
        {
            var opened = new GeneratorWindowViewModel(generators, clipboard, _ => Task.FromResult<KeepFailure?>(null), use, history);
            generators.Open(opened);
            return opened;
        }

        Button Button(string name) => windows.Window!.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

        void Save(string name) => ScreenDrawing.Save(windows.Window!, output, "13b-generator-" + name);
    }

    private static PageGenerator Page(string url, ManualClock clock)
    {
        Assert.True(LoginLookup.TryRead(url, null, httpAuthentication: false, out var lookup, out _));
        Assert.True(PagePasswordRules.TryRead(lookup.Page.Host, string.Empty, null, null, string.Empty, out var limits, out _));
        return new PageGenerator("laptop", "Chrome", lookup.Page, VaultIdentity.Of(Path.GetTempPath(), Path.Combine(Path.GetTempPath(), "none.kdbx")), limits, clock);
    }
}
