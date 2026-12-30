using Keypaste.Core.Removal;
using Xunit;

namespace Keypaste.Core.Tests.Removal;

/// <summary>
/// What a removal takes from keypaste's home: only the names keypaste writes there, never a vault, its backups, a key file, a link or
/// anything else, whether the home is keypaste's own folder or one the person named that holds their files too.
/// </summary>
/// <remarks>The mutation each must fail: a folder taken whole, a name matched in part, a link followed or taken, or a home that is itself a link read.</remarks>
[Trait("Level", "Integration")]
public sealed class HomeContentsTests : IDisposable
{
    private const string _vault = "0123456789abcdef";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-home-contents-").FullName;

    private string Home => Path.Combine(_directory, ".keypaste");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Everything_keypaste_writes_goes_the_settings_rules_and_log_to_the_Trash_and_the_rest_deleted()
    {
        string[] settings =
        [
            "policy.toml", "agents.toml", "agents.id", "app.toml", "open-at-login", "recent.toml", "recommendations.json", "dismissed-env-changes.txt", "projects-in-view.txt", "browser-hosts.toml",
            "browsers.json", "never-save.json", "agent-connections.json", "projects.json", "projects.json.1.0.0", $"agents/{_vault}.toml", $"agents/{_vault}.toml.lock", $"agents/{_vault}.toml.next", $"agents/old/{_vault}-20261225T093000123.toml", $"folders/{_vault}.json", $"env-files/{_vault}.json", $"save-counts/{_vault}",
        ];
        string[] passing =
        [
            "account.json", "account-pending.json", "audit.jsonl.lock", "agents.id.lock", "browser-hosts.toml.lock", "never-save.json.lock", "browsers.json.lock", "agent-connections.json.lock", $"env-files/.{_vault}.json.{_vault}.tmp", "sessions/app.lock", $"sessions/{_vault}.lock",
            $"sessions/{_vault}.owner", $"sessions/app-start-{_vault}", "crash-reports/running", $"crash-reports/{new string('a', 64)}.json",
            $"site-icons/{_vault}", $"site-icons/.{_vault}.{_vault}.tmp",
            "updates/1.2.3/keypaste-app-1.2.3-osx-arm64.dmg", $".app.toml.{_vault}.tmp", $"agents/.{_vault}.toml.{_vault}.tmp",
        ];
        Write(Home, ["audit.jsonl", .. settings, .. passing, "uninstalled"]);
        Directory.CreateDirectory(Path.Combine(Home, "updates", "1.2.3", "work"));

        var contents = HomeContents.Read(Home);

        Assert.Empty(contents.Others);
        Assert.Null(contents.StaysBecause);
        Assert.True(contents.IsOwnFolder);
        Assert.True(contents.HasSettings && contents.HasLog);
        Assert.Equal(["audit.jsonl"], Paths(contents, HomeEntryKind.Log));
        Assert.Subset(Paths(contents, HomeEntryKind.Settings), new HashSet<string>(settings));
        Assert.Subset(Paths(contents, HomeEntryKind.Delete), new HashSet<string>(passing));
        Assert.Equal(["agents", "agents/old", "crash-reports", "env-files", "folders", "save-counts", "sessions", "site-icons", "updates", "updates/1.2.3", "updates/1.2.3/work"], Paths(contents, HomeEntryKind.Folder).Order(StringComparer.Ordinal));

        var folders = contents.Entries.Where(entry => entry.Kind == HomeEntryKind.Folder).Select(entry => entry.Path).ToList();
        Assert.True(folders.IndexOf("updates/1.2.3/work") < folders.IndexOf("updates/1.2.3") && folders.IndexOf("updates/1.2.3") < folders.IndexOf("updates"), "a folder is removed before what it holds");
    }

