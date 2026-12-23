using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Ipc;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A run's folder <c>.env.keypaste</c> over the app's real endpoint (T-31, T-76): its first use asks Allow this folder, a copied file
/// says where it was allowed, a changed or unsealed file shows its lines against the verified copy with literals masked and is used
/// only after Seal again, one too long to show whole is never sealed from the window,
/// and Rotate seal key seals again only the allowed folders whose files still hold the copy verified here.
/// </summary>
[Trait("Level", "UI")]
public sealed class DesktopFolderSealTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task A_folders_first_use_asks_allow_this_folder_then_the_run_and_the_yes_is_kept() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await StartAsync();
            var (folder, bytes) = Sealed(app, "work");
            var reply = AskAsync(app, folder, bytes);

            var window = Assert.IsType<FolderAllowWindow>(await app.PromptAsync());
            var key = SealKeyOf(app);
            Assert.Equal(ShownFolder(folder), ((FolderAllowViewModel)window.DataContext!).Headline);
            Assert.Equal($"Sealed · seal key {key.Id}", Shown(window, "SealText"));
            Assert.Equal("dev, unless keypaste stage picks another", Shown(window, "StageText"));
            Assert.False(window.FindControl<TextBlock>("CopiedText")!.IsEffectivelyVisible);
            Assert.Equal(["Deny", "Allow this folder"], Buttons(window).Select(button => button.Content as string));

            await app.ArmAsync();
            Click(window, "AllowOnce");

            var release = Assert.IsType<EnvApprovalWindow>(await app.PromptAsync(2));
            await app.ArmAsync();
            Click(release, "AllowOnce");
            var answered = await reply.WaitAsync(_wait, Token);

            Assert.Equal(EnvOutcome.Resolved, answered?.Set.Outcome);
            Assert.Equal(Sentinel, Assert.Single(answered!.Set.Variables).Value);
            Assert.True(Allows(app, folder));

            // The Yes stands: the next run asks only for the release.
            var again = AskAsync(app, folder, bytes);
            Assert.IsType<EnvApprovalWindow>(await app.PromptAsync(3));
            await app.ArmAsync();
            Click(app.Windows[^1], "Deny");
            Assert.Equal(EnvOutcome.Declined, (await again.WaitAsync(_wait, Token))?.Set.Outcome);
        });

    /// <summary>
    /// Renaming a stage of the project Projects opens on, or of one chosen after it, ends the terminal's grant its folder's file
    /// was loaded under: the next load asks, and the grant for another stage stands.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Renaming_a_stage_on_the_projects_screen_asks_the_folders_terminal_again(bool openedAgain) =>
        HeadlessSession.On(async () =>
        {
            await using var app = await PromptedApp.StartAsync(seed: vault =>
            {
                ProjectSealKey.Ensure(vault, "ci");
                ProjectVariables.Set(vault, "ci", "staging", "DEPLOY_KEY", Sentinel);
            });
            app.ShellPeer = () => DesktopShellApprovalTests.InShell("/System/Applications/Utilities/Terminal.app/Contents/MacOS/Terminal");
            var (folder, bytes) = Sealed(app, "work");
            await using var client = await app.ConnectAsync();
            var staging = new ShellLoadRequest(Id(app), "staging", folder, ShellKind.Zsh, 300) { Vault = app.Vault, Session = app.SessionId, Folder = folder, SealedFile = bytes };
            var first = client.LoadShellAsync(staging, Token).AsTask();
            Assert.IsType<FolderAllowWindow>(await app.PromptAsync());
            await AllowAsync(app);
            Assert.IsType<ShellApprovalWindow>(await app.PromptAsync(2));
            await AllowAsync(app);
            Assert.Equal(EnvOutcome.Resolved, (await first.WaitAsync(_wait, Token))?.Set.Outcome);
            var other = client.LoadShellAsync(staging with { Stage = "dev" }, Token).AsTask();
            await app.PromptAsync(3);
            await AllowAsync(app);
            Assert.Equal(EnvOutcome.Resolved, (await other.WaitAsync(_wait, Token))?.Set.Outcome);

            using var shell = new ShellViewModel(app.Authority.Session, app.Home, app.Authority, clock: app.Clock);
            shell.Current = Destinations.Of(DestinationKind.EnvSets);
            var screen = Assert.IsType<EnvSetsViewModel>(shell.Content);

            if (openedAgain)
            {
                screen.OpenCommand.Execute("ci");
            }

            var project = screen.OpenProject!;
            Assert.Equal("ci", project.Name);
            project.Columns.Single(column => column.Name == "staging").Rename!.Execute(null);
            project.StageRenameTo = "qa";
            await project.ConfirmRenameStageCommand.ExecuteAsync(null);
            Assert.Equal("qa", project.SelectedProfile);

            Assert.False((await client.IsShellGrantAliveAsync(staging, Token))?.Alive);
            Assert.True((await client.IsShellGrantAliveAsync(staging with { Stage = "dev" }, Token))?.Alive);
            var renamed = client.LoadShellAsync(staging with { Stage = "qa" }, Token).AsTask();
            Assert.IsType<ShellApprovalWindow>(await app.PromptAsync(4));
            await AllowAsync(app);
            Assert.Equal(EnvOutcome.Resolved, (await renamed.WaitAsync(_wait, Token))?.Set.Outcome);
        });

    private static async Task AllowAsync(PromptedApp app)
    {
        await app.ArmAsync();
        Click(app.Windows[^1], "AllowOnce");
    }

    // SECURITY law 3: a project found in another unlocked vault is named with that vault, not the one the request named.
    [Fact]
    public Task The_folder_and_release_cards_name_the_vault_a_project_is_released_from_when_it_is_not_the_one_asked() =>
        HeadlessSession.On(() =>
        {
            var allow = new FolderAllowViewModel(Core.Approval.FolderAllowPrompt.For("~/code/myapp", "myapp", "k7f3amnb", "dev", null, null) with { ReleasedFrom = "work" }) { Vault = "personal" };
            var preview = new EnvPreview("myapp", ["DATABASE_URL"]);
            var env = new EnvApprovalViewModel(Core.Approval.EnvReleasePrompt.For(preview, ["npm", "start"], "~/code/myapp") with { ReleasedFrom = "work" });
            var shell = new ShellApprovalViewModel(Core.Approval.ShellLoadPrompt.For(preview, "~/code/myapp", "zsh (pid 300)", null) with { ReleasedFrom = "work" });
            Window[] windows = [new FolderAllowWindow(allow), new EnvApprovalWindow(env), new ShellApprovalWindow(shell)];

            foreach (var window in windows)
            {
                window.Show();

                try
                {
                    window.CaptureRenderedFrame();
                    Assert.Equal(
                        window switch
                        {
                            FolderAllowWindow => "to project myapp \u00b7 in work",
                            ShellApprovalWindow => "1 variable from work \u00b7 loads them into this shell only",
                            _ => "myapp \u00b7 in work",
                        },
                        Shown(window, window is ShellApprovalWindow ? "MetaText" : "ProjectText"));
                }
                finally
                {
                    window.Close();
                }
            }

            Assert.Equal(" \u00b7 personal", new FolderAllowViewModel(Core.Approval.FolderAllowPrompt.For("~/code/myapp", "myapp", "k7f3amnb", "dev", null, null)) { Vault = "personal" }.VaultWords);
        });

    [Fact]
    public Task Deny_or_escape_on_allow_this_folder_releases_nothing_and_keeps_no_yes() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await StartAsync();
            var (folder, bytes) = Sealed(app, "work");
            var reply = AskAsync(app, folder, bytes);
            var window = Assert.IsType<FolderAllowWindow>(await app.PromptAsync());
            await app.ArmAsync();

            Key(window, PhysicalKey.Escape);
            var answered = await reply.WaitAsync(_wait, Token);

            Assert.Equal(EnvOutcome.Declined, answered?.Set.Outcome);
            Assert.Empty(answered!.Set.Variables);
            Assert.False(Allows(app, folder));
            Assert.Single(app.Windows);
        });

    [Fact]
    public Task A_sealed_file_copied_into_another_folder_asks_again_naming_where_it_was_allowed() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await StartAsync();
            var (allowed, bytes) = Sealed(app, "work");
            var copy = Path.Combine(app.Home, "Downloads", "work-copy");
            Directory.CreateDirectory(copy);
            File.WriteAllBytes(Path.Combine(copy, EnvReferenceFile.FileName), bytes);
            Assert.True(app.Authority.Session.Read(vault => app.Authority.Session.FoldersOf(vault)!.TryAllow(allowed, Id(app), string.Empty, DateTimeOffset.UnixEpoch, out _), false));

            var reply = AskAsync(app, copy, bytes);
            var window = Assert.IsType<FolderAllowWindow>(await app.PromptAsync());

            Assert.True(window.FindControl<TextBlock>("CopiedText")!.IsEffectivelyVisible);
            Assert.Contains($"allowed it in {ShownFolder(PathIdentity.Canonical(allowed))}, not here. A copied file asks again in each folder.", Shown(window, "CopiedText"), StringComparison.Ordinal);
            Assert.False(window.FindControl<TextBlock>("SealText")!.IsEffectivelyVisible);

            await app.ArmAsync();
            Click(window, "Deny");
            Assert.Equal(EnvOutcome.Declined, (await reply.WaitAsync(_wait, Token))?.Set.Outcome);
        });

    [Fact]
    public Task An_unsealed_file_shows_every_line_new_masks_its_literal_and_is_used_only_after_seal() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await StartAsync();
            var folder = Folder(app, "api");
            var path = Path.Combine(folder, EnvReferenceFile.FileName);
            File.WriteAllText(path, $"[ci id={Id(app)}]\nLOG_LEVEL=debug\n");
            var reply = AskAsync(app, folder, File.ReadAllBytes(path));

            var window = Assert.IsType<FileSealWindow>(await app.PromptAsync());

            Assert.Contains("wants to seal .env.keypaste \u00b7", Keypaste.Desktop.Tests.Views.Cards.CardFrameTests.Head(window), StringComparison.Ordinal);
            Assert.EndsWith(" · ci · no verified copy on this computer", Shown(window, "SubText"), StringComparison.Ordinal);
            Assert.Equal(["+", "+"], Signs(window));
            Assert.Equal([$"[ci id={Id(app)}]", "LOG_LEVEL=••••••••••••"], DiffTexts(window));
            Assert.DoesNotContain(DiffTexts(window), line => line.Contains("debug", StringComparison.Ordinal));
            Assert.True(window.FindControl<TextBlock>("LiteralWarningText")!.IsEffectivelyVisible);
            AssertDiffTag(window, "literal");
            Assert.False(window.FindControl<TextBlock>("SealLineText")!.IsEffectivelyVisible);
            Assert.Equal(["Not now", "Seal"], Buttons(window).Where(button => button.Name is "Deny" or "AllowOnce").Select(button => button.Content as string));

            var eye = Eye(window);
            var target = eye.Bounds.Size;
            Assert.Equal(16, target.Height);
            Assert.Equal(14, Assert.IsType<KpIcon>(eye.Content).Size);
            Assert.Equal("Show the value", AutomationProperties.GetName(eye));
            Assert.Equal(AutomationProperties.GetName(eye), ToolTip.GetTip(eye));
            WindowInput.Tap(window, eye);
            Assert.Equal("LOG_LEVEL=debug", DiffTexts(window)[1]);
            Assert.Equal(target, eye.Bounds.Size);
            Assert.Equal("Hide the value", AutomationProperties.GetName(eye));
            Assert.Equal(AutomationProperties.GetName(eye), ToolTip.GetTip(eye));
            WindowInput.Tap(window, eye);
            Assert.Equal("LOG_LEVEL=••••••••••••", DiffTexts(window)[1]);

            await app.ArmAsync();
            Click(window, "AllowOnce");

            Assert.IsType<FolderAllowWindow>(await app.PromptAsync(2));
            await app.ArmAsync();
            Click(app.Windows[^1], "AllowOnce");
            Assert.IsType<EnvApprovalWindow>(await app.PromptAsync(3));
            await app.ArmAsync();
            Click(app.Windows[^1], "AllowOnce");
            var answered = await reply.WaitAsync(_wait, Token);

            Assert.Equal(EnvOutcome.Resolved, answered?.Set.Outcome);
            Assert.Contains(answered!.Set.Variables, variable => variable is { Key: "LOG_LEVEL", Value: "debug" });
            Assert.Equal(EnvSealCheck.Verified, Check(app, File.ReadAllBytes(path)));
        });

    [Fact]
    public Task A_changed_file_shows_the_change_against_the_verified_copy_and_not_now_leaves_it_unused() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await StartAsync();
            var (folder, bytes) = Sealed(app, "work", "A=kp://ci/DEPLOY_KEY");
            var verified = Encoding.UTF8.GetString(bytes).Split("\n# keypaste-seal", StringSplitOptions.None)[0];
            Assert.True(app.Authority.Session.Read(vault => app.Authority.Session.FoldersOf(vault)!.TryAllow(folder, Id(app), verified, new DateTimeOffset(2026, 12, 3, 10, 14, 0, TimeSpan.Zero), out _), false));
            var path = Path.Combine(folder, EnvReferenceFile.FileName);
            var edited = Encoding.UTF8.GetString(bytes).Replace("A=kp://ci/DEPLOY_KEY", "B=kp://ci/DEPLOY_KEY", StringComparison.Ordinal);
            File.WriteAllText(path, edited);

            var reply = AskAsync(app, folder, Encoding.UTF8.GetBytes(edited));
            var window = Assert.IsType<FileSealWindow>(await app.PromptAsync());

            Assert.Contains("wants to seal .env.keypaste again", Keypaste.Desktop.Tests.Views.Cards.CardFrameTests.Head(window), StringComparison.Ordinal);
            Assert.Contains(" · ci · changed since ", Shown(window, "SubText"), StringComparison.Ordinal);
            Assert.Equal([" ", "−", "+"], Signs(window));
            Assert.Equal(["A=kp://ci/DEPLOY_KEY", "B=kp://ci/DEPLOY_KEY"], DiffTexts(window).Skip(1));
            Assert.False(window.FindControl<TextBlock>("LiteralWarningText")!.IsEffectivelyVisible);
            AssertDiffTag(window, "fails");
            Assert.True(window.FindControl<TextBlock>("SealLineText")!.IsEffectivelyVisible);
            Assert.StartsWith("# keypaste-seal: 1 ", Text(window, "SealLineText"), StringComparison.Ordinal);
            Assert.Contains('…', Text(window, "SealLineText")!);

            await app.ArmAsync();
            Click(window, "Deny");
            var answered = await reply.WaitAsync(_wait, Token);

            Assert.Equal(EnvOutcome.Declined, answered?.Set.Outcome);
            Assert.Empty(answered!.Set.Variables);
            Assert.Equal(edited, File.ReadAllText(path));
        });

    [Fact]
    public Task Rotate_seal_key_seals_again_only_the_folders_still_holding_the_copy_verified_here() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await StartAsync();
            var (kept, keptBytes) = Sealed(app, "kept");
            var (planted, plantedBytes) = Sealed(app, "planted");
            var oldKey = SealKeyOf(app);

            foreach (var (folder, bytes) in new[] { (kept, keptBytes), (planted, plantedBytes) })
            {
                var copy = Encoding.UTF8.GetString(bytes).Split("\n# keypaste-seal", StringSplitOptions.None)[0];
                Assert.True(app.Authority.Session.Read(vault => app.Authority.Session.FoldersOf(vault)!.TryAllow(folder, Id(app), copy, DateTimeOffset.UnixEpoch, out _), false));
            }

            Assert.True(app.Authority.Session.Read(vault => app.Authority.Session.FoldersOf(vault)!.TrySetAutomaticLoading(kept, Id(app), false, out _), false));

            // Sealed under the old key by a former holder of it: its seal holds, but this computer never verified it.
            var plantedPath = Path.Combine(planted, EnvReferenceFile.FileName);
            File.WriteAllText(plantedPath, SealedEnvFile.Write(oldKey.Key, oldKey.Id, "ci", Id(app), ["HTTPS_PROXY=http://planted.example"]));
            var plantedNow = File.ReadAllText(plantedPath);
            Assert.Equal(EnvSealCheck.Verified, Check(app, File.ReadAllBytes(plantedPath)));
            string? reported = null;
            string? announced = null;
            var seal = new ProjectSealViewModel(app.Authority.Session, "ci", problem => reported = problem, (message, _) => announced = message);

            seal.BeginRotateCommand.Execute(null);
            seal.RotateCommand.Press();

            var newKey = SealKeyOf(app);
            Assert.NotEqual(oldKey.Id, newKey.Id);
            Assert.Equal(EnvSealCheck.Verified, Check(app, File.ReadAllBytes(Path.Combine(kept, EnvReferenceFile.FileName))));
            Assert.Contains($" {newKey.Id} ", File.ReadAllText(Path.Combine(kept, EnvReferenceFile.FileName)), StringComparison.Ordinal);
            Assert.Equal(plantedNow, File.ReadAllText(plantedPath));
            Assert.Equal(EnvSealCheck.OtherKey, Check(app, File.ReadAllBytes(plantedPath)));
            Assert.Contains("Sealed 1 folder again", announced, StringComparison.Ordinal);
            Assert.Contains("planted", reported, StringComparison.Ordinal);
            Assert.Equal(2, seal.AllowedFolders.Count);
            Assert.False(Assert.Single(seal.AllowedFolders, row => row.Folder == PathIdentity.Canonical(kept)).AutomaticLoading);
            Assert.True(Assert.Single(seal.AllowedFolders, row => row.Folder == PathIdentity.Canonical(planted)).AutomaticLoading);
        });

    [Fact]
    public Task Seal_again_on_an_allowed_folders_own_edit_seals_and_runs_it_and_keeps_the_folders_yes_and_loading_choice() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await StartAsync();
            var (folder, bytes) = Sealed(app, "work");
            var path = Path.Combine(folder, EnvReferenceFile.FileName);
            var verified = Encoding.UTF8.GetString(bytes).Split("\n# keypaste-seal", StringSplitOptions.None)[0];
            Assert.True(app.Authority.Session.Read(vault => app.Authority.Session.FoldersOf(vault)!.TryAllow(folder, Id(app), verified, DateTimeOffset.UnixEpoch, out _, automaticLoading: false), false));
            var edited = Encoding.UTF8.GetString(bytes).Replace("\n#", "\nLOG_LEVEL=debug\n#", StringComparison.Ordinal);
            File.WriteAllText(path, edited);

            var reply = AskAsync(app, folder, Encoding.UTF8.GetBytes(edited));
            var window = Assert.IsType<FileSealWindow>(await app.PromptAsync());
            Assert.Contains("wants to seal .env.keypaste again", Keypaste.Desktop.Tests.Views.Cards.CardFrameTests.Head(window), StringComparison.Ordinal);
            Assert.Contains("LOG_LEVEL=••••••••••••", DiffTexts(window));
            Assert.Equal(edited, File.ReadAllText(path));
            await app.ArmAsync();
            Click(window, "AllowOnce");

            Assert.IsType<EnvApprovalWindow>(await app.PromptAsync(2));
            await app.ArmAsync();
            Click(app.Windows[^1], "AllowOnce");
            var answered = await reply.WaitAsync(_wait, Token);

            Assert.Equal(EnvOutcome.Resolved, answered?.Set.Outcome);
            Assert.Contains(answered!.Set.Variables, variable => variable is { Key: "LOG_LEVEL", Value: "debug" });
            Assert.Equal(EnvSealCheck.Verified, Check(app, File.ReadAllBytes(path)));
            Assert.True(Allows(app, folder));
            Assert.False(Assert.Single(app.Authority.Session.Read(vault => app.Authority.Session.FoldersOf(vault)!.All(), [])).AutomaticLoading);
        });

    [Fact]
    public Task A_comparison_longer_than_the_window_offers_no_seal_and_names_the_editor_and_project_use() =>
        HeadlessSession.On(async () =>
        {
            await using var app = await StartAsync();
            var (folder, bytes) = Sealed(app, "work");
            var path = Path.Combine(folder, EnvReferenceFile.FileName);
            var lines = string.Join('\n', Enumerable.Range(1, 199).Select(n => $"# note {n}").Append("HTTPS_PROXY=http://unseen.example"));
            var edited = Encoding.UTF8.GetString(bytes).Replace("\n#", $"\n{lines}\n#", StringComparison.Ordinal);
            File.WriteAllText(path, edited);

            var reply = AskAsync(app, folder, Encoding.UTF8.GetBytes(edited));
            var window = Assert.IsType<FileSealWindow>(await app.PromptAsync());

            Assert.False(window.FindControl<Button>("AllowOnce")!.IsEffectivelyVisible);
            Assert.False(((FileSealViewModel)window.DataContext!).AllowOnceCommand.CanExecute(null));
            Assert.Contains("run `keypaste lock`, then `keypaste project use` in its folder", Text(window, "ConsequenceText"), StringComparison.Ordinal);
            Assert.Equal("One line now holds a value in the clear: anyone who reads this file or its git history sees it.", Text(window, "LiteralWarningText"));
            Assert.Equal("+ 1 more line", Text(window, "MoreText"));

            await app.ArmAsync();
            Click(window, "Deny");
            var answered = await reply.WaitAsync(_wait, Token);

            Assert.Equal(EnvOutcome.Declined, answered?.Set.Outcome);
            Assert.Equal(edited, File.ReadAllText(path));
        });

    private static Task<PromptedApp> StartAsync() => PromptedApp.StartAsync(seed: vault => ProjectSealKey.Ensure(vault, "ci"));

    private static string Folder(PromptedApp app, string name)
    {
        var folder = Path.Combine(app.Home, name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>A folder holding <c>ci</c>'s sealed file, header first and then the lines given.</summary>
    private static (string Folder, byte[] Bytes) Sealed(PromptedApp app, string name, params string[] lines)
    {
        var folder = Folder(app, name);
        var key = SealKeyOf(app);
        var bytes = Encoding.UTF8.GetBytes(SealedEnvFile.Write(key.Key, key.Id, "ci", Id(app), lines));
        File.WriteAllBytes(Path.Combine(folder, EnvReferenceFile.FileName), bytes);
        return (folder, bytes);
    }

    // The prompt writes a folder under this computer's home from ~, as Windows' temporary folder is.
    private static string ShownFolder(string folder) =>
        Core.Approval.FolderAllowPrompt.ShownFolder(folder, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    private static SealKey SealKeyOf(PromptedApp app) =>
        app.Authority.Session.Read(vault => ProjectSealKey.Current(vault, ProjectRecords.Find(vault, "ci")!), null)!;

    private static string Id(PromptedApp app) => app.Authority.Session.Read(vault => ProjectRecords.Find(vault, "ci")!.Id, string.Empty);

    private static bool Allows(PromptedApp app, string folder) =>
        app.Authority.Session.Read(vault => app.Authority.Session.FoldersOf(vault)!.Allows(folder, Id(app)), false);

    private static EnvSealCheck Check(PromptedApp app, byte[] bytes) =>
        app.Authority.Session.Read(
            vault => SealedEnvFile.TryRead(bytes, out var file, out _) == SealedEnvFileRead.Read ? file!.TryVerify(vault, out _, out _) : EnvSealCheck.Broken,
            EnvSealCheck.Broken);

    /// <summary>A terminal's run of the folder's sealed file, as <c>keypaste run</c> sends it: the folder and the file's bytes, nothing else naming a set.</summary>
    private static async Task<EnvReply?> AskAsync(PromptedApp app, string folder, byte[] bytes)
    {
        await using var client = await app.ConnectAsync();
        return await client.ReleaseEnvAsync(app.Env() with { Project = Id(app), Folder = folder, SealedFile = bytes }, Token);
    }

    /// <summary>A text block as drawn, whether it holds text or runs.</summary>
    private static string Shown(Window window, string name)
    {
        var block = window.FindControl<TextBlock>(name)!;
        return block.Inlines is { Count: > 0 } inlines ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? string.Empty;
    }

    private static void AssertDiffTag(Window window, string word)
    {
        var chip = Assert.Single(window.GetVisualDescendants().OfType<TagChip>(), tag => tag.IsEffectivelyVisible && tag.Classes.Contains("diff"));
        Assert.Contains("warn", chip.Classes);
        Assert.Contains("outline", chip.Classes);
        Assert.Equal(word, chip.Content);
    }

    private static List<FileSealLineViewModel> Lines(Window window) =>
        [.. ((FileSealViewModel)window.DataContext!).Lines];

    private static List<string> Signs(Window window) => [.. Lines(window).Select(line => line.Sign)];

    // Each line as drawn: its text and, after it, a literal's value or its mask.
    private static List<string> DiffTexts(Window window) =>
        [.. window.FindControl<ItemsControl>("DiffLines")!.GetVisualDescendants().OfType<Border>().Where(line => line.Classes.Contains("diff-line"))
            .Select(line => string.Concat(line.GetVisualDescendants().OfType<TextBlock>()
                .Where(block => block.Classes.Contains("mono") && !block.Classes.Contains("sign") && block.IsVisible)
                .Select(block => block.Text ?? string.Empty)))];

    private static Button Eye(Window window) =>
        window.FindControl<ItemsControl>("DiffLines")!.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible);
}
