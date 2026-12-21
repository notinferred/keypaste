using Avalonia.Controls.ApplicationLifetimes;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.Views.Sheets;
using Xunit;
using static Keypaste.Desktop.Tests.Session.ClosingTheMainWindowTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A home release 1.0.0 left, with folders linked in projects.json, unlocked in the app: each folder of that vault holds a sealed
/// <c>.env.keypaste</c> and this computer's Yes, the migration summary shows once, and the emptied list is kept as projects.json.1.0.0.
/// The published 1.0.0 binaries making that home are exercise-desktop-upgrade.sh's, on CI; here the home is written as 1.0.0 wrote it.
/// </summary>
[Trait("Level", "UI")]
public sealed class UpgradeFromOneZeroZeroTests
{
    [Fact]
    public Task A_1_0_0_home_with_linked_folders_unlocks_into_sealed_files_and_one_summary() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var vault = Vault(fixture);

            using (var seeded = ClaimedVault.Open(vault, TempVault.Password))
            {
                ProjectVariables.Set(seeded, "myapp", "DATABASE_URL", "dev-db-upgrade");
                ProjectVariables.Set(seeded, "myapp", "staging", "DATABASE_URL", "staging-db-upgrade");
                seeded.Save();
            }

            var plain = Folder(fixture, "plain");
            var referenced = Folder(fixture, "referenced");
            File.WriteAllText(Path.Combine(referenced, EnvReferenceFile.FileName), "DB=kp://myapp/dev/DATABASE_URL\n");
            var staging = Folder(fixture, "billing");
            var legacy = Folder(fixture, "legacy");
            File.WriteAllText(Path.Combine(legacy, EnvReferenceFile.FileName), "DB=kp://legacy-old/dev/DATABASE_URL\n");

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(fixture, stays: true) };
            app.Launch(lifetime);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            var home = app.Authority!.Session.Home;
            var projects = KeypasteHome.ProjectsPath(home);
            var kept = ProjectsJsonMigration.KeptPath(home);

            try
            {
                // As 1.0.0's ProjectMappings.Save wrote it: indented, each link with its command, stage only when not dev.
                File.WriteAllText(projects, $$"""
                    {
                      "projects": [
                        {{Link(vault, "myapp", plain)}},
                        {{Link(vault, "myapp", referenced)}},
                        {{Link(vault, "myapp", staging, "\"stage\": \"staging\", ")}},
                        {{Link(vault, "myapp", legacy)}}
                      ]
                    }
                    """);

                Unlock(app, vault);
                await Until(() => lifetime.Windows.Any(window => window is MigrationSummaryWindow));

                var window = lifetime.Windows.OfType<MigrationSummaryWindow>().Single();
                var summary = Assert.IsType<MigrationSummaryViewModel>(window.DataContext);
                Assert.Equal(2, summary.Sealed.Count);
                Assert.Equal("It loaded staging. In that folder, keypaste stage staging picks it again.", Assert.Single(summary.NowDev).Helper);
                Assert.Equal("its file names project legacy-old", Assert.Single(summary.Left).End);
                Assert.True(summary.HasKeptNote);

                foreach (var folder in new[] { plain, referenced, staging })
                {
                    var lines = File.ReadAllLines(Path.Combine(folder, EnvReferenceFile.FileName));
                    Assert.StartsWith("[myapp id=", lines[0], StringComparison.Ordinal);
                    Assert.StartsWith("# keypaste-seal: 1 ", lines[^1], StringComparison.Ordinal);
                    Assert.True(app.Authority.Session.Read(open => app.Authority.Session.FoldersOf(open)!.Of(folder) is not null, false));
                }

                Assert.Equal("DB=kp://legacy-old/dev/DATABASE_URL\n", File.ReadAllText(Path.Combine(legacy, EnvReferenceFile.FileName)));
                Assert.False(File.Exists(projects));
                Assert.Contains("\"command\": \"npm start\"", File.ReadAllText(kept), StringComparison.Ordinal);

                window.Close();

                // The next unlock finds nothing to move and says nothing.
                app.Authority.Session.Lock(Keypaste.Desktop.Session.VaultLockReason.Manual);
                await Until(() => !app.Authority.Session.IsUnlocked);
                Unlock(app, vault);
                await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
                Assert.DoesNotContain(lifetime.Windows, open => open is MigrationSummaryWindow);
            }
            finally
            {
                File.Delete(projects);
                File.Delete(kept);
            }
        });

    private static string Folder(TempVault fixture, string name) =>
        PathIdentity.Canonical(Directory.CreateDirectory(Path.Combine(fixture.Home, "code", name)).FullName);

    private static string Link(string vault, string project, string directory, string stage = "") =>
        $$"""{ "vault": {{System.Text.Json.JsonSerializer.Serialize(Path.GetFullPath(vault))}}, "project": "{{project}}", "directory": {{System.Text.Json.JsonSerializer.Serialize(directory)}}, {{stage}}"command": "npm start" }""";
}