    [Fact]
    public void A_vault_its_backups_a_key_file_and_every_other_file_inside_the_home_stay_and_are_named()
    {
        string[] theirs =
        [
            "Personal.kdbx", "Personal.kdbx.backups/2026-01-01.kdbx", "Personal.keyx", "notes.txt", "agents/Work.kdbx", "agents/note.toml", "agents/old/note.toml", "sessions/keep.lock",
            "updates/letter.txt", "updates/1.2.3/photo.png", "updates/1.2.3/work/thesis.docx", "updates/1.2.3/keypaste-app-notes.docx", "updates/holiday/keypaste-app-1.2.3-osx-arm64.dmg", "audit.jsonl.old", "app.toml.bak", $"agents/{_vault}.toml.copy", ".notes.txt.0123456789abcdef.tmp",
        ];
        Write(Home, [.. theirs, "app.toml"]);

        var contents = HomeContents.Read(Home);

        Assert.Equal(
            [
                ".notes.txt.0123456789abcdef.tmp", "Personal.kdbx", "Personal.kdbx.backups", "Personal.keyx", $"agents/{_vault}.toml.copy", "agents/Work.kdbx", "agents/note.toml", "agents/old/note.toml",
                "app.toml.bak", "audit.jsonl.old", "notes.txt", "sessions/keep.lock", "updates/1.2.3/keypaste-app-notes.docx", "updates/1.2.3/photo.png",
                "updates/1.2.3/work/thesis.docx", "updates/holiday", "updates/letter.txt",
            ],
            contents.Others);
        Assert.DoesNotContain(contents.Entries, entry => entry.Kind != HomeEntryKind.Folder && theirs.Contains(entry.Path));
    }

    [Fact]
    public void In_a_folder_the_person_named_only_the_names_keypaste_still_writes_are_its_own()
    {
        var documents = Path.Combine(_directory, "Documents");
        Write(documents, ["projects.json", ".DS_Store", "open-at-login", "app.toml", "Taxes/2025.pdf", "updates/1.2.3/report.docx"]);

        var contents = HomeContents.Read(documents);

        Assert.False(contents.IsOwnFolder);
        Assert.Equal([".DS_Store", "Taxes", "open-at-login", "projects.json", "updates/1.2.3/report.docx"], contents.Others);
    }

    /// <summary>A disk that ignores case finds the person's <c>Account.json</c> under keypaste's name for it, so a name in another case is theirs.</summary>
    [Fact]
    public void A_known_name_in_another_case_is_the_persons()
    {
        string[] theirs = ["Account.json", "App.toml", "Audit.jsonl", "Sessions/app.lock", "agents/ABCDEF0123456789.toml", "Updates/1.2.3/keypaste-app-1.2.3-osx-arm64.dmg"];
        Write(Home, theirs);

        var contents = HomeContents.Read(Home);

        Assert.Equal(["Account.json", "App.toml", "Audit.jsonl", "Sessions", "Updates", "agents/ABCDEF0123456789.toml"], contents.Others);
        Assert.DoesNotContain(contents.Entries, entry => theirs.Contains(entry.Path, StringComparer.OrdinalIgnoreCase));
        Assert.Equal((false, false), (contents.HasSettings, contents.HasLog));
    }

