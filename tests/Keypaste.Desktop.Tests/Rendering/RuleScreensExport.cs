using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Draws the field types' rule screens for the founder's review, dark only: Every agent's More specific rules, the loosening confirmation
/// inline and as a sheet, and Security's guessed-types finding. It runs only when KEYPASTE_FIELD_SCREENS_OUT names a folder:
/// <code>
/// KEYPASTE_FIELD_SCREENS_OUT=/tmp/rules bash scripts/verify.sh test Keypaste.Desktop.Tests.Rendering.RuleScreensExport
/// </code>
/// </summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class RuleScreensExport
{
    private const string _variable = "KEYPASTE_FIELD_SCREENS_OUT";
    private const string _master = "correct horse battery staple";

    [Fact]
    public Task Rule_screens_are_drawn_to_files() => HeadlessSession.On(async () =>
    {
        var root = Environment.GetEnvironmentVariable(_variable);
        Assert.SkipWhen(string.IsNullOrEmpty(root), $"{_variable} is not set");
        Directory.CreateDirectory(root!);
        PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Dark, Avalonia.Platform.ColorContrastPreference.NoPreference);
        await Draw(root!);
    });

    private static async Task Draw(string output)
    {
        using var demo = new ScreenDrawing.DemoVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, TimeSpan.FromHours(8), demo.Home);
        using var authority = new AppAuthority(session, null, () => new NobodyToAsk());

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(demo.Path, master.Value));
        }

        // Fields keypaste typed by a guess the person never confirmed: Region as Text, released by default; two as Secret, asked.
        var vault = authority.Session.Unlocked!;
        var github = new EntryName("Work", "github");
        vault.EditItem(github, new ItemEdit { Fields = [new FieldEdit("Region", "Region", Type: FieldType.Text, TypeGuessed: true)] });
        vault.SetFields(github, [new FieldWrite("DEPLOY_TOKEN", "demo-deploy-71ac", Protect: true, Type: FieldType.Secret, TypeGuessed: true)]);
        vault.SetFields(new EntryName("Work", "aws-console"), [new FieldWrite("Account ID", "4410-2207-9931", Protect: false, Type: FieldType.Text, TypeGuessed: true), new FieldWrite("ACCESS_KEY", "demo-aws-key-9f", Protect: true, Type: FieldType.Secret, TypeGuessed: true)]);
        vault.Save();

        // A few rules narrower than the type table, as a person who uses projects would have.
        Set(authority, new TypeRule(new RuledType(FieldType.Secret), "claude-code", false, "acme-api", AccessRule.Allow));
        Set(authority, new TypeRule(new RuledType(FieldType.Note), null, true, null, AccessRule.Block));
        Set(authority, new TypeRule(null, "zed", false, null, AccessRule.Block));

        using var shell = new ShellViewModel(authority.Session, demo.Home, authority, clipboard: new FakeClipboard(), clock: clock, post: UiThread.Post);
        var shellView = new ShellView { DataContext = shell };
        var stage = new Grid();
        stage.Children.Add(shellView);
        var window = new MainWindow { Width = 1280, Height = 1900 };
        window.FindControl<ContentControl>("Root")!.Content = stage;
        window.Show();

        shell.Current = Destinations.Of(DestinationKind.AgentActivity);
        var agents = Assert.IsType<AgentActivityViewModel>(shell.Content);
        await agents.Looking;
        agents.OpenEveryAgentCommand.Execute(null);
        var every = agents.EveryAgent!;
        Save(window, output, "rules-1-every-agent-scoped");

        // The inline confirmation sits where the page keeps it, under Commands, so the window is tall enough to show both.
        Choose(every, FieldType.Secret, null, "acme-api", AccessRule.Allow);
        every.AddRuleCommand.Execute(null);
        Save(window, output, "rules-2a-confirm-inline");
        var projectAllow = every.Form!;
        every.CancelGrantCommand.Execute(null);

        Choose(every, FieldType.PrivateKey, "claude-code", null, AccessRule.Allow);
        every.AddRuleCommand.Execute(null);
        Save(window, output, "rules-3a-confirm-inline-private-key");
        var privateKey = every.Form!;
        every.CancelGrantCommand.Execute(null);

        window.Height = 800;
        Sheet(window, stage, projectAllow, output, "rules-2b-confirm-sheet");
        Sheet(window, stage, privateKey, output, "rules-3b-confirm-sheet-private-key");

        shell.Current = Destinations.Of(DestinationKind.Recommendations);
        await shell.Recommendations.Checking;
        window.Height = 1100;
        Save(window, output, "finding-1-guessed-types");

        // Once claude-code may get secrets without asking, guessed secrets join, naming it.
        Set(authority, new TypeRule(new RuledType(FieldType.Secret), "claude-code", false, null, AccessRule.Allow));
        shell.Recommendations.Check();
        Eventually.Holds(() => { WindowInput.Drain(); return shell.Recommendations.GuessedFields.Any(row => row.Field == "ACCESS_KEY"); }, TimeSpan.FromSeconds(10), "the check after the rule never came in");
        Save(window, output, "finding-2-guessed-types-after-a-rule");

        window.Close();
    }

    private static void Set(AppAuthority authority, TypeRule scope) =>
        Assert.True(authority.ChangeRules(scope.Agent ?? Keypaste.Core.Ownership.SessionAuthority.EveryAgent, rules => rules.Setting(scope, scope.Rule, confirmed: true)).Changed);

    private static void Choose(AgentRulesViewModel every, FieldType type, string? agent, string? project, AccessRule rule)
    {
        every.NewType = every.TypeOptions.Single(option => option.Type == new RuledType(type));
        every.NewAgent = every.AgentOptions.FirstOrDefault(option => option.Name == agent) ?? new ScopeOption(agent ?? "Every agent", Name: agent);
        every.NewProject = every.ProjectOptions.FirstOrDefault(option => option.Name == project) ?? new ScopeOption(project ?? "Every project", Name: project);
        every.ChooseNewRuleCommand.Execute(every.NewRuleChoices.Single(choice => choice.Rule == rule));
    }

    /// <summary>The same confirmation as DESIGN's sheet: over a scrim, centred, 520 px wide.</summary>
    private static void Sheet(Window window, Grid stage, LooseningForm form, string output, string name)
    {
        var surface = window.TryFindResource("KpBgPopover", window.ActualThemeVariant, out var found) && found is IBrush brush ? brush : Brushes.Black;
        var scrim = new Border { Background = new SolidColorBrush(Color.FromArgb(0x8C, 0x02, 0x04, 0x08)) };
        var sheet = new Border
        {
            Width = 520,
            Padding = new Thickness(24, 22),
            CornerRadius = new CornerRadius(12),
            Background = surface,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x17, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 24 60 0 #99000000"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new LooseningFormView { DataContext = form },
        };
        stage.Children.Add(scrim);
        stage.Children.Add(sheet);
        Save(window, output, name);
        stage.Children.Remove(sheet);
        stage.Children.Remove(scrim);
    }

    private static void Save(Window window, string output, string name)
    {
        WindowInput.Drain();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
        WindowInput.Drain();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(output, name + ".png"), PngBitmapEncoderOptions.Default);
    }
}
