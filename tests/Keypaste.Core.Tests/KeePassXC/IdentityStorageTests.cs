using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>
/// What KeePassXC 2.7 does to the hidden data a project's identity could live in: the database's own custom data (Meta), the root
/// group's, an item's, and a record entry in keypaste's reserved group, through its saves, its merges, its revisions and a field renamed
/// through its XML import. The keys are this class's own, written through KeePassLib (<see cref="HiddenData"/>); keypaste keeps each
/// project's record as an entry (<see cref="Projects.ProjectRecords"/>), which <see cref="ProjectRecordsMergeTests"/> checks.
/// </summary>
/// <remarks>
/// KeePassXC dates a custom data set by one <c>_LAST_MODIFIED</c> item, which it sets to the time it loads the file, whatever the file
/// held, and its merge takes the source's whole set, deleting the target's other keys, only when that stamp is a later second than the
/// target's. Which side's database custom data a merge keeps therefore depends on when each file was opened:
/// <see cref="KeePassXCs_merge_from_a_vault_it_opens_a_second_later_deletes_the_targets_projects_for_the_sources"/> forces the later
/// second, and <see cref="KeePassXCs_merge_keeps_one_sides_database_custom_data_whole_and_never_both_sides_projects"/> asserts what holds
/// either way.
/// </remarks>
[Trait("Level", "Process")]
public sealed class IdentityStorageTests
{
    private const string _ids = "keypaste.test-ids";
    private const string _onlyMine = "keypaste.test-only-mine";
    private const string _layout = "keypaste.fields";
    private const string _keePassXcStamp = "_LAST_MODIFIED";
    private const string _projectOne = "keypaste.project.11111111";
    private const string _projectTwo = "keypaste.project.22222222";
    private const string _shared = "keypaste.project.33333333";
    private const string _recordsGroup = ReservedGroups.Root + "/test-projects";

    private static readonly EntryName _api = new("env/demo", "API");
    private static readonly EntryName _other = new("env/demo", "OTHER");

    // What keypaste stamps the vaults' items from here; it never moves, so sharing it between tests changes nothing.
    private static readonly ManualClock _clock = new();

    [Fact]
    public void KeePassXCs_saves_keep_the_database_root_and_item_custom_data_keypaste_reads_back()
    {
        using var file = Seeded();
        var record = Record(file, "11111111", "STRIPE_KEY");
        HiddenData.WriteDatabase(file.Path_, _projectOne, record);
        HiddenData.WriteRoot(file.Path_, _projectOne, record);
        HiddenData.WriteEntry(file.Path_, _api, _ids, "v-api");

        // Each edit makes KeePassXC write the whole file again from what it read.
        KeePassXcCli.Run("edit", file.Path_, "-u", "kpxc-api", "env/demo/API");
        KeePassXcCli.Run("edit", file.Path_, "-u", "kpxc-other", "env/demo/OTHER");

        Assert.Equal(record, HiddenData.ReadDatabase(file.Path_, _projectOne));
        Assert.Equal(record, HiddenData.ReadRoot(file.Path_, _projectOne));
        Assert.Equal("v-api", HiddenData.ReadEntry(file.Path_, _api, _ids));

        using (var vault = file.Open(_clock))
        {
            Assert.Equal("kpxc-api", vault.Find(_api)!.Username);
        }

        // A key keypaste never wrote is now in both sets, which a reader of keypaste's keys has to pass over.
        Assert.NotNull(HiddenData.ReadDatabase(file.Path_, _keePassXcStamp));
        Assert.NotNull(HiddenData.ReadRoot(file.Path_, _keePassXcStamp));

        file.AssertKdbx4();
    }

