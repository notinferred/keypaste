using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Smart groups: their conditions, all of which an item meets, and how the vault file keeps them.</summary>
[Trait("Level", "Integration")]
public sealed class SmartGroupsTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly DateTimeOffset _now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-smart-groups-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static SmartItem Item(string kind = "Login", string[]? tags = null, string url = "", string[]? fields = null, DateTimeOffset? expires = null) =>
        new(new EntryName("Work", "github"), kind, tags ?? [], url, fields ?? [], expires);

    private static SmartGroup Group(params SmartCondition[] conditions) => SmartGroups.New("test", conditions);

    [Fact]
    public void Each_rule_matches_what_it_names_in_any_case()
    {
        Assert.True(SmartGroups.Matches(Group(new SmartCondition(SmartRule.TagIs, "work")), Item(tags: ["Work"]), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(Group(new SmartCondition(SmartRule.KindIs, "apikey")), Item(kind: "ApiKey"), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(Group(new SmartCondition(SmartRule.WebsiteContains, "AWS")), Item(url: "https://console.aws.amazon.com"), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(Group(new SmartCondition(SmartRule.HasField, "github_token")), Item(fields: ["GITHUB_TOKEN"]), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(Group(new SmartCondition(SmartRule.ExpiresWithin, "30")), Item(expires: _now.AddDays(12)), _now, TimeZoneInfo.Utc));

        Assert.False(SmartGroups.Matches(Group(new SmartCondition(SmartRule.TagIs, "work")), Item(tags: ["workshop"]), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(Group(new SmartCondition(SmartRule.KindIs, "Login")), Item(kind: SmartGroups.NoKind), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(Group(new SmartCondition(SmartRule.HasField, "TOKEN")), Item(fields: ["GITHUB_TOKEN"]), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(Group(new SmartCondition(SmartRule.ExpiresWithin, "30")), Item(expires: _now.AddDays(31)), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(Group(new SmartCondition(SmartRule.ExpiresWithin, "30")), Item(), _now, TimeZoneInfo.Utc));
    }

    /// <summary>A saved search finds what the search bar found: the text in the title, folder, username, website or a tag, or <c>tag:</c> and a whole tag; never a value, which an item as conditions read it does not hold.</summary>
    [Fact]
    public void A_saved_search_finds_what_the_search_bar_finds()
    {
        static SmartGroup Saved(string query) => Group(new SmartCondition(SmartRule.SearchFinds, query));

        Assert.True(SmartGroups.Matches(Saved("GIT"), Item(), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(Saved("wor"), Item(), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(Saved("maya@"), Item() with { Username = "maya@example.com" }, _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(Saved("amazon"), Item(url: "https://console.aws.amazon.com"), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(Saved("fin"), Item(tags: ["finance"]), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(Saved("tag:FINANCE"), Item(tags: ["finance"]), _now, TimeZoneInfo.Utc));

        Assert.False(SmartGroups.Matches(Saved("tag:fin"), Item(tags: ["finance"]), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(Saved("GITHUB_TOKEN"), Item(fields: ["GITHUB_TOKEN"]), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(Saved("gitlab"), Item(), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(Group(new SmartCondition(SmartRule.FolderIs, "work")), Item(), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(Group(new SmartCondition(SmartRule.FolderIs, "Wor")), Item(), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.IsValid(Saved("tag:work"), out _));
        Assert.Single(SmartGroups.Read(SmartGroups.Write([Saved("aws")])), group => group.Conditions is [{ Rule: SmartRule.SearchFinds, Value: "aws" }]);
        Assert.Single(SmartGroups.Read(SmartGroups.Write([Group(new SmartCondition(SmartRule.FolderIs, "Work"))])), group => group.Conditions is [{ Rule: SmartRule.FolderIs, Value: "Work" }]);
    }

    [Fact]
    public void Folder_is_takes_in_the_folders_inside_it_but_not_a_folder_whose_name_only_starts_the_same()
    {
        static SmartItem In(string groupPath) => Item() with { Name = new EntryName(groupPath, "github") };
        var work = Group(new SmartCondition(SmartRule.FolderIs, "Work"));

        Assert.True(SmartGroups.Matches(work, In("Work"), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(work, In("Work/AWS"), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(work, In("work/aws/prod"), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(work, In("Workshop"), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(work, In(string.Empty), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(work, In("Personal/Work"), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(Group(new SmartCondition(SmartRule.FolderIs, "Work/AWS")), In("Work"), _now, TimeZoneInfo.Utc));
    }

    /// <summary>The rules D.20 adds: title and username contain, changed within, and has a one-time code or an attachment, which take no value.</summary>
    [Fact]
    public void Title_username_changed_one_time_code_and_attachment_rules_match_what_they_name()
    {
        static SmartGroup One(SmartRule rule, string value = "") => Group(new SmartCondition(rule, value));

        Assert.True(SmartGroups.Matches(One(SmartRule.TitleContains, "HUB"), Item(), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(One(SmartRule.TitleContains, "work"), Item(), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(One(SmartRule.UsernameContains, "maya"), Item() with { Username = "Maya@acme.dev" }, _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(One(SmartRule.UsernameContains, "github"), Item(), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(One(SmartRule.ChangedWithin, "7"), Item() with { Modified = _now.AddDays(-6) }, _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(One(SmartRule.ChangedWithin, "7"), Item() with { Modified = _now.AddDays(-8) }, _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(One(SmartRule.ChangedWithin, "7"), Item(), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(One(SmartRule.HasOneTimeCode), Item(fields: ["password", "totp"]), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(One(SmartRule.HasOneTimeCode), Item(fields: ["password"]), _now, TimeZoneInfo.Utc));
        Assert.True(SmartGroups.Matches(One(SmartRule.HasAttachment), Item() with { HasAttachment = true }, _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(One(SmartRule.HasAttachment), Item(), _now, TimeZoneInfo.Utc));

        Assert.True(SmartGroups.IsValid(One(SmartRule.HasAttachment), out _));
        Assert.False(SmartGroups.IsValid(One(SmartRule.TitleContains), out _));
        Assert.False(SmartGroups.IsValid(One(SmartRule.ChangedWithin, "lately"), out _));
    }

    /// <summary>The new rules are kept in the file by name as the others are, and read back the same.</summary>
    [Fact]
    public void The_new_rules_read_back_as_written_by_their_stored_names()
    {
        SmartGroup[] groups =
        [
            SmartGroups.New("Recent work logins", [new(SmartRule.TitleContains, "git"), new(SmartRule.UsernameContains, "maya"), new(SmartRule.ChangedWithin, "30")]),
            SmartGroups.New("With extras", [new(SmartRule.HasOneTimeCode, string.Empty), new(SmartRule.HasAttachment, string.Empty)]),
        ];
        var json = SmartGroups.Write(groups);

        Assert.Equal(groups, SmartGroups.Read(json));

        foreach (var name in new[] { "title-contains", "username-contains", "changed-within-days", "has-one-time-code", "has-attachment" })
        {
            Assert.Contains($"\"rule\":\"{name}\"", json, StringComparison.Ordinal);
        }
    }

    /// <summary>A file written before these rules reads as it did; one holding a rule this keypaste does not know skips only that group.</summary>
    [Fact]
    public void An_older_file_reads_the_same_and_a_group_with_an_unknown_rule_is_skipped_alone()
    {
        const string older = """{"version":1,"groups":[{"id":"a","name":"Work","conditions":[{"rule":"tag-is","value":"work"},{"rule":"search-finds","value":"git"}]}]}""";
        const string newer = """{"version":1,"groups":[{"id":"a","name":"Work","conditions":[{"rule":"tag-is","value":"work"}]},{"id":"b","name":"Later","conditions":[{"rule":"is-starred","value":""}]}]}""";

        Assert.Equal([new SmartGroup("a", "Work", [new(SmartRule.TagIs, "work"), new(SmartRule.SearchFinds, "git")])], SmartGroups.Read(older));
        Assert.Equal("a", Assert.Single(SmartGroups.Read(newer)).Id);
    }

    /// <summary>The vault's items as the conditions read them carry when each changed and whether it holds an attachment or a one-time code.</summary>
    [Fact]
    public void An_items_change_attachment_and_one_time_code_are_read_without_a_value()
    {
        using var vault = ClaimedVault.Create(Path.Combine(_directory, "extras.kdbx"), _master);
        var github = new EntryName("Work", "github");
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "github", Password = "p" });
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "plain", Password = "p" });
        Assert.True(vault.SetTotp(github, "JBSWY3DPEHPK3PXP"));
        Assert.True(vault.AddAttachment(github, "recovery.txt", new MemoryStream([1]), out _));

        var items = SmartGroups.ItemsOf(vault).ToDictionary(item => item.Name.Title);

        Assert.True(items["github"] is { HasOneTimeCode: true, HasAttachment: true, Modified: not null });
        Assert.True(items["plain"] is { HasOneTimeCode: false, HasAttachment: false });
    }

    [Fact]
    public void An_item_already_expired_is_within_any_number_of_days()
    {
        Assert.True(SmartGroups.Matches(Group(new SmartCondition(SmartRule.ExpiresWithin, "0")), Item(expires: _now.AddDays(-5)), _now, TimeZoneInfo.Utc));
    }

    [Fact]
    public void An_item_must_meet_every_condition_and_a_group_without_one_matches_nothing()
    {
        var both = Group(new SmartCondition(SmartRule.TagIs, "work"), new SmartCondition(SmartRule.ExpiresWithin, "30"));

        Assert.True(SmartGroups.Matches(both, Item(tags: ["work"], expires: _now.AddDays(1)), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(both, Item(tags: ["work"]), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(both, Item(expires: _now.AddDays(1)), _now, TimeZoneInfo.Utc));
        Assert.False(SmartGroups.Matches(new SmartGroup("empty", "empty", []), Item(), _now, TimeZoneInfo.Utc));
    }

    [Fact]
    public void A_group_needs_a_name_a_condition_and_values_its_rules_take()
    {
        Assert.True(SmartGroups.IsValid(Group(new SmartCondition(SmartRule.KindIs, "Card")), out _));
        Assert.False(SmartGroups.IsValid(SmartGroups.New(" ", [new(SmartRule.TagIs, "work")]), out _));
        Assert.False(SmartGroups.IsValid(Group(), out _));
        Assert.False(SmartGroups.IsValid(Group(new SmartCondition(SmartRule.TagIs, " ")), out _));
        Assert.False(SmartGroups.IsValid(Group(new SmartCondition(SmartRule.KindIs, "Spaceship")), out _));
        Assert.False(SmartGroups.IsValid(Group(new SmartCondition(SmartRule.ExpiresWithin, "soon")), out _));
        Assert.False(SmartGroups.IsValid(Group(new SmartCondition(SmartRule.ExpiresWithin, "-3")), out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void A_tag_makes_a_group_named_by_it_listing_what_carries_it()
    {
        var group = SmartGroups.ForTag("billing");

        Assert.Equal("billing", group.Name);
        Assert.Equal([new SmartCondition(SmartRule.TagIs, "billing")], group.Conditions);
        Assert.NotEqual(group.Id, SmartGroups.ForTag("billing").Id);
    }

    [Fact]
    public void Groups_read_back_as_written_and_what_this_keypaste_cannot_read_is_skipped()
    {
        SmartGroup[] groups = [SmartGroups.ForTag("work"), SmartGroups.New("Expiring", [new(SmartRule.ExpiresWithin, "30"), new(SmartRule.KindIs, "Login")])];

        Assert.Equal(groups, SmartGroups.Read(SmartGroups.Write(groups)));
        Assert.Empty(SmartGroups.Read(null));
        Assert.Empty(SmartGroups.Read("not json"));
        Assert.Empty(SmartGroups.Read("""{"groups":[{"id":"a","name":"x","conditions":[{"rule":"is-cool","value":"1"}]}]}"""));
        Assert.Single(SmartGroups.Read("""{"groups":[{"id":"a","name":"x","conditions":[{"rule":"tag-is","value":"w"}]},{"id":"a","name":"y","conditions":[{"rule":"tag-is","value":"w"}]}]}"""));
    }

    [Fact]
    public void The_vault_keeps_its_groups_in_the_file_and_refuses_one_it_would_not_read()
    {
        var path = Path.Combine(_directory, "vault.kdbx");
        SmartGroup[] groups = [SmartGroups.ForTag("work")];

        using (var vault = ClaimedVault.Create(path, _master))
        {
            Assert.Empty(vault.ReadSmartGroups());
            vault.WriteSmartGroups(groups);
            Assert.Throws<VaultException>(() => vault.WriteSmartGroups([SmartGroups.New("", [new(SmartRule.TagIs, "x")])]));
            Assert.Throws<VaultException>(() => vault.WriteSmartGroups([groups[0], groups[0]]));
            vault.Save();
        }

        using (var reopened = ClaimedVault.Open(path, _master))
        {
            Assert.Equal(groups, reopened.ReadSmartGroups());
            reopened.WriteSmartGroups([]);
            reopened.Save();
        }

        using var emptied = ClaimedVault.Open(path, _master);
        Assert.Empty(emptied.ReadSmartGroups());
    }

    [Fact]
    public void An_items_tags_fields_and_url_are_read_by_name_and_its_kind_by_the_one_rule()
    {
        var path = Path.Combine(_directory, "items.kdbx");
        using var vault = ClaimedVault.Create(path, _master);
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "github", Username = "maya", Url = "https://github.com", Password = "p" });
        vault.SetFields(new EntryName("Work", "github"), [new FieldWrite("GITHUB_TOKEN", "t", Protect: true)]);
        vault.AddTag(new EntryName("Work", "github"), "work");

        var item = Assert.Single(SmartGroups.ItemsOf(vault));

        Assert.Equal("Login", item.Kind);
        Assert.Equal(["work"], item.Tags);
        Assert.Contains("GITHUB_TOKEN", item.Fields);
        Assert.Equal("https://github.com", item.Url);
        Assert.Equal("maya", item.Username);
        Assert.NotNull(item.Name.Uuid);
    }

    /// <summary>
    /// A group saved naming <c>Password</c>, which is no kind, is rewritten by the vault upgrade as naming no kind and lists the same items: those with no
    /// username, website or tag giving a kind, and not notes alone, as the app named a password before.
    /// </summary>
    [Fact]
    public void A_saved_Password_group_moves_to_no_kind_and_lists_the_same_items()
    {
        using var vault = ClaimedVault.Create(Path.Combine(_directory, "moved.kdbx"), _master);
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "lone password", Password = "p" });
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "blank" });
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "github", Username = "maya", Password = "p" });
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "note", Notes = "n" });
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "acme .env", Password = "p" });
        vault.AddTag(new EntryName("Work", "acme .env"), "env:acme");
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "visa", Password = "p" });
        vault.AddTag(new EntryName("Work", "visa"), "Credit Card");
        const string saved = """{"version":1,"groups":[{"id":"a1","name":"Passwords","conditions":[{"rule":"kind-is","value":"Password"}]}]}""";

        var moved = Assert.Single(SmartGroups.Read(Upgrades.KindNameUpgrade.RewriteSmartGroups(saved)));
        var listed = SmartGroups.ItemsOf(vault).Where(item => SmartGroups.Matches(moved, item, _now, TimeZoneInfo.Utc)).Select(item => item.Name.Title);

        Assert.Equal([new SmartCondition(SmartRule.KindIs, SmartGroups.NoKind)], moved.Conditions);
        Assert.Equal(["lone password", "blank"], listed);
        Assert.DoesNotContain("Password", SmartGroups.Kinds);
        Assert.Contains("\"value\":\"None\"", SmartGroups.Write([moved]), StringComparison.Ordinal);
    }

    /// <summary>A group saved before 1.0.1 naming the <c>Environment</c> kind is rewritten by the vault upgrade as naming <c>Project</c> and lists a project's items.</summary>
    [Fact]
    public void A_saved_Environment_group_moves_to_the_project_kind_at_the_upgrade_and_lists_a_projects_items()
    {
        using var vault = ClaimedVault.Create(Path.Combine(_directory, "projects.kdbx"), _master);
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "acme .env", Password = "p" });
        vault.AddTag(new EntryName("Work", "acme .env"), "env:acme");
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "github", Username = "maya", Password = "p" });
        const string saved = """{"version":1,"groups":[{"id":"a1","name":"Env","conditions":[{"rule":"kind-is","value":"Environment"},{"rule":"title-contains","value":"acme"}]}]}""";

        Assert.Empty(SmartGroups.Read(saved));
        var moved = Assert.Single(SmartGroups.Read(Upgrades.KindNameUpgrade.RewriteSmartGroups(saved)));
        var listed = SmartGroups.ItemsOf(vault).Where(item => SmartGroups.Matches(moved, item, _now, TimeZoneInfo.Utc)).Select(item => item.Name.Title);

        Assert.Equal([new SmartCondition(SmartRule.KindIs, "Project"), new SmartCondition(SmartRule.TitleContains, "acme")], moved.Conditions);
        Assert.Equal(["acme .env"], listed);
        Assert.DoesNotContain("Environment", SmartGroups.Kinds);
    }

    /// <summary>Two items sharing a group and title, as KeePassXC allows, are read each with its own tags, by UUID.</summary>
    [Fact]
    public void Two_items_of_one_name_are_read_each_with_its_own_tags()
    {
        using var vault = ClaimedVault.Create(Path.Combine(_directory, "pair.kdbx"), _master);
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "github", Password = "one" });
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "github", Password = "two" });
        var uuids = vault.ReadEntries().Select(entry => entry.Uuid!).ToList();
        Assert.True(vault.AddTag(new EntryName("Work", "github") { Uuid = uuids[1] }, "second"));

        var items = SmartGroups.ItemsOf(vault);

        Assert.Empty(items.Single(item => item.Name.Uuid == uuids[0]).Tags);
        Assert.Equal(["second"], items.Single(item => item.Name.Uuid == uuids[1]).Tags);
    }
}
