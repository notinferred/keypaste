using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Projects;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;
using static Keypaste.Desktop.Tests.Session.JourneyDriver;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Through the app as launch composes it, a person's <c>.env</c> is imported and kept, follows a key they change and the environment they switch
/// to, and is still right, and still followed, after a lock and an unlock. At each step the file holds its environment's values alone, that of a
/// key marked "not secret" and those left hidden alike, and the vault holds the same.
/// </summary>
[Trait("Level", "UI")]
public sealed class ProjectEnvFileJourneyTests
{
    private const string _imported = "imported-dev-e7";
    private const string _changed = "changed-dev-e7";
    private const string _prod = "prod-e7";
    private const string _afterUnlock = "changed-prod-e7";

    [Fact]
    public Task An_imported_env_follows_a_change_a_switch_and_the_next_unlock() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        var vault = Path.Combine(fixture.Home, "shop.kdbx");

        using (var created = ClaimedVault.Create(vault, TempVault.Password))
        {
            ProjectVariables.Set(created, "shop", "OLD_KEY", "kept-e7");
            ProjectVariables.Set(created, "shop", "prod", "API_KEY", _prod);
            ProjectVariables.Set(created, "shop", "prod", "PORT", "9443");
            created.Save();
        }

        var folder = Directory.CreateDirectory(Path.Combine(fixture.Home, "shop")).FullName;
        var env = Path.Combine(folder, ".env");
        File.WriteAllText(env, $"# mine\nAPI_KEY={_imported}\nPORT=8080\n");

        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        Attach(lifetime);
        var preferences = new DesktopPreferences(fixture.Home);
        preferences.Update(settings => settings with { StayInTray = true, CloseAsked = true });
        using var app = new App
        {
            KeyDerivation = CheapKeyDerivation.Policy,
            Preferences = preferences,
            Pickers = _ => new FakeVaultFilePicker { DotEnvPath = env },
        };
        app.Launch(lifetime);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
        var main = lifetime.MainWindow!;
        main.Width = 1280;
        main.Height = 800;
        main.Show();
        var root = main.FindControl<ContentControl>("Root")!;

        var project = await OpenAsync();

        Press(main, Named<Button>(main, "ImportEnv"));
        await Until(() => project.IsImporting, () => "no import check");
        Press(main, Named<Button>(main, "ConfirmImport"));
        await Until(() => project.Files.Rows is [{ IsUpToDate: true, Environment: "dev" }], () => "the file is not kept");
        Assert.Equal(_imported, InVault("dev"));
        AssertFile("dev", $"# mine\nAPI_KEY={_imported}\nPORT=8080\n", "OLD_KEY=kept-e7\n");

        await project.Table.SetNotSecretAsync(project.Table.Find("PORT")!, notSecret: true);
        await Until(() => project.Files.Rows is [{ IsUpToDate: true, Environment: "dev" }], () => "the file is not kept once a key is marked");
        AssertFile("dev", $"# mine\nAPI_KEY={_imported}\nPORT=8080\n", "OLD_KEY=kept-e7\n");
        AssertShown("dev", "8080");

        await ChangeAsync("dev", _changed);
        AssertFile("dev", $"# mine\nAPI_KEY={_changed}\nPORT=8080\n", "OLD_KEY=kept-e7\n");

        Press(main, Named<ToggleButton>(main, "HereTab"));
        project.Files.Rows[0].Choices.Single(choice => choice.Name == "prod").Choose.Execute(null);
        await Until(() => project.Files.Rows is [{ IsUpToDate: true, Environment: "prod" }], () => "the file does not hold prod");
        AssertFile("prod", $"API_KEY={_prod}\n", "PORT=9443\n");
        Assert.Equal((_changed, _prod), (InVault("dev"), InVault("prod")));
        var held = File.ReadAllText(env);

        Chord(main, PhysicalKey.L);
        await Until(() => root.Content is UnlockView);
        Assert.Equal(held, File.ReadAllText(env));

        project = await OpenAsync();
        await Until(() => project.Files.Rows is [{ IsUpToDate: true, Environment: "prod" }], () => "the file is not kept after the unlock");
        Assert.Equal(held, File.ReadAllText(env));
        AssertShown("prod", "9443");
        Assert.Equal((_changed, _prod), (InVault("dev"), InVault("prod")));

        await ChangeAsync("prod", _afterUnlock);
        AssertFile("prod", $"API_KEY={_afterUnlock}\n", "PORT=9443\n");
        Assert.Equal((_changed, _afterUnlock), (InVault("dev"), InVault("prod")));

        Chord(main, PhysicalKey.L);
        await Until(() => root.Content is UnlockView);
        main.Close();

        async Task<EnvProjectViewModel> OpenAsync()
        {
            var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(root.Content).DataContext);
            Assert.True(unlock.Offer(vault, null));
            WindowInput.Drain();
            WindowInput.Click(main, Named<MaskedInput>(main, "Password"));
            WindowInput.Type(main, TempVault.Password);
            Key(main, PhysicalKey.Enter, RawInputModifiers.None);
            await Until(() => root.Content is ShellView);
            PressRow(main, "Nav", row => row is ProjectRow { Name: "shop" });
            var shell = Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(root.Content).DataContext);
            return Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject!;
        }

        // Typed in the key's cell and saved, as the page's one Save does.
        async Task ChangeAsync(string environment, string value)
        {
            Press(main, Named<ToggleButton>(main, "ValuesTab"));
            WindowInput.Tap(main, main.GetVisualDescendants().OfType<TableCellView>().Single(view => view.Cell is { } cell && cell.Row.Name == "API_KEY" && cell.Environment == environment));
            WindowInput.Type(main, value);
            Key(main, PhysicalKey.Enter, RawInputModifiers.None);
            Assert.Equal(1, project.Table.ChangeCount);
            Assert.DoesNotContain(value, File.ReadAllText(env), StringComparison.Ordinal);
            Press(main, Named<Button>(main, "SaveChanges"));
            await Until(() => !project.Table.HasChanges && EnvIfReadable()?.Contains(value, StringComparison.Ordinal) == true, () => "the file did not follow the change");
        }

        // On Windows the file is missing or in use for a moment as keypaste replaces it, and a read that didn't share it would stop the replacement.
        string? EnvIfReadable()
        {
            try
            {
                using var reader = new StreamReader(new FileStream(env, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                return reader.ReadToEnd();
            }
            catch (IOException)
            {
                return null;
            }
        }

        void AssertFile(string environment, params string[] lines)
        {
            var text = File.ReadAllText(env);
            Assert.All(lines, line => Assert.Contains(line, text, StringComparison.Ordinal));
            string[] others = environment == "dev" ? [_prod, _afterUnlock, "9443"] : [_imported, _changed, "8080", "kept-e7"];
            Assert.All(others, other => Assert.DoesNotContain(other, text, StringComparison.Ordinal));
        }

        // The marked key's value shows on the page and the others stay hidden.
        void AssertShown(string environment, string port)
        {
            Assert.Equal((false, port), (project.Table.Find("PORT")![environment].IsHidden, project.Table.Find("PORT")![environment].Plain));
            Assert.Equal((true, null), (project.Table.Find("API_KEY")![environment].IsHidden, project.Table.Find("API_KEY")![environment].Plain));
        }

        // Read from the saved file by a second open, as another program would.
        string? InVault(string environment)
        {
            using var saved = ClaimedVault.Open(vault, TempVault.Password);
            return Keypaste.Core.Projects.ProjectTable.ReadValue(saved, "shop", "API_KEY", environment);
        }
    });
}