    [Fact]
    public void KeePassXC_replaces_a_stamp_keypaste_puts_on_the_database_custom_data_with_its_own()
    {
        const string farFuture = "Sat Jan 1 00:00:00 2033 GMT";
        using var file = Seeded();
        HiddenData.WriteDatabase(file.Path_, _projectOne, "one");
        HiddenData.WriteDatabase(file.Path_, _keePassXcStamp, farFuture);

        KeePassXcCli.Run("edit", file.Path_, "-u", "kpxc-other", "env/demo/OTHER");

        var stamp = HiddenData.ReadDatabase(file.Path_, _keePassXcStamp);
        Assert.True(stamp is not null && stamp != farFuture, $"KeePassXC kept keypaste's stamp '{farFuture}' as '{stamp}', so keypaste could order its merges");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeePassXCs_merge_keeps_one_sides_database_custom_data_whole_and_never_both_sides_projects(bool intoMine)
    {
        using var file = Seeded();
        var theirs = Diverge(
            file,
            mine: path =>
            {
                HiddenData.WriteDatabase(path, _projectOne, "mine-one");
                HiddenData.WriteDatabase(path, _shared, "mine");
            },
            them: path =>
            {
                HiddenData.WriteDatabase(path, _projectTwo, "theirs-two");
                HiddenData.WriteDatabase(path, _shared, "theirs");
            });
        var (target, source) = intoMine ? (file.Path_, theirs) : (theirs, file.Path_);
        var targetBefore = DatabaseProjects(target);
        var sourceBefore = DatabaseProjects(source);

        Merge(target, source);

        var merged = DatabaseProjects(target);
        Assert.True(
            Same(merged, targetBefore) || Same(merged, sourceBefore),
            $"the merged projects {Show(merged)} are neither the target's {Show(targetBefore)} nor the source's {Show(sourceBefore)}");
        Assert.False(
            merged.ContainsKey(_projectOne) && merged.ContainsKey(_projectTwo),
            $"KeePassXC kept both sides' projects {Show(merged)}; this class's remarks say it cannot");
    }

    [Fact]
    public void KeePassXCs_merge_from_a_vault_it_opens_a_second_later_deletes_the_targets_projects_for_the_sources()
    {
        using var file = Seeded();
        HiddenData.WriteDatabase(file.Path_, _projectOne, "mine-one");
        HiddenData.WriteDatabase(file.Path_, _shared, "mine");

        var source = Path.Combine(file.Directory_, "source.kdbx");
        var (exit, _, error) = KeePassXcCli.Try($"{KeePassXcCli.Password}\n{KeePassXcCli.Password}", ["db-create", "-q", "-p", source]);
        Assert.True(exit == 0, $"keepassxc-cli db-create exited {exit}: {error}");
        HiddenData.WriteDatabase(source, _projectTwo, "theirs-two");
        HiddenData.WriteDatabase(source, _shared, "theirs");

        MergeOpeningTheSourceASecondLater(file.Path_, source);

        var merged = DatabaseProjects(file.Path_);
        Assert.True(
            Same(merged, new() { [_projectTwo] = "theirs-two", [_shared] = "theirs" }),
            $"expected the source's projects alone, the target's {_projectOne} deleted, and found {Show(merged)}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeePassXCs_merge_keeps_the_targets_root_group_custom_data_even_when_the_sources_root_group_is_newer(bool intoMine)
    {
        using var file = Seeded();
        var theirs = Diverge(
            file,
            mine: path =>
            {
                HiddenData.WriteRoot(path, _projectOne, "mine-one");
                HiddenData.WriteRoot(path, _shared, "mine");
            },
            them: path =>
            {
                HiddenData.WriteRoot(path, _projectTwo, "theirs-two");
                HiddenData.WriteRoot(path, _shared, "theirs");
            });
        var (target, source) = intoMine ? (file.Path_, theirs) : (theirs, file.Path_);

        Merge(target, source);

        Assert.Equal(intoMine ? "mine" : "theirs", HiddenData.ReadRoot(target, _shared));
        Assert.Equal(intoMine ? "mine-one" : null, HiddenData.ReadRoot(target, _projectOne));
        Assert.Equal(intoMine ? null : "theirs-two", HiddenData.ReadRoot(target, _projectTwo));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeePassXCs_merge_keeps_the_newer_items_custom_data_whole_and_drops_a_key_only_the_older_copy_held(bool intoMine)
    {
        using var file = Seeded();
        var theirs = Diverge(
            file,
            mine: path =>
            {
                HiddenData.WriteEntry(path, _api, _ids, "mine");
                HiddenData.WriteEntry(path, _other, _onlyMine, "mine");
            },
            them: path => HiddenData.WriteEntry(path, _api, _ids, "theirs"));
        var (target, source) = intoMine ? (file.Path_, theirs) : (theirs, file.Path_);

        Merge(target, source);

        Assert.Equal("theirs", HiddenData.ReadEntry(target, _api, _ids));
        Assert.Null(HiddenData.ReadEntry(target, _other, _onlyMine));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeePassXCs_merge_keeps_each_sides_project_record_entry_and_the_newer_of_one_both_changed(bool intoMine)
    {
        using var file = Seeded();
        var theirs = Diverge(
            file,
            mine: path => Change(path, vault =>
            {
                Assert.True(vault.WriteRecord(new EntryName(_recordsGroup, "one"), RecordId, "project", "mine-one"));
                Assert.True(vault.WriteRecord(new EntryName(_recordsGroup, "shared"), RecordId, "project", "mine"));
            }),
            them: path => Change(path, vault =>
            {
                Assert.True(vault.WriteRecord(new EntryName(_recordsGroup, "two"), RecordId, "project", "theirs-two"));
                Assert.True(vault.WriteRecord(new EntryName(_recordsGroup, "shared"), RecordId, "project", "theirs"));
            }));
        var (target, source) = intoMine ? (file.Path_, theirs) : (theirs, file.Path_);

        Merge(target, source);

        using var merged = ClaimedVault.Open(target, KeePassXcCli.Password, _clock);
        var records = merged.ReadRecords(_recordsGroup, "project").ToDictionary(record => record.Title, record => record.Value);
        Assert.Equal(new Dictionary<string, string?> { ["one"] = "mine-one", ["shared"] = "theirs", ["two"] = "theirs-two" }, records);
    }

    /// <summary>KeePassXC 2.7.12 on macOS copies no custom data into the revisions it makes, while other builds copy it, as FieldsTests found.</summary>
    [Fact]
    public void Item_custom_data_is_in_keypastes_revisions_and_in_KeePassXCs_only_on_builds_that_copy_it()
    {
        using var file = Seeded();
        HiddenData.WriteEntry(file.Path_, _api, _ids, "v1");
        HiddenData.WriteEntry(file.Path_, _api, _ids, "v2");

        KeePassXcCli.Run("edit", file.Path_, "-u", "kpxc-api", "env/demo/API");

        // Oldest first: the item before keypaste wrote anything, then keypaste's revision holding v1, then KeePassXC's of v2.
        var revisions = KeePassXcCli.Export(file.Path_).Descendants("History")
            .Single(history => KeePassXcVault.StringValue(history.Parent!, "Title") == _api.Title).Elements("Entry").ToList();
        Assert.True(revisions.Count == 3, $"expected 3 revisions, found {revisions.Count}");
        Assert.Null(CustomData(revisions[0], _ids));
        Assert.Equal("v1", CustomData(revisions[1], _ids));
        var keePassXcs = CustomData(revisions[2], _ids);
        Assert.True(keePassXcs is null or "v2", $"KeePassXC's revision holds '{keePassXcs}', neither the item's v2 nor nothing");

        Assert.Equal("v2", HiddenData.ReadEntry(file.Path_, _api, _ids));
        using var reopened = file.Open(_clock);
        Assert.Equal(3, reopened.ReadHistory(_api)!.Count);
    }

    /// <summary>KeePassXC's CLI cannot rename a field, so the rename goes through its XML export and import, which keep the item's UUID.</summary>
    [Fact]
    public void A_field_renamed_through_KeePassXCs_import_leaves_the_items_uuid_custom_data_and_value_and_the_record_naming_the_old_field()
    {
        using var file = Seeded();
        string uuid;
        using (var vault = file.Open(_clock))
        {
            uuid = vault.EntryUuid(_api)!;
        }

        var record = Record(file, "11111111", "STRIPE_KEY");
        HiddenData.WriteDatabase(file.Path_, _projectOne, record);
        HiddenData.WriteEntry(file.Path_, _api, _ids, "v-api");

        var export = file.Current();
        var field = KeePassXcVault.Entry(export, "API").Elements("String").Single(candidate => (string?)candidate.Element("Key") == "STRIPE_KEY");
        field.Element("Key")!.Value = "STRIPE_SECRET";
        var xml = Path.Combine(file.Directory_, "renamed.xml");
        export.Save(xml);
        var renamed = Path.Combine(file.Directory_, "renamed.kdbx");
        var (exit, _, error) = KeePassXcCli.Try($"{KeePassXcCli.Password}\n{KeePassXcCli.Password}", ["import", "-q", "-p", xml, renamed]);
        Assert.True(exit == 0, $"keepassxc-cli import exited {exit}: {error}");

        using (var reopened = ClaimedVault.Open(renamed, KeePassXcCli.Password, _clock))
        {
            Assert.Equal(uuid, reopened.EntryUuid(_api));
            Assert.Null(reopened.ReadField(_api, "STRIPE_KEY"));
            Assert.Equal("stripe-value", reopened.ReadField(_api, "STRIPE_SECRET"));
        }

        Assert.Equal("v-api", HiddenData.ReadEntry(renamed, _api, _ids));
        Assert.Equal(record, HiddenData.ReadDatabase(renamed, _projectOne));

        // keypaste's field layout still names the old field, one more clue to which field the record meant.
        var layout = HiddenData.ReadEntry(renamed, _api, _layout);
        Assert.True(layout is not null && layout.Contains("\"STRIPE_KEY\"", StringComparison.Ordinal), $"the layout no longer names STRIPE_KEY: {layout}");
    }

    /// <summary>A vault keypaste made, holding the item a project's variable lives in and another beside it.</summary>
    private static KeePassXcVault Seeded()
    {
        var file = new KeePassXcVault();
        using var vault = file.Create(_clock);
        vault.AddEntry(new VaultEntry { GroupPath = _other.GroupPath, Title = _other.Title, Password = "other-value" });
        vault.CreateEntry(
            new VaultEntry { GroupPath = _api.GroupPath, Title = _api.Title, Password = "api-value" },
            [new FieldWrite("STRIPE_KEY", "stripe-value", Type: FieldType.Hidden)],
            []);
        vault.Save();
        return file;
    }

    /// <summary>
    /// Copies the file, makes <paramref name="mine"/>'s changes in it and <paramref name="them"/>'s in the copy, then dates every item
    /// and the root group of the copy an hour ahead, so a merge takes the copy's items and root group as the newer.
    /// </summary>
    /// <returns>The copy's path.</returns>
    private static string Diverge(KeePassXcVault file, Action<string> mine, Action<string> them)
    {
        var theirs = Path.Combine(file.Directory_, "theirs.kdbx");
        File.Copy(file.Path_, theirs);
        mine(file.Path_);
        them(theirs);

        var later = _clock.GetUtcNow().UtcDateTime.AddHours(1);
        ForeignEdit.InFile(theirs, KeePassXcCli.Password, database =>
        {
            foreach (var entry in database.RootGroup.GetEntries(true))
            {
                entry.LastModificationTime = later;
            }

            database.RootGroup.LastModificationTime = later;
        });
        return theirs;
    }

    private static void Change(string path, Action<Vault> change)
    {
        using var vault = ClaimedVault.Open(path, KeePassXcCli.Password, _clock);
        change(vault);
        vault.Save();
    }

    private static void Merge(string target, string source)
    {
        var (exit, _, error) = KeePassXcCli.Try(KeePassXcCli.Password, ["merge", "-q", "-s", target, source]);
        Assert.True(exit == 0, $"keepassxc-cli merge exited {exit}: {error}");
    }

    /// <summary>
    /// Merges as <see cref="Merge"/> does, but gives the source's password, which KeePassXC asks for only once it has opened the target,
    /// after the clock has reached the next second, so KeePassXC opens and stamps the source a later second than the target.
    /// </summary>
    private static void MergeOpeningTheSourceASecondLater(string target, string source)
    {
        var start = new ProcessStartInfo(KeePassXcCli.Path_)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            ArgumentList = { "merge", target, source },
        };
        using var process = Process.Start(start)!;
        var said = new StringBuilder();
        string Said()
        {
            lock (said)
            {
                return said.ToString();
            }
        }

        // The prompt ends without a newline, so the error stream is read as it comes rather than by line, on a thread of its own,
        // because a thread-pool reader can wait behind a busy test run's other work past the minute this test waits for the prompt.
        var errors = new Thread(() =>
        {
            var buffer = new char[256];
            int read;
            while ((read = process.StandardError.Read(buffer, 0, buffer.Length)) > 0)
            {
                lock (said)
                {
                    said.Append(buffer, 0, read);
                }
            }
        })
        { IsBackground = true };
        errors.Start();
        var output = process.StandardOutput.ReadToEndAsync();
        try
        {
            process.StandardInput.WriteLine(KeePassXcCli.Password);
            process.StandardInput.Flush();
            var prompt = $"Enter password to unlock {source}";
            Eventually.Holds(
                () => Said().Contains(prompt, StringComparison.Ordinal) || process.HasExited,
                TimeSpan.FromMinutes(1),
                () => $"keepassxc-cli did not ask for the source's password within a minute; it said: {Said()}");
            if (!Said().Contains(prompt, StringComparison.Ordinal))
            {
                Assert.Fail($"keepassxc-cli exited {process.ExitCode} without asking for the source's password; it said: {Said()}");
            }

            var targetStampedBy = DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond;
            Eventually.Holds(() => DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond > targetStampedBy, TimeSpan.FromSeconds(5), "the clock did not reach the next second");
            process.StandardInput.WriteLine(KeePassXcCli.Password);
            process.StandardInput.Close();

            Assert.True(process.WaitForExit(TimeSpan.FromMinutes(1)), $"keepassxc-cli merge did not finish within a minute; it said: {Said()}");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }

        errors.Join();
        Assert.True(process.ExitCode == 0, $"keepassxc-cli merge exited {process.ExitCode}: {Said()} {output.Result}");
    }

    /// <summary>A project record as part a imagined it: the project's ID, name, a stage and one variable naming its item and field.</summary>
    private static string Record(KeePassXcVault file, string id, string field)
    {
        using var vault = file.Open(_clock);
        return $$"""{"id":"{{id}}","name":"demo","stages":["s-dev"],"variables":[{"id":"v-1","item":"{{vault.EntryUuid(_api)}}","field":"{{field}}"}]}""";
    }

    /// <summary>The project keys and values in the database's own custom data.</summary>
    private static Dictionary<string, string?> DatabaseProjects(string path) =>
        new[] { _projectOne, _projectTwo, _shared }
            .Select(key => (key, value: HiddenData.ReadDatabase(path, key)))
            .Where(pair => pair.value is not null)
            .ToDictionary(pair => pair.key, pair => pair.value);

    private static bool Same(Dictionary<string, string?> one, Dictionary<string, string?> other) =>
        one.Count == other.Count && one.All(pair => other.TryGetValue(pair.Key, out var value) && value == pair.Value);

    private static string Show(Dictionary<string, string?> projects) =>
        "{" + string.Join(", ", projects.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}")) + "}";

    private static Guid RecordId(string title) => new(SHA256.HashData(Encoding.UTF8.GetBytes("identity-storage-test:" + title)).AsSpan(0, 16));

    private static string? CustomData(XElement element, string key) =>
        (string?)element.Elements("CustomData").Elements("Item").FirstOrDefault(item => (string?)item.Element("Key") == key)?.Element("Value");
}
