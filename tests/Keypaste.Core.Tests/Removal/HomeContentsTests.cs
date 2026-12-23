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
        string[] lasting =
        [
            "audit.jsonl", "policy.toml", "agents.toml", "agents.id", "app.toml", "recent.toml", "recommendations.json", "browser-hosts.toml",
            "browsers.json", "projects.json", "projects.json.1.0.0", $"agents/{_vault}.toml", $"folders/{_vault}.json", $"save-counts/{_vault}",
        ];
        string[] passing =
        [
            "account.json", "account-pending.json", "audit.jsonl.lock", "browser-hosts.toml.lock", "sessions/app.lock", $"sessions/{_vault}.lock",
            $"sessions/{_vault}.owner", $"sessions/app-start-{_vault}", "crash-reports/running", $"crash-reports/{new string('a', 64)}.json",
            "updates/1.2.3/keypaste-app-1.2.3-osx-arm64.dmg", $".app.toml.{_vault}.tmp", $"agents/.{_vault}.toml.{_vault}.tmp",
        ];
        Write(Home, [.. lasting, .. passing, "uninstalled"]);
        Directory.CreateDirectory(Path.Combine(Home, "updates", "1.2.3", "work"));

        var contents = HomeContents.Read(Home);

        Assert.Empty(contents.Others);
        Assert.Null(contents.StaysBecause);
        Assert.True(contents.IsOwnFolder);
        Assert.Subset(Paths(contents, HomeEntryKind.Trash), new HashSet<string>(lasting));
        Assert.Subset(Paths(contents, HomeEntryKind.Delete), new HashSet<string>(passing));
        Assert.Equal(["agents", "crash-reports", "folders", "save-counts", "sessions", "updates", "updates/1.2.3", "updates/1.2.3/work"], Paths(contents, HomeEntryKind.Folder).Order(StringComparer.Ordinal));

        var folders = contents.Entries.Where(entry => entry.Kind == HomeEntryKind.Folder).Select(entry => entry.Path).ToList();
        Assert.True(folders.IndexOf("updates/1.2.3/work") < folders.IndexOf("updates/1.2.3") && folders.IndexOf("updates/1.2.3") < folders.IndexOf("updates"), "a folder is removed before what it holds");
    }

    [Fact]
    public void A_vault_its_backups_a_key_file_and_every_other_file_inside_the_home_stay_and_are_named()
    {
        string[] theirs =
        [
            "Personal.kdbx", "Personal.kdbx.backups/2026-01-01.kdbx", "Personal.keyx", "notes.txt", "agents/Work.kdbx", "agents/note.toml", "sessions/keep.lock",
            "updates/letter.txt", "updates/1.2.3/photo.png", "audit.jsonl.old", "app.toml.bak", $"agents/{_vault}.toml.copy", ".notes.txt.0123456789abcdef.tmp",
        ];
        Write(Home, [.. theirs, "app.toml"]);

        var contents = HomeContents.Read(Home);

        Assert.Equal(
            [
                ".notes.txt.0123456789abcdef.tmp", "Personal.kdbx", "Personal.kdbx.backups", "Personal.keyx", $"agents/{_vault}.toml.copy", "agents/Work.kdbx", "agents/note.toml",
                "app.toml.bak", "audit.jsonl.old", "notes.txt", "sessions/keep.lock", "updates/1.2.3", "updates/letter.txt",
            ],
            contents.Others);
        Assert.DoesNotContain(contents.Entries, entry => entry.Kind != HomeEntryKind.Folder && theirs.Contains(entry.Path));
    }

    [Fact]
    public void In_a_folder_the_person_named_only_the_names_keypaste_still_writes_are_its_own()
    {
        var documents = Path.Combine(_directory, "Documents");
        Write(documents, ["projects.json", ".DS_Store", "app.toml", "Taxes/2025.pdf", "updates/1.2.3/report.docx"]);

        var contents = HomeContents.Read(documents);

        Assert.False(contents.IsOwnFolder);
        Assert.Equal([".DS_Store", "Taxes", "projects.json", "updates/1.2.3"], contents.Others);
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
