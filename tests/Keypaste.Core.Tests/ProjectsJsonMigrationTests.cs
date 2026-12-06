using System.Text;
using System.Text.Json.Nodes;
using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Release 1.0.0's folder links move into sealed files at a vault's unlock (T-24, T-31, T-76): a folder with no file gets a header-only
/// one, a file 1.0.0 would have used for its project is given its project line and seal with its original kept beside it, anything else
/// is left and listed; every folder sealed gets this computer's Yes, autoload=false ones included; the stage, autoload and command go;
/// links of a vault not yet unlocked wait; a crash or a failed write never leaves the original aside; once none is left the file is kept
/// whole as projects.json.1.0.0; and once a vault's move finished, a projects.json appearing later is never read for it.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectsJsonMigrationTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-migration-").FullName;
    private readonly ManualClock _clock = new();
    private readonly Vault _vault;

    public ProjectsJsonMigrationTests()
    {
        _vault = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword);
        ProjectVariables.Set(_vault, "myapp", "DATABASE_URL", "dev-db-sentinel");
        ProjectVariables.Set(_vault, "myapp", "staging", "DATABASE_URL", "staging-db-sentinel");
        ProjectVariables.Set(_vault, "other", "TOKEN", "other-token-sentinel");
        _vault.Save();
    }

    private string Home => Path.Combine(_directory, "home");

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string ProjectsPath => KeypasteHome.ProjectsPath(Home);

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void A_folder_with_no_file_gets_a_header_only_sealed_file_and_its_yes_and_the_emptied_list_is_kept_as_1_0_0()
    {
        var folder = Folder("myapp");
        Links(Link(folder, "myapp", command: "npm start"));

        var result = Migrate();

        var moved = Assert.Single(result.Sealed);
        Assert.Equal(new MigratedFolder(folder, "myapp", null, false, false, false), moved);
        Assert.Empty(result.Left);
        Assert.True(result.Renamed);
        Assert.True(result.MigratedAnything);

        var verified = Verified(folder);
        Assert.Equal(ProjectRecords.Find(_vault, "myapp")!.Id, verified.ProjectId);
        Assert.Empty(verified.Document.Lines);
        Assert.True(Allows().Allows(folder, verified.ProjectId));

        Assert.False(File.Exists(ProjectsPath));
        var kept = Kept();
        Assert.Equal("npm start", (string?)kept[0]!["command"]);
        Assert.Equal("sealed", (string?)kept[0]!["migrated"]);
    }

    [Fact]
    public void A_1_0_0_file_naming_only_its_project_is_given_its_project_line_and_seal_and_its_original_is_kept_beside_it()
    {
        var folder = Folder("myapp");
        const string original = "DB=kp://myapp/staging/DATABASE_URL\nURL=kp://myapp/dev/DATABASE_URL\nPORT=8080\n";
        File.WriteAllText(EnvFile(folder), original);
        Links(Link(folder, "myapp"));

        var moved = Assert.Single(Migrate().Sealed);

        Assert.True(moved.HeaderAdded);
        Assert.True(moved.StageFreed);
        var verified = Verified(folder);
        Assert.Equal($"[myapp id={verified.ProjectId}]\nDB=kp://myapp/DATABASE_URL\nURL=kp://myapp/DATABASE_URL\nPORT=8080", verified.ShownText);
        Assert.True(Allows().Allows(folder, verified.ProjectId));
        Assert.Equal(original, File.ReadAllText(KeptEnvFile(folder)));
        Assert.Equal([EnvFile(folder), KeptEnvFile(folder)], Directory.GetFiles(folder).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_file_whose_references_named_another_stage_than_dev_is_listed_as_now_loading_dev_with_that_stage()
    {
        var folder = Folder("billing");
        File.WriteAllText(EnvFile(folder), "DB=kp://myapp/staging/DATABASE_URL\n");
        Links(Link(folder, "myapp"));

        var moved = Assert.Single(Migrate().Sealed);

        Assert.Equal("staging", moved.FormerStage);
    }

    [Fact]
    public void A_retry_after_the_yes_failed_still_lists_the_adopted_file_as_now_loading_dev_with_its_header_added()
    {
        var folder = Folder("billing");
        File.WriteAllText(EnvFile(folder), "DB=kp://myapp/staging/DATABASE_URL\n");
        Links(Link(folder, "myapp"));
        var refusing = FolderAllowances.For(Home, VaultIdentity.Of(Home, VaultPath), () => _vault, _ => new AgentSave(AgentSaveOutcome.Refused, "disk full"));

        var failed = ProjectsJsonMigration.Run(Home, new OpenVault(this) { Folders = refusing }, _clock);

        Assert.True(Assert.Single(failed.Left).TriedAgain);
        Assert.True(File.Exists(KeptEnvFile(folder)), "the first attempt should have swapped the sealed file in");

        var moved = Assert.Single(Migrate().Sealed);

        Assert.Equal(new MigratedFolder(folder, "myapp", "staging", true, true, false), moved);
    }

    [Fact]
    public void The_kept_original_survives_later_unlocks_so_a_return_to_1_0_0_renames_it_back()
    {
        var folder = Folder("myapp");
        const string original = "URL=kp://myapp/dev/DATABASE_URL\n";
        File.WriteAllText(EnvFile(folder), original);
        Links(Link(folder, "myapp"), Link(Folder("infra"), "infra", vault: Path.Combine(_directory, "work.kdbx")));
        Migrate();

        Migrate();

        Assert.Equal(original, File.ReadAllText(KeptEnvFile(folder)));
        Assert.Equal(SealedEnvFileRead.NoHeader, SealedEnvFile.TryRead(File.ReadAllBytes(KeptEnvFile(folder)), out _, out _));
    }

    [Fact]
    public void A_folder_saved_without_autoload_still_gets_its_yes_and_one_saved_on_another_stage_is_listed_as_now_loading_dev()
    {
        var quiet = Folder("quiet");
        var staging = Folder("billing");
        Links(Link(quiet, "myapp", autoload: false), Link(staging, "myapp", stage: "staging"));

        var result = Migrate();

        Assert.Equal(
            [new MigratedFolder(quiet, "myapp", null, false, false, true), new MigratedFolder(staging, "myapp", "staging", false, false, false)],
            result.Sealed);
        Assert.True(Allows().Allows(quiet, Verified(quiet).ProjectId));
        Assert.True(Allows().Allows(staging, Verified(staging).ProjectId));
    }

    [Fact]
    public void Links_of_a_vault_not_yet_unlocked_wait_in_projects_json_and_the_file_is_not_renamed()
    {
        var mine = Folder("myapp");
        var theirs = Folder("infra");
        var work = Path.Combine(_directory, "work.kdbx");
        Links(Link(mine, "myapp"), Link(theirs, "infra", vault: work));

        var result = Migrate();

        Assert.Single(result.Sealed);
        Assert.Equal(new WaitingFolder(theirs, "infra", work), Assert.Single(result.Waiting));
        Assert.False(result.Renamed);
        Assert.False(File.Exists(EnvFile(theirs)));
        var links = (JsonArray)JsonNode.Parse(File.ReadAllText(ProjectsPath))!["projects"]!;
        Assert.Equal("sealed", (string?)links[0]!["migrated"]);
        Assert.Null(links[1]!["migrated"]);
        Assert.Equal([new WaitingFolder(theirs, "infra", work)], ProjectsJsonMigration.Unmoved(Home));
    }

    [Fact]
    public void A_second_unlock_does_nothing_and_writes_nothing()
    {
        var folder = Folder("myapp");
        Links(Link(folder, "myapp"), Link(Folder("infra"), "infra", vault: Path.Combine(_directory, "work.kdbx")));
        Migrate();
        var sealedBytes = File.ReadAllBytes(EnvFile(folder));
        var list = File.ReadAllBytes(ProjectsPath);
        var allows = File.ReadAllBytes(Allows().Path);

        var again = Migrate();

        Assert.False(again.MigratedAnything);
        Assert.Equal(sealedBytes, File.ReadAllBytes(EnvFile(folder)));
        Assert.Equal(list, File.ReadAllBytes(ProjectsPath));
        Assert.Equal(allows, File.ReadAllBytes(Allows().Path));
    }

    [Fact]
    public void A_folder_already_sealed_for_its_project_is_only_allowed_and_its_file_left_unchanged()
    {
        var folder = Folder("myapp");
        var made = FolderSeal.New(_vault, "myapp");
        _vault.Save();
        File.WriteAllText(EnvFile(folder), made.Text);
        var before = File.ReadAllBytes(EnvFile(folder));
        Links(Link(folder, "myapp"));

        var moved = Assert.Single(Migrate().Sealed);

        Assert.False(moved.HeaderAdded);
        Assert.Equal(before, File.ReadAllBytes(EnvFile(folder)));
        Assert.True(Allows().Allows(folder, made.Record!.Id));
    }

    [Fact]
    public void A_missing_folder_is_listed_once_and_its_link_stays_in_the_kept_file()
    {
        var gone = Path.Combine(_directory, "code", "gone");
        Links(Link(gone, "myapp"));

        var result = Migrate();

        Assert.Equal(new LeftFolder(gone, "myapp", "its folder isn't there", TriedAgain: false), Assert.Single(result.Left));
        Assert.True(result.Renamed);
        Assert.Equal("missing", (string?)Kept()[0]!["migrated"]);
        Assert.Equal(gone, (string?)Kept()[0]!["directory"]);
    }

    [Fact]
    public void A_file_that_changed_after_it_was_read_is_never_replaced_and_is_put_back()
    {
        var folder = Folder("myapp");
        File.WriteAllText(EnvFile(folder), "URL=kp://myapp/dev/DATABASE_URL\nEDITED=yes\n");

        var replaced = MigratedEnvFiles.TryReplaceChecked(EnvFile(folder), Encoding.UTF8.GetBytes("URL=kp://myapp/dev/DATABASE_URL\n"), "[sealed]", out var changed, out _);

        Assert.False(replaced);
        Assert.True(changed);
        Assert.Equal("URL=kp://myapp/dev/DATABASE_URL\nEDITED=yes\n", File.ReadAllText(EnvFile(folder)));
        Assert.Single(Directory.GetFiles(folder));

        Assert.True(MigratedEnvFiles.TryReplaceChecked(EnvFile(folder), File.ReadAllBytes(EnvFile(folder)), "[sealed]", out changed, out var problem), problem);
        Assert.False(changed);
        Assert.Equal("[sealed]", File.ReadAllText(EnvFile(folder)));
        Assert.Equal("URL=kp://myapp/dev/DATABASE_URL\nEDITED=yes\n", File.ReadAllText(KeptEnvFile(folder)));
        Assert.Equal(2, Directory.GetFiles(folder).Length);
    }

    [Fact]
    public void An_original_a_crash_left_aside_is_put_back_and_moved_and_never_reported_sealed_while_it_sits_aside()
    {
        var folder = Folder("myapp");
        const string original = "URL=kp://myapp/dev/DATABASE_URL\n";
        var aside = EnvFile(folder) + ".0badf00d" + MigratedEnvFiles.AsideSuffix;
        File.WriteAllText(aside, original);
        File.WriteAllText(EnvFile(folder) + ".0badf00d" + MigratedEnvFiles.TemporarySuffix, "[half written");
        Links(Link(folder, "myapp"));

        var moved = Assert.Single(Migrate().Sealed);

        Assert.True(moved.HeaderAdded);
        Assert.Equal(original, File.ReadAllText(KeptEnvFile(folder)));
        Assert.Equal([EnvFile(folder), KeptEnvFile(folder)], Directory.GetFiles(folder).Order(StringComparer.Ordinal));
        Verified(folder);
    }

    [Fact]
    public void An_original_aside_beside_a_file_is_named_and_tried_again_with_nothing_changed()
    {
        var folder = Folder("myapp");
        var aside = EnvFile(folder) + ".0badf00d" + MigratedEnvFiles.AsideSuffix;
        File.WriteAllText(aside, "URL=kp://myapp/dev/DATABASE_URL\n");
        File.WriteAllText(EnvFile(folder), "OTHER=kp://myapp/dev/DATABASE_URL\n");
        Links(Link(folder, "myapp"));

        var result = Migrate();

        Assert.Empty(result.Sealed);
        var left = Assert.Single(result.Left);
        Assert.True(left.TriedAgain);
        Assert.Contains(Path.GetFileName(aside), left.Why, StringComparison.Ordinal);
        Assert.Equal("OTHER=kp://myapp/dev/DATABASE_URL\n", File.ReadAllText(EnvFile(folder)));
        Assert.True(File.Exists(aside));
        Assert.Empty(Allows().All());
        Assert.Null(Listed()[0]!["migrated"]);
    }

    [Fact]
    public void An_original_aside_under_the_sealed_file_a_crash_placed_says_to_remove_the_sealed_file_first()
    {
        var folder = Folder("myapp");
        var aside = EnvFile(folder) + ".0badf00d" + MigratedEnvFiles.AsideSuffix;
        File.WriteAllText(aside, "URL=kp://myapp/dev/DATABASE_URL\n");
        var made = FolderSeal.New(_vault, "myapp");
        _vault.Save();
        File.WriteAllText(EnvFile(folder), made.Text);
        Links(Link(folder, "myapp"));

        var left = Assert.Single(Migrate().Left);

        Assert.True(left.TriedAgain);
        Assert.Contains($"remove the sealed {EnvReferenceFile.FileName} first, then put {Path.GetFileName(aside)} back", left.Why, StringComparison.Ordinal);
        Assert.True(File.Exists(aside));
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void A_write_that_fails_leaves_the_original_in_place_and_nothing_beside_it_and_is_tried_again()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a folder without write permission needs Unix file modes");
        var folder = Folder("myapp");
        const string original = "URL=kp://myapp/dev/DATABASE_URL\n";
        File.WriteAllText(EnvFile(folder), original);
        Links(Link(folder, "myapp"));
        var mode = File.GetUnixFileMode(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        ProjectsJsonMigrationResult result;

        try
        {
            result = Migrate();
        }
        finally
        {
            File.SetUnixFileMode(folder, mode);
        }

        Assert.Empty(result.Sealed);
        Assert.True(Assert.Single(result.Left).TriedAgain);
        Assert.Equal(original, File.ReadAllText(EnvFile(folder)));
        Assert.Single(Directory.GetFiles(folder));
        Assert.Null(Listed()[0]!["migrated"]);
    }

    [Fact]
    public void A_folder_already_holding_a_kept_original_is_left_rather_than_overwritten()
    {
        var folder = Folder("myapp");
        File.WriteAllText(EnvFile(folder), "URL=kp://myapp/dev/DATABASE_URL\n");
        File.WriteAllText(KeptEnvFile(folder), "mine\n");
        Links(Link(folder, "myapp"));

        var left = Assert.Single(Migrate().Left);

        Assert.Equal($"a {ProjectsJsonMigration.KeptEnvFileName} is already there", left.Why);
        Assert.Equal("mine\n", File.ReadAllText(KeptEnvFile(folder)));
        Assert.Equal("URL=kp://myapp/dev/DATABASE_URL\n", File.ReadAllText(EnvFile(folder)));
    }

    [Fact]
    public void Another_program_saving_the_vault_meanwhile_seals_nothing_and_the_folder_is_tried_again()
    {
        var folder = Folder("myapp");
        Links(Link(folder, "myapp"));

        using (var other = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword))
        {
            ProjectVariables.Set(other, "myapp", "ADDED_ELSEWHERE", "elsewhere-sentinel");
            other.Save();
        }

        var result = Migrate();

        Assert.Empty(result.Sealed);
        Assert.Equal(new LeftFolder(folder, "myapp", "another program saved the vault meanwhile; tried again at the next unlock", TriedAgain: true), Assert.Single(result.Left));
        Assert.False(File.Exists(EnvFile(folder)));
        Assert.Null(Listed()[0]!["migrated"]);
    }

    [Fact]
    public void A_seal_key_the_vault_did_not_save_seals_nothing()
    {
        var folder = Folder("myapp");
        Links(Link(folder, "myapp"));

        // The holder answers saved without the key reaching the copy this move reads, as a merge that dropped it would.
        var result = ProjectsJsonMigration.Run(Home, new OpenVault(this) { Saves = false }, _clock);

        Assert.Empty(result.Sealed);
        Assert.Equal("its project's seal key isn't saved in the vault; tried again at the next unlock", Assert.Single(result.Left).Why);
        Assert.False(File.Exists(EnvFile(folder)));
    }

    [Fact]
    public void Once_a_vaults_move_finished_a_projects_json_appearing_later_is_never_read_for_it()
    {
        Links(Link(Folder("myapp"), "myapp"));
        Migrate();
        Assert.True(Allows().ProjectsJsonMoved);

        var planted = Folder("planted");
        Links(Link(planted, "myapp"));

        Assert.Equal(ProjectsJsonMigrationResult.None, Migrate());
        Assert.False(File.Exists(EnvFile(planted)));
        Assert.False(Allows().Allows(planted, ProjectRecords.Find(_vault, "myapp")!.Id));
        Assert.Equal([new WaitingFolder(planted, "myapp", VaultPath)], ProjectsJsonMigration.Unmoved(Home));
    }

    [Fact]
    public void A_vault_unlocked_after_the_list_was_kept_records_its_move_finished()
    {
        Links(Link(Folder("myapp"), "myapp"));
        Migrate();
        var work = Path.Combine(_directory, "work.kdbx");
        using var other = ClaimedVault.Create(work, EnvStoreTests.MasterPassword);
        var otherAllows = FolderAllowances.For(Home, VaultIdentity.Of(Home, work), () => other, edit =>
        {
            edit(other);
            other.Save();
            return AgentSave.Saved;
        });

        ProjectsJsonMigration.Run(Home, new OpenVault(this) { Vault = other, Folders = otherAllows }, _clock);

        Assert.True(otherAllows.ProjectsJsonMoved);
    }

    [Fact]
    public void A_file_that_is_a_symbolic_link_is_left_and_listed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a symbolic link needs Developer Mode on Windows");
        var folder = Folder("linked");
        File.WriteAllText(Path.Combine(folder, "real.env"), "URL=kp://myapp/DATABASE_URL\n");
        File.CreateSymbolicLink(EnvFile(folder), Path.Combine(folder, "real.env"));
        Links(Link(folder, "myapp"));

        var left = Assert.Single(Migrate().Left);

        Assert.Equal("its .env.keypaste is a symbolic link", left.Why);
        Assert.NotNull(new FileInfo(EnvFile(folder)).LinkTarget);
    }

    [Fact]
    public void No_projects_json_or_one_that_cannot_be_read_moves_nothing()
    {
        Assert.Equal(ProjectsJsonMigrationResult.None, Migrate());

        Directory.CreateDirectory(Home);
        File.WriteAllText(ProjectsPath, "{");

        Assert.Equal(ProjectsJsonMigrationResult.None, Migrate());
        Assert.True(File.Exists(ProjectsPath));
        Assert.Null(ProjectsJsonMigration.Unmoved(Home));
    }

    private ProjectsJsonMigrationResult Migrate() => ProjectsJsonMigration.Run(Home, new OpenVault(this), _clock);

    private FolderAllowances Allows() => FolderAllowances.For(Home, VaultIdentity.Of(Home, VaultPath), () => _vault, edit =>
    {
        edit(_vault);
        _vault.Save();
        return AgentSave.Saved;
    });

    private VerifiedEnvFile Verified(string folder)
    {
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(File.ReadAllBytes(EnvFile(folder)), out var file, out var problem));
        Assert.True(file!.TryVerify(_vault, out var verified, out problem) == EnvSealCheck.Verified, problem);
        return verified!;
    }

    private JsonArray Listed() => (JsonArray)JsonNode.Parse(File.ReadAllText(ProjectsPath))!["projects"]!;

    private JsonArray Kept() => (JsonArray)JsonNode.Parse(File.ReadAllText(ProjectsJsonMigration.KeptPath(Home)))!["projects"]!;

    private void Links(params JsonObject[] links)
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(ProjectsPath, new JsonObject { ["projects"] = new JsonArray(links) }.ToJsonString());
    }

    private JsonObject Link(string folder, string project, string? vault = null, string? stage = null, bool autoload = true, string? command = null)
    {
        var link = new JsonObject { ["vault"] = vault ?? VaultPath, ["project"] = project, ["directory"] = folder };

        if (command is not null)
        {
            link["command"] = command;
        }

        if (stage is not null)
        {
            link["stage"] = stage;
        }

        if (!autoload)
        {
            link["autoload"] = false;
        }

        return link;
    }

    private string Folder(string name)
    {
        var folder = Path.Combine(_directory, "code", name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static string EnvFile(string folder) => Path.Combine(folder, EnvReferenceFile.FileName);

    private static string KeptEnvFile(string folder) => Path.Combine(folder, ProjectsJsonMigration.KeptEnvFileName);

    /// <summary>The vault as the app lends it: read as it is now, saved unless another program saved it first.</summary>
    private sealed class OpenVault(ProjectsJsonMigrationTests test) : IMigratingVault
    {
        public Vault? Vault { get; init; }

        public FolderAllowances? Folders { get; init; }

        /// <summary>Whether an edit reaches the vault; false answers saved while dropping it.</summary>
        public bool Saves { get; init; } = true;

        public string Path => (Vault ?? test._vault).Path;

        public bool TryRead<T>(Func<Vault, FolderAllowances, T> read, out T value)
        {
            value = read(Vault ?? test._vault, Folders ?? test.Allows());
            return true;
        }

        public MigrationSave Save(Func<Vault, bool> edit, out string problem)
        {
            problem = string.Empty;

            if (!Saves)
            {
                return MigrationSave.Saved;
            }

            var vault = Vault ?? test._vault;

            try
            {
                if (edit(vault))
                {
                    vault.Save();
                }

                return MigrationSave.Saved;
            }
            catch (VaultChangedOnDiskException)
            {
                return MigrationSave.VaultChanged;
            }
        }
    }
}