    [Fact]
    public void A_file_in_another_case_inside_one_of_keypastes_folders_is_the_persons()
    {
        Write(Home, ["sessions/App.lock"]);

        var contents = HomeContents.Read(Home);

        Assert.Equal(["sessions/App.lock"], contents.Others);
        Assert.DoesNotContain(contents.Entries, entry => string.Equals(entry.Path, "sessions/app.lock", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void On_a_disk_that_tells_case_apart_keypastes_own_file_still_goes_beside_the_persons()
    {
        Write(Home, ["app.toml", "App.toml"]);
        Assert.SkipWhen(Directory.GetFiles(Home).Length == 1, "this disk ignores case");

        var contents = HomeContents.Read(Home);

        Assert.Equal(["App.toml"], contents.Others);
        Assert.Contains("app.toml", Paths(contents, HomeEntryKind.Settings));
    }

    /// <summary>The sign-in is deleted for good, so in a folder the person named it must read as keypaste's; in keypaste's own a damaged one goes too.</summary>
    [Fact]
    public void Another_programs_account_file_stays_in_a_folder_the_person_named_and_keypastes_goes()
    {
        var documents = Path.Combine(_directory, "Documents");
        Write(documents, ["account.json", "account-pending.json"]);
        Write(Home, ["account.json", "account-pending.json"]);

        Assert.Equal(["account-pending.json", "account.json"], HomeContents.Read(documents).Others);
        Assert.DoesNotContain(HomeContents.Read(documents).Entries, entry => entry.Path is "account.json" or "account-pending.json");
        Assert.Empty(HomeContents.Read(Home).Others);
        Assert.Subset(Paths(HomeContents.Read(Home), HomeEntryKind.Delete), new HashSet<string>(["account.json", "account-pending.json"]));

        File.Delete(Path.Combine(documents, "account.json"));
        TestAccount.SignIn(documents);

        Assert.Equal(["account-pending.json"], HomeContents.Read(documents).Others);
        Assert.Contains("account.json", Paths(HomeContents.Read(documents), HomeEntryKind.Delete));
    }

    /// <summary>A removal cut short, or Put Back, leaves the folder the Trash shows in the home; what keypaste moved there goes again and nothing else does.</summary>
    [Fact]
    public void What_an_earlier_removal_gathered_is_still_keypastes()
    {
        const string earlier = "keypaste settings and activity log";
        Write(Home, [$"{earlier}/audit.jsonl", $"{earlier}/app.toml", $"{earlier}/agents/{_vault}.toml", $"{earlier}/diary.txt", $"{earlier}/agents/Work.kdbx", "keypaste settings of mine/app.toml"]);

        var contents = HomeContents.Read(Home);

        Assert.Equal((true, true), (contents.HasSettings, contents.HasLog));
        Assert.Contains($"{earlier}/audit.jsonl", Paths(contents, HomeEntryKind.Log));
        Assert.Subset(Paths(contents, HomeEntryKind.Settings), new HashSet<string>([$"{earlier}/app.toml", $"{earlier}/agents/{_vault}.toml"]));
        Assert.Equal([$"{earlier}/agents/Work.kdbx", $"{earlier}/diary.txt", "keypaste settings of mine"], contents.Others);
    }

    [Fact]
    public void A_link_is_never_taken_or_followed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a link needs a right most Windows accounts lack");
        var elsewhere = Path.Combine(_directory, "elsewhere");
        Write(elsewhere, [$"{_vault}.toml", "log"]);
        Directory.CreateDirectory(Home);
        Directory.CreateSymbolicLink(Path.Combine(Home, "agents"), elsewhere);
        File.CreateSymbolicLink(Path.Combine(Home, "policy.toml"), Path.Combine(elsewhere, "log"));

        var contents = HomeContents.Read(Home);

        Assert.Equal(["agents", "policy.toml"], contents.Others);
        Assert.DoesNotContain(contents.Entries, entry => entry.Path.StartsWith("agents/", StringComparison.Ordinal) || entry.Path == "agents");
    }

    [Fact]
    public void A_home_that_is_a_link_stays_whole()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a link needs a right most Windows accounts lack");
        var elsewhere = Path.Combine(_directory, "Dropbox");
        Write(elsewhere, ["app.toml"]);
        Directory.CreateSymbolicLink(Home, elsewhere);

        var contents = HomeContents.Read(Home);

        Assert.Equal("it is a link to another folder", contents.StaysBecause);
        Assert.Empty(contents.Entries);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void What_the_person_keeps_is_left_out_and_the_sign_in_and_temporary_files_go_all_the_same(bool settings, bool log)
    {
        Write(Home, ["audit.jsonl", "app.toml", $"agents/{_vault}.toml", "account.json", "sessions/app.lock", "mine.txt"]);
        var read = HomeContents.Read(Home);

        var contents = read.Keeping(settings, log);

        Assert.Equal((!settings, !log), (Paths(contents, HomeEntryKind.Settings).IsSupersetOf(["app.toml", $"agents/{_vault}.toml"]), Paths(contents, HomeEntryKind.Log).Contains("audit.jsonl")));
        Assert.Equal((settings, log), (Paths(contents, HomeEntryKind.Settings).Count == 0, Paths(contents, HomeEntryKind.Log).Count == 0));
        Assert.Equal(Paths(read, HomeEntryKind.Delete), Paths(contents, HomeEntryKind.Delete));
        Assert.Equal(Paths(read, HomeEntryKind.Folder), Paths(contents, HomeEntryKind.Folder));
        Assert.Equal(["mine.txt"], contents.Others);
        Assert.True(contents.HasSettings && contents.HasLog, "what is there is no longer said once it is kept");
    }

    [Fact]
    public void A_home_with_neither_settings_nor_a_log_says_so_and_still_takes_one_written_later()
    {
        Write(Home, ["account.json"]);

        var contents = HomeContents.Read(Home);

        Assert.Equal((false, false), (contents.HasSettings, contents.HasLog));
        Assert.Contains("audit.jsonl", Paths(contents, HomeEntryKind.Log));
    }

    private static HashSet<string> Paths(HomeContents contents, HomeEntryKind kind) => [.. contents.Entries.Where(entry => entry.Kind == kind).Select(entry => entry.Path)];

    private static void Write(string home, IEnumerable<string> files)
    {
        foreach (var file in files)
        {
            var path = Path.Combine(home, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file);
        }
    }
}
