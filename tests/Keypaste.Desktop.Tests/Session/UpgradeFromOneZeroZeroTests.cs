using Avalonia.Controls.ApplicationLifetimes;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Views.Shell;
using Xunit;
using static Keypaste.Desktop.Tests.Session.ClosingTheMainWindowTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A home release 1.0.0 left, with folders linked in projects.json, unlocked in the app: the list, the folders
/// allowed on this computer and the folders' files stay as they were written, and no window opens.
/// The published 1.0.0 binaries making that home are exercise-desktop-upgrade.sh's, on CI; here the home is written as 1.0.0 wrote it.
/// </summary>
[Trait("Level", "UI")]
public sealed class UpgradeFromOneZeroZeroTests
{
    [Fact]
    public Task A_1_0_0_home_with_linked_folders_unlocks_with_its_lists_and_files_untouched() =>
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
            File.WriteAllText(Path.Combine(referenced, ".env.keypaste"), "DB=kp://myapp/dev/DATABASE_URL\n");
            var staging = Folder(fixture, "billing");
            var legacy = Folder(fixture, "legacy");
            File.WriteAllText(Path.Combine(legacy, ".env.keypaste"), "DB=kp://legacy-old/dev/DATABASE_URL\n");

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(fixture, stays: true) };
            app.Launch(lifetime);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            var home = app.Authority!.Session.Home;
            var projects = Path.Combine(home, "projects.json");
            var allowed = Path.Combine(home, "folders", "5f1c.json");

            try
            {
                // The folders 1.0.2 allowed on this computer, which nothing reads any more.
                Directory.CreateDirectory(Path.GetDirectoryName(allowed)!);
                File.WriteAllText(allowed, """{ "folders": [] }""");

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

                var code = Path.GetDirectoryName(plain)!;
                var before = Snapshot(code, projects, allowed);

                // Twice, since work started by the first unlock may still be running when it returns.
                for (var unlock = 0; unlock < 2; unlock++)
                {
                    Unlock(app, vault);
                    await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
                    Assert.DoesNotContain(lifetime.Windows, window => window is not MainWindow);
                    Assert.Equal(before, Snapshot(code, projects, allowed));
                    Assert.Equal([projects], Directory.EnumerateFiles(home, "projects.json*"));
                    Assert.Equal([allowed], Directory.EnumerateFiles(Path.GetDirectoryName(allowed)!));
                    app.Authority.Session.Lock(Keypaste.Desktop.Session.VaultLockReason.Manual);
                    await Until(() => !app.Authority.Session.IsUnlocked);
                }
            }
            finally
            {
                File.Delete(projects);
                Directory.Delete(Path.GetDirectoryName(allowed)!, recursive: true);
            }
        });

    private static string[] Snapshot(string code, params string[] lists) =>
        [.. Directory.EnumerateFileSystemEntries(code, "*", SearchOption.AllDirectories).Concat(lists).Order(StringComparer.Ordinal)
            .Select(path => File.Exists(path) ? $"{path} {Convert.ToHexString(File.ReadAllBytes(path))}" : path)];

    private static string Folder(TempVault fixture, string name) =>
        PathIdentity.Canonical(Directory.CreateDirectory(Path.Combine(fixture.Home, "code", name)).FullName);

    private static string Link(string vault, string project, string directory, string stage = "") =>
        $$"""{ "vault": {{System.Text.Json.JsonSerializer.Serialize(Path.GetFullPath(vault))}}, "project": "{{project}}", "directory": {{System.Text.Json.JsonSerializer.Serialize(directory)}}, {{stage}}"command": "npm start" }""";
}
