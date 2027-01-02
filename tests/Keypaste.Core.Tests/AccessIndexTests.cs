using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>How a search ranks what an exposure admits, and links each item found only to other admitted items sharing its site or a project.</summary>
[Trait("Level", "Integration")]
public sealed class AccessIndexTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly EntryName _github = new("Work", "GitHub");
    private static readonly EntryName _token = new("Work", "GitHub token");
    private static readonly EntryName _gist = new("Work", "Gist");
    private static readonly EntryName _database = new("Ops", "Database");
    private static readonly EntryName _stripe = new("Ops", "Stripe");
    private static readonly EntryName _bank = new("Personal", "Bank");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-access-index-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_host_matches_its_site_with_its_own_host_first()
    {
        var found = Find(Everything(), new AccessQuery(Host: "https://github.com/login"));

        Assert.Equal([_github, _gist, _token], Names(found));
    }

    [Theory]
    [InlineData("https://evilgithub.com")]
    [InlineData("https://github.com.evil.io")]
    [InlineData("mailto:alex@github.com")]
    public void A_host_on_another_site_or_one_that_does_not_parse_matches_nothing(string host) =>
        Assert.Empty(Find(Everything(), new AccessQuery(Host: host)));

    [Fact]
    public void Text_ranks_a_title_above_a_host_above_a_group_or_project_ignoring_case()
    {
        Assert.Equal([_github, _token, _gist], Names(Find(Everything(), new AccessQuery(Text: "GITHUB"))));
        Assert.Equal([_stripe], Names(Find(Everything(), new AccessQuery(Text: "billing"))));
        Assert.Equal([_database, _stripe], Names(Find(Everything(), new AccessQuery(Text: "ops"))));
    }

    [Fact]
    public void Text_words_are_found_separately_each_in_any_name_an_agent_sees()
    {
        IndexedEntry[] work = [Item("Work/Prod", "GitHub"), Item("Work/Staging", "GitHub"), Item("Work/Prod", "GitLab")];

        Assert.Equal([new EntryName("Work/Prod", "GitHub")], Names(Find(work, new AccessQuery(Text: "github prod"))));
        Assert.Equal([_database], Names(Find(Everything(), new AccessQuery(Text: "ops web"))));
        Assert.Empty(Find(Everything(), new AccessQuery(Text: "github billing")));
    }

    /// <summary>A search that found an item by another project's folder would tell the agent that the project exists.</summary>
    [Fact]
    public void Text_does_not_find_an_item_by_the_folder_of_a_project_it_is_not_in()
    {
        IndexedEntry[] kept = [InProject(Item("env/secret", "Stripe"), "env:acme:dev")];

        Assert.Empty(Find(kept, new AccessQuery(Text: "secret")));
        Assert.Single(Find(kept, new AccessQuery(Text: "acme")));
    }

    [Fact]
    public void An_exact_title_or_host_keeps_its_place_first()
    {
        IndexedEntry[] entries =
        [
            Item("Work", "AWS Console prod"),
            Item("Work", "AWS Console"),
            Item("AWS Console", "Billing"),
        ];

        Assert.Equal(["AWS Console", "AWS Console prod", "Billing"], Find(entries, new AccessQuery(Text: "aws console")).Select(found => found.Entry.Listing.Name.Title));
        Assert.Equal([_github, _token, _gist], Names(Find(Everything(), new AccessQuery(Text: "github", Host: "github.com"))));
    }

    /// <summary>An agent's text reaches only what it is shown: never an ordinary tag, a website's path, a hidden username or a value.</summary>
    [Fact]
    public void Text_never_matches_what_an_agent_is_not_shown()
    {
        (VaultEntry, string[]) mail = (new VaultEntry { Title = "Mail", GroupPath = "Work", Url = "https://mail.example.com/secret-inbox", Username = "alex@mail", Password = "hunter2", Notes = "recovery-words" }, ["finance", "env:web"]);
        var entries = Index(mail);
        var hidden = Index(showsUsername: false, mail);

        Assert.Single(Find(entries, new AccessQuery(Text: "mail")));
        Assert.Single(Find(entries, new AccessQuery(Text: "web")));
        Assert.Empty(Find(entries, new AccessQuery(Text: "password")));
        Assert.Single(Find(entries, new AccessQuery(Text: "mail password")));
        Assert.Single(Find(entries, new AccessQuery(Text: "alex")));
        Assert.Empty(Find(hidden, new AccessQuery(Text: "alex")));
        Assert.All(
            new[] { "finance", "secret-inbox", "hunter2", "recovery-words", "mail finance" },
            text => Assert.Empty(Find(entries, new AccessQuery(Text: text))));
    }

    [Fact]
    public void Text_finds_a_project_tags_stage_with_the_weight_of_its_project()
    {
        Assert.Equal([_database, _gist], Names(Find(Everything(), new AccessQuery(Text: "prod"))).OrderBy(name => name.Title, StringComparer.Ordinal));
        Assert.Equal([_database, _gist], Names(Find(Everything(), new AccessQuery(Text: "web prod"))).OrderBy(name => name.Title, StringComparer.Ordinal));

        // env:web names no stage, so the default stage it stands for is not a name the agent was shown.
        Assert.Empty(Find(Everything(), new AccessQuery(Text: "dev")));

        var prod = Item("Ops", "Deploy");
        IndexedEntry[] entries = [Item("Work", "prod"), prod with { Listing = prod.Listing with { Tags = ["env:web:prod"] } }];
        Assert.Equal(["prod", "Deploy"], Find(entries, new AccessQuery(Text: "prod")).Select(found => found.Entry.Listing.Name.Title));
    }

    /// <summary>A stage is read only from a project tag an agent is shown, of an item its exposure admits; an ordinary tag stays unread.</summary>
    [Fact]
    public void A_stage_finds_nothing_an_agent_cannot_see()
    {
        var entries = Index(
            (new VaultEntry { Title = "Mail", GroupPath = "Work", Password = "pw" }, ["staging", "env:web:prod"]),
            (new VaultEntry { Title = "Vault root", GroupPath = "Personal", Password = "pw" }, ["env:infra:prod"]));
        Assert.True(EntryExposure.TryCreate(["Work/**"], out var work, out var error), error);
        var admitted = AccessIndex.Admitted(entries, work);

        Assert.Empty(Find(entries, new AccessQuery(Text: "staging")));
        Assert.Equal([new EntryName("Work", "Mail")], Names(Find(admitted, new AccessQuery(Text: "prod"))));
        Assert.Empty(Find(admitted, new AccessQuery(Text: "infra")));
    }

    [Fact]
    public void Every_part_of_a_query_must_match()
    {
        Assert.Equal([_token], Names(Find(Everything(), new AccessQuery(Text: "github", Kind: ItemKind.ApiKey))));
        Assert.Empty(Find(Everything(), new AccessQuery(Host: "github.com", Kind: ItemKind.Database)));
    }

    [Fact]
    public void Related_to_finds_the_items_sharing_its_site_or_a_project_most_shared_first()
    {
        var found = RelatedTo(Everything(), _github);

        // One in no project is on its site too, and isn't named by what it is related to.
        Assert.Equal([_gist, _database], Names(found));
    }

    [Fact]
    public void A_handle_no_searched_item_has_matches_nothing() =>
        Assert.Empty(Find(Everything(), new AccessQuery(RelatedTo: TestItems.HandleOf(new EntryName("Work", "Nobody")))));

    [Fact]
    public void Each_link_names_what_the_two_items_share_and_links_run_both_ways()
    {
        var entries = Everything();

        var gist = Assert.Single(Find(entries, new AccessQuery(Host: "github.com"))[0].Links, link => link.Name == _gist);
        Assert.Equal("github.com", gist.Site);
        Assert.Equal(["web"], gist.Projects);

        var links = entries.SelectMany(entry => Find(entries, new AccessQuery(Text: entry.Listing.Name.Title)).Where(found => found.Entry == entry)).ToDictionary(found => found.Entry.Listing.Name, found => found.Links.Select(link => link.Name).ToList());
        Assert.Equal(entries.Count, links.Count);
        Assert.All(links.Where(pair => pair.Key != _token), pair => Assert.All(pair.Value, linked => Assert.Contains(pair.Key, links[linked])));
        Assert.Equal([_gist, _github], links[_token].Order(Comparer<EntryName>.Create((one, other) => string.CompareOrdinal(one.Title, other.Title))));
        Assert.DoesNotContain(links.Values, each => each.Contains(_token));
    }

    [Fact]
    public void An_item_carries_at_most_eight_links_and_a_search_at_most_its_limit()
    {
        var entries = Index(Enumerable.Range(0, 12).Select(number => (new VaultEntry { Title = $"Service {number:00}", GroupPath = "Work", Password = "pw" }, new[] { "env:web" })).ToArray());

        var found = Find(entries, new AccessQuery(Text: "service"), limit: 5);

        Assert.Equal(5, found.Count);
        Assert.All(found, one => Assert.Equal(AccessQuery.MaximumLinks, one.Links.Count));
        Assert.Equal(["Service 01", "Service 02", "Service 03", "Service 04", "Service 05", "Service 06", "Service 07", "Service 08"], found[0].Links.Select(link => link.Name.Title));
    }

    [Fact]
    public void An_item_the_exposure_leaves_out_is_never_found_or_linked()
    {
        Assert.True(EntryExposure.TryCreate(["Work/**"], out var work, out var error), error);

        var admitted = AccessIndex.Admitted(Everything(), work);
        var found = RelatedTo(admitted, _github);

        Assert.Equal([_gist], Names(found));
        Assert.DoesNotContain(found.SelectMany(one => one.Links), link => link.Name.GroupPath != "Work");
        Assert.Empty(Find(admitted, new AccessQuery(Text: "database")));
    }

    [Fact]
    public void An_item_reached_only_through_a_project_shows_no_origin_or_username_and_links_by_project_alone()
    {
        var admitted = AccessIndex.Admitted(Everything(), EntryExposure.Default);

        Assert.All(admitted, entry => Assert.Null(entry.Origin));
        Assert.All(admitted, entry => Assert.Null(entry.Username));
        Assert.Empty(Find(admitted, new AccessQuery(Host: "github.com")));

        var github = Assert.Single(Find(admitted, new AccessQuery(Text: "GitHub", Kind: ItemKind.Login)));
        Assert.Equal([_database, _gist], github.Links.Select(link => link.Name));
        Assert.All(github.Links, link => Assert.Null(link.Site));
    }

    [Fact]
    public void A_project_finds_its_members_in_every_environment()
    {
        Assert.Equal([_database, _gist, _github], Names(Find(Everything(), new AccessQuery(Project: "web"))));
        Assert.Equal([_gist], Names(Find(Everything(), new AccessQuery(Text: "gist", Project: "web"))));
        Assert.Empty(Find(Everything(), new AccessQuery(Project: "Web")));
    }

    [Fact]
    public void An_item_names_the_projects_its_tags_hold_after_they_change_or_a_reach_narrows_it()
    {
        var item = Item("Work", "GitHub");
        var tagged = item with { Listing = item.Listing with { Tags = ["env:web:prod", "env:api", "env:web", "env:web:a:b", "other"] } };

        Assert.Empty(item.Projects);
        Assert.Equal(["api", "web"], tagged.Projects);
        Assert.Equal(["api", "web"], tagged.Within(ExposureReach.ProjectFields).Projects);
    }

    [Fact]
    public void The_projects_of_what_was_found_count_only_admitted_members()
    {
        var entries = Everything();
        Assert.True(EntryExposure.TryCreate(["Work/**"], out var work, out var error), error);
        var admitted = AccessIndex.Admitted(entries, work);

        var everywhere = AccessIndex.Projects(Find(entries, new AccessQuery(Text: "GitHub")), entries);
        var withinWork = AccessIndex.Projects(Find(admitted, new AccessQuery(Text: "GitHub")), admitted);

        Assert.Equal([("web", "dev, prod", 3)], everywhere.Select(Shown));
        Assert.Equal([("web", "dev, prod", 2)], withinWork.Select(Shown));
        Assert.Empty(AccessIndex.Projects(Find(admitted, new AccessQuery(Text: "token")), admitted));
    }

    [Fact]
    public void Two_items_shown_whole_with_one_username_link_as_one_account()
    {
        IndexedEntry[] entries =
        [
            Item("Work", "GitHub", username: "alex"),
            InProject(Item("Work", "Gist", username: "alex"), "env:one"),
            InProject(Item("Work", "GitLab", username: "Alex"), "env:two"),
            Item("Work", "Bitbucket"),
        ];

        var github = Assert.Single(Find(entries, new AccessQuery(Text: "GitHub")));

        var link = Assert.Single(github.Links);
        Assert.Equal(new EntryName("Work", "Gist"), link.Name);
        Assert.True(link.SameAccount);

        var throughProject = AccessIndex.Admitted([.. entries.Select(entry => entry with { Listing = entry.Listing with { Tags = ["env:web"] } })], EntryExposure.Default);
        var links = Assert.Single(Find(throughProject, new AccessQuery(Text: "GitHub"))).Links;
        Assert.Equal(3, links.Count);
        Assert.All(links, each => Assert.False(each.SameAccount));
    }

    [Fact]
    public void A_reference_links_both_ends_only_to_an_admitted_item()
    {
        const string root = "0123456789ABCDEF0123456789ABCDEF";
        const string secret = "FEDCBA9876543210FEDCBA9876543210";
        IndexedEntry[] entries =
        [
            InProject(Item("Ops", "Deploy", references: [root.ToLowerInvariant(), secret, new string('A', 32)]), "env:deploy"),
            InProject(Item("Ops", "Root", uuid: root), "env:root"),
            Item("Personal", "Secret", uuid: secret),
        ];
        Assert.True(EntryExposure.TryCreate(["Ops/**"], out var ops, out var error), error);
        var admitted = AccessIndex.Admitted(entries, ops);

        var deploy = Assert.Single(Find(admitted, new AccessQuery(Text: "Deploy")));
        var rootFound = Assert.Single(Find(admitted, new AccessQuery(Text: "Root")));

        var references = Assert.Single(deploy.Links);
        Assert.Equal((new EntryName("Ops", "Root"), true, false), (references.Name, references.References, references.ReferencedBy));
        var referencedBy = Assert.Single(rootFound.Links);
        Assert.Equal((new EntryName("Ops", "Deploy"), false, true), (referencedBy.Name, referencedBy.References, referencedBy.ReferencedBy));
    }

    [Fact]
    public void An_empty_query_is_refused()
    {
        Assert.Throws<ArgumentException>(() => AccessIndex.Find(Everything(), new AccessQuery(Text: "  ")));
    }

    [Fact]
    public void An_exact_field_name_comes_before_a_title_and_a_host_that_hold_it()
    {
        IndexedEntry[] entries =
        [
            Item("Work", "STRIPE_SECRET_KEY"),
            Item("Work", "Payments", fields: ["password", "STRIPE_SECRET_KEY"]),
            Item("Work", "Old payments", fields: ["STRIPE_SECRET_KEY_OLD"]),
            Item("Work", "Lower case", fields: ["stripe_secret_key"]),
        ];

        Assert.Equal(["Payments", "STRIPE_SECRET_KEY", "Lower case", "Old payments"], Titles(entries, "STRIPE_SECRET_KEY"));
        Assert.Equal(AccessMatchReason.Variable, Why(entries[1], "STRIPE_SECRET_KEY"));
        Assert.Equal(AccessMatchReason.Title, Why(entries[0], "STRIPE_SECRET_KEY"));
        Assert.Equal(AccessMatchReason.Names, Why(entries[3], "STRIPE_SECRET_KEY"));
    }

    /// <summary>Every item has a password, so the word a request uses for one finds only what is named so.</summary>
    [Theory]
    [InlineData("password")]
    [InlineData("totp")]
    public void A_standard_fields_word_is_not_an_exact_field_name(string word)
    {
        IndexedEntry[] entries = [Item("Work", "Mail", fields: [word]), Item("Work", word)];

        Assert.Equal([word], Titles(entries, word));
    }

    [Fact]
    public void Each_match_says_why_it_matched()
    {
        var entries = Everything();
        AccessMatchReason? Of(EntryName name, AccessQuery query) => new AccessMatcher(query).Match(entries.Single(entry => entry.Listing.Name == name))?.Reason;

        Assert.Equal(AccessMatchReason.Host, Of(_github, new AccessQuery(Host: "github.com")));
        Assert.Equal(AccessMatchReason.Host, Of(_github, new AccessQuery(Text: "github.com")));
        Assert.Equal(AccessMatchReason.Site, Of(_gist, new AccessQuery(Host: "github.com")));
        Assert.Equal(AccessMatchReason.Title, Of(_token, new AccessQuery(Text: "github")));
        Assert.Equal(AccessMatchReason.Names, Of(_gist, new AccessQuery(Text: "github")));
        Assert.Equal(AccessMatchReason.Listed, Of(_database, new AccessQuery(Kind: ItemKind.Database)));
        Assert.Equal(AccessMatchReason.Related, Of(_database, new AccessQuery(RelatedTo: TestItems.HandleOf(_github))));
        Assert.Null(Of(_bank, new AccessQuery(Text: "github")));
    }

    [Fact]
    public void A_search_counts_every_match_and_goes_on_from_where_a_page_ended()
    {
        IndexedEntry[] entries = [.. Enumerable.Range(0, 12).Select(n => Item("Work", $"Key {n:00}")).Reverse(), Item("Work", "Other")];
        var query = new AccessQuery(Text: "key");

        var pages = new[] { 0, 5, 10, 15 }.Select(skip => AccessIndex.Find(entries, query with { Skip = skip }, AccessIndex.MaximumShown)).ToList();

        Assert.All(pages, page => Assert.Equal(12, page.Matched));
        Assert.Equal([5, 5, 2, 0], pages.Select(page => page.Found.Count));
        Assert.Equal(Enumerable.Range(0, 12).Select(n => $"Key {n:00}"), pages.SelectMany(page => page.Found).Select(found => found.Entry.Listing.Name.Title));
    }

    /// <summary>One handle on two items is a damaged file, and what is related to it is not guessed at.</summary>
    [Fact]
    public void Two_items_of_one_name_keep_one_order_and_a_handle_two_share_relates_to_neither()
    {
        var first = Item("Work", "Mail", new string('A', 32), "alex");
        var second = InProject(Item("Work", "Mail", new string('B', 32), "alex"), "env:two");
        IndexedEntry[] entries = [second, first, InProject(Item("Work", "Forum", username: "alex"), "env:one")];
        var related = new AccessQuery(RelatedTo: EntryHandle.For(first.Listing.Name));

        Assert.Equal([first.Listing.Name.Uuid, second.Listing.Name.Uuid], Find(entries, new AccessQuery(Text: "mail")).Select(found => found.Entry.Listing.Name.Uuid));
        Assert.Equal(2, Find(entries, related).Count);
        Assert.Empty(Find([.. entries, Item("Work", "Copy", new string('A', 32), "alex")], related));
    }

    [Fact]
    public void A_page_starts_after_the_last_item_shown_wherever_that_one_stands_now()
    {
        IndexedEntry[] Keys(params int[] numbers) => [.. numbers.Select(n => Item("Work", $"Key {n:00}", n.ToString("X32", System.Globalization.CultureInfo.InvariantCulture)))];
        string[] After(IndexedEntry[] now, int last) =>
        [
            .. AccessIndex.Find(now, new AccessQuery(Text: "key") { Skip = 5, After = EntryHandle.For(Keys(last)[0].Listing.Name) }, 2)
                .Found.Select(found => found.Entry.Listing.Name.Title),
        ];

        // Key 05 is the last of the first five; what a position alone gives is wrong once one before it is gone.
        Assert.Equal(["Key 06", "Key 07"], After(Keys(1, 2, 3, 4, 5, 6, 7, 8), 5));
        Assert.Equal(["Key 06", "Key 07"], After(Keys(3, 4, 5, 6, 7, 8), 5));

        // One added before it may show an item again, never miss one; with the item itself gone the search starts over.
        Assert.Equal(["Key 05", "Key 06"], After(Keys(0, 1, 2, 3, 4, 5, 6, 7, 8), 5));
        Assert.Equal(["Key 01", "Key 02"], After(Keys(1, 2, 3, 4, 6, 7, 8), 5));
    }

    [Fact]
    public void A_variable_without_a_value_is_found_by_its_name_after_one_that_holds_one()
    {
        var empty = Item("Work", "Empty");
        IndexedEntry[] entries =
        [
            Item("Work", "STRIPE_SECRET_KEY"),
            empty with { Listing = empty.Listing with { WithoutValue = ["STRIPE_SECRET_KEY"] } },
            Item("Work", "Payments", fields: ["STRIPE_SECRET_KEY"]),
        ];

        Assert.Equal(["Payments", "Empty", "STRIPE_SECRET_KEY"], Titles(entries, "STRIPE_SECRET_KEY"));
        Assert.Equal(AccessMatchReason.EmptyVariable, Why(entries[1], "STRIPE_SECRET_KEY"));
    }

    /// <summary>What a vault holds is compared and never read as anything else.</summary>
    [Theory]
    [InlineData("\"}],\"after\":\"0\",\"x\":[{\"y\":\"")]
    [InlineData("exact field name\r\nmatched by: exact field name")]
    [InlineData("k2_0123456789abcdef")]
    [InlineData("https://github.com/")]
    [InlineData("\u202e\u0000\ud800")]
    public void A_hostile_name_changes_no_other_items_place_and_no_words_of_the_answer(string hostile)
    {
        var planted = Item(hostile, hostile + new string('x', 100_000), username: hostile, fields: [hostile]);
        IndexedEntry[] entries = [planted, Item("Work", "Payments", fields: ["STRIPE_SECRET_KEY"])];

        Assert.Equal(["Payments"], Titles(entries, "STRIPE_SECRET_KEY"));
        Assert.True(EntryHandle.LooksLikeHandle(EntryHandle.For(planted.Listing.Name)));
        Assert.Null(KnownServices.Of(planted));

        if (new AccessMatcher(new AccessQuery(Text: "xxx")).Match(planted) is { } match)
        {
            Assert.Equal("title", match.Why);
        }
    }

    /// <summary>A lowercase field is a project's key only on the item titled for it, as a project itself reads it.</summary>
    [Theory]
    [InlineData("Payments", "region", false)]
    [InlineData("region", "region", true)]
    [InlineData("Payments", "REGION", true)]
    public void A_field_is_a_projects_key_where_the_project_takes_it_for_one(string title, string field, bool isKey)
    {
        var item = Item("Work", title, fields: [field]).Listing with { Tags = ["env:acme:dev"] };

        Assert.Equal(isKey ? [field] : [], AccessIndex.KeysOf(item).Select(key => key.Key));
    }

    private static string[] Titles(IReadOnlyList<IndexedEntry> entries, string text) =>
        [.. Find(entries, new AccessQuery(Text: text)).Select(found => found.Entry.Listing.Name.Title)];

    private static AccessMatchReason? Why(IndexedEntry entry, string text) => new AccessMatcher(new AccessQuery(Text: text)).Match(entry)?.Reason;

    private static IReadOnlyList<FoundAccess> Find(IReadOnlyList<IndexedEntry> entries, AccessQuery query, int limit = AccessQuery.MaximumResults) =>
        AccessIndex.Find(entries, query, limit).Found;

    private static IReadOnlyList<FoundAccess> RelatedTo(IReadOnlyList<IndexedEntry> entries, EntryName name) =>
        Find(entries, new AccessQuery(RelatedTo: EntryHandle.For(entries.Single(entry => entry.Listing.Name == name).Listing.Name)));

    private static EntryName[] Names(IEnumerable<FoundAccess> found) => [.. found.Select(one => one.Entry.Listing.Name)];

    private static (string, string, int) Shown(AccessProject project) => (project.Name, string.Join(", ", project.Environments), project.Items);

    private static IndexedEntry InProject(IndexedEntry entry, string tag) => entry with { Listing = entry.Listing with { Tags = [tag] } };

    private static IndexedEntry Item(string group, string title, string? uuid = null, string? username = null, string[]? references = null, string[]? fields = null) =>
        new(new ListedEntry(new EntryName(group, title) { Uuid = uuid ?? Guid.NewGuid().ToString("N").ToUpperInvariant() }, fields ?? ["password"], []), ItemKind.Login, null, username)
        {
            References = references ?? [],
        };

    private IReadOnlyList<IndexedEntry> Everything() => Index(
        (new VaultEntry { Title = _github.Title, GroupPath = _github.GroupPath, Kind = ItemKind.Login, Url = "https://github.com", Username = "alex", Password = "pw" }, ["env:web"]),
        (new VaultEntry { Title = _token.Title, GroupPath = _token.GroupPath, Kind = ItemKind.ApiKey, Url = "https://api.github.com", Password = "pw" }, []),
        (new VaultEntry { Title = _gist.Title, GroupPath = _gist.GroupPath, Kind = ItemKind.Login, Url = "https://gist.github.com", Password = "pw" }, ["env:web:prod"]),
        (new VaultEntry { Title = _database.Title, GroupPath = _database.GroupPath, Kind = ItemKind.Database, Password = "pw" }, ["env:web:prod"]),
        (new VaultEntry { Title = _stripe.Title, GroupPath = _stripe.GroupPath, Url = "https://example.com", Password = "pw" }, ["env:billing"]),
        (new VaultEntry { Title = _bank.Title, GroupPath = _bank.GroupPath, Url = "https://bank.co.uk", Password = "pw" }, []));

    private IReadOnlyList<IndexedEntry> Index(params (VaultEntry Entry, string[] Tags)[] entries) => Index(showsUsername: true, entries);

    private IReadOnlyList<IndexedEntry> Index(bool showsUsername, params (VaultEntry Entry, string[] Tags)[] entries)
    {
        using var vault = ClaimedVault.Create(Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".kdbx"), _master);

        foreach (var (entry, tags) in entries)
        {
            vault.AddEntry(entry);

            if (entry.Kind != ItemKind.None)
            {
                vault.SetKind(EntryName.Of(entry), entry.Kind);
            }

            foreach (var tag in tags)
            {
                vault.AddTag(EntryName.Of(entry), tag);
            }
        }

        vault.Save();
        Assert.Equal(SavedRead.Current, vault.ReadSavedIndex((_, field) => showsUsername && field == "username", out var index));
        return index!;
    }
}
