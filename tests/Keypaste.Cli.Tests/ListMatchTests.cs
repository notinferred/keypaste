using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste ls &lt;text&gt;</c>: items found by each word in title, group, username, URL or tag, named by path, the
/// fields that matched and the tags that matched, never by a value.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ListMatchTests : IDisposable
{
    private const string _master = "ls-match-master";

    private readonly CliHarness _harness = new();

    public ListMatchTests()
    {
        _harness.SeedVault(_master);

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        vault.AddEntry(new VaultEntry
        {
            GroupPath = "work",
            Title = "GitHub",
            Username = "octo-user",
            Url = "https://github.example",
            Password = "needle-in-password",
            Notes = "needle-in-notes",
        });
        vault.AddEntry(new VaultEntry { GroupPath = "home/router", Title = "admin", Username = "root", Password = "pw" });
        vault.AddEntry(new VaultEntry { GroupPath = "home/router", Title = "printer", Password = "pw" });
        Assert.True(vault.AddTag(new EntryName("home/router", "printer"), "env:office:prod"));
        vault.AddEntry(new VaultEntry { GroupPath = "acme", Title = "acme portal", Username = "admin@acme", Url = "https://acme.test", Password = "pw" });
        vault.AddEntry(new VaultEntry { Title = "Bank", Url = "https://bank.example", Password = "pw" });
        vault.AddEntry(new VaultEntry { Title = "github token record", GroupPath = ReservedGroups.Tokens, Password = "verifier" });
        vault.AddEntry(new VaultEntry { GroupPath = "old", Title = "github old", Password = "pw" });
        Assert.True(vault.SetFields(new EntryName("work", "GitHub"), [new FieldWrite("API_KEY", "needle-in-field")]));
        vault.Save();
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("old", "github old")));
        vault.Save();

        _harness.Prompt.PromptsSeen.Clear();
    }

    public void Dispose() => _harness.Dispose();

    private int Run(params string[] args)
    {
        _harness.Prompt.Enqueue(_master);
        return _harness.Run([.. args, "--vault", _harness.VaultPath]);
    }

    private string[] Lines() => _harness.Out.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void A_title_match_is_listed_by_path_alone()
    {
        _harness.AssertExit(ExitCode.Success, Run("ls", "github"));

        Assert.Equal(["work/GitHub  URL"], Lines());
    }

    [Fact]
    public void A_username_or_url_match_names_the_field_and_not_its_value()
    {
        _harness.AssertExit(ExitCode.Success, Run("ls", "octo"));
        Assert.Equal(["work/GitHub  username"], Lines());
        Assert.DoesNotContain("octo-user", _harness.Out, StringComparison.Ordinal);

        _harness.Stdout.GetStringBuilder().Clear();
        _harness.AssertExit(ExitCode.Success, Run("ls", "example"));
        Assert.Equal(["Bank  URL", "work/GitHub  URL"], Lines());
    }

    /// <summary>The text takes the app's search terms, each narrowing the search.</summary>
    [Fact]
    public void Search_terms_narrow_the_items_listed()
    {
        _harness.AssertExit(ExitCode.Success, Run("ls", "folder:home user:root"));
        Assert.Equal(["home/router/admin  username"], Lines());

        _harness.Stdout.GetStringBuilder().Clear();
        _harness.AssertExit(ExitCode.Success, Run("ls", "title:github site:example"));
        Assert.Equal(["work/GitHub  URL"], Lines());

        _harness.Stdout.GetStringBuilder().Clear();
        _harness.AssertExit(ExitCode.Success, Run("ls", "title:needle"));
        Assert.Empty(Lines());
    }

    /// <summary>The app's search also finds an item by what its page shows; a terminal's output is kept and piped, so its search stays on names.</summary>
    [Theory]
    [InlineData("Region")]
    [InlineData("eu-west")]
    [InlineData("lease")]
    [InlineData("needle-in-notes")]
    [InlineData("API_KEY")]
    public void A_field_a_shown_value_an_attachment_and_notes_find_nothing(string text)
    {
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            Assert.True(vault.SetFields(new EntryName("work", "GitHub"), [new FieldWrite("Region", "eu-west-1", Protect: false, FieldType.Text)]));
            Assert.True(vault.AddAttachment(new EntryName("work", "GitHub"), "lease.pdf", new MemoryStream([1]), out _));
            vault.Save();
        }

        _harness.AssertExit(ExitCode.Success, Run("ls", text));
        Assert.Empty(Lines());
    }

    /// <summary>Words are found separately, each in any field, and the items found stay in path order rather than by how well they matched.</summary>
    [Fact]
    public void Words_are_found_separately_and_listed_by_path()
    {
        _harness.AssertExit(ExitCode.Success, Run("ls", "router admin"));
        Assert.Equal(["home/router/admin"], Lines());

        _harness.Stdout.GetStringBuilder().Clear();
        _harness.AssertExit(ExitCode.Success, Run("ls", "admin", "--flat"));
        Assert.Equal(["acme/acme portal", "home/router/admin"], Lines());
        Assert.DoesNotContain("needle", _harness.Out, StringComparison.Ordinal);

        _harness.Stdout.GetStringBuilder().Clear();
        _harness.AssertExit(ExitCode.Success, Run("ls", "github needle-in-password", "--json"));
        Assert.Equal("[]" + Environment.NewLine, _harness.Out);
    }

    [Fact]
    public void A_tag_match_names_the_tag()
    {
        _harness.AssertExit(ExitCode.Success, Run("ls", "prod"));

        Assert.Equal(["home/router/printer  tag env:office:prod"], Lines());
    }

    [Fact]
    public void Json_names_the_tags_that_matched()
    {
        _harness.AssertExit(ExitCode.Success, Run("ls", "office", "--json"));

        var item = Assert.Single(JsonElement.Parse(_harness.Out).EnumerateArray());
        Assert.Equal("home/router/printer", item.GetProperty("path").GetString());
        Assert.Equal(["tag"], item.GetProperty("matched").EnumerateArray().Select(field => field.GetString()));
        Assert.Equal(["env:office:prod"], item.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()));
    }

    [Fact]
    public void Recycled_items_and_keypastes_own_groups_are_not_found()
    {
        _harness.AssertExit(ExitCode.Success, Run("ls", "github", "--json"));

        var paths = JsonElement.Parse(_harness.Out).EnumerateArray()
            .Select(item => item.GetProperty("path").GetString());
        Assert.Equal(["work/GitHub"], paths);
    }

    [Fact]
    public void Json_names_each_item_and_every_field_that_matched()
    {
        _harness.AssertExit(ExitCode.Success, Run("ls", "acme", "--json"));

        var item = Assert.Single(JsonElement.Parse(_harness.Out).EnumerateArray());
        Assert.Equal("acme/acme portal", item.GetProperty("path").GetString());
        Assert.Equal("acme", item.GetProperty("group").GetString());
        Assert.Equal("acme portal", item.GetProperty("title").GetString());
        Assert.Equal(["title", "group", "username", "url"], item.GetProperty("matched").EnumerateArray().Select(field => field.GetString()));
        Assert.DoesNotContain("admin@acme", _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("acme.test", _harness.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void No_match_is_success_with_an_empty_array_and_never_echoes_the_query()
    {
        _harness.AssertExit(ExitCode.Success, Run("ls", "zzz-nothing-here", "--json"));

        Assert.Equal("[]" + Environment.NewLine, _harness.Out);
        Assert.DoesNotContain("zzz-nothing-here", _harness.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_text_is_a_usage_error_before_the_vault_opens(string query)
    {
        _harness.AssertExit(ExitCode.UsageError, _harness.Run("ls", query, "--vault", _harness.VaultPath));

        Assert.Contains("keypaste ls: the text cannot be empty; ls with no text lists every item", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Prompt.PromptsSeen);
    }

    [Fact]
    public void Several_bare_words_find_what_the_same_words_quoted_find()
    {
        _harness.AssertExit(ExitCode.Success, Run("ls", "router admin"));
        var quoted = Lines();

        _harness.Stdout.GetStringBuilder().Clear();
        _harness.AssertExit(ExitCode.Success, Run("ls", "router", "admin"));

        Assert.Equal(["home/router/admin"], quoted);
        Assert.Equal(quoted, Lines());
        Assert.Empty(_harness.Err);
    }

    [Fact]
    public void Flat_gives_paths_only()
    {
        _harness.AssertExit(ExitCode.Success, Run("ls", "example", "--flat"));

        Assert.Equal(["Bank", "work/GitHub"], Lines());
    }

    /// <summary>Every row says what kind it is, as the full listing's rows do, so one parser reads both.</summary>
    [Fact]
    public void Json_rows_carry_their_type()
    {
        _harness.AssertExit(ExitCode.Success, Run("ls", "example", "--json"));

        Assert.All(JsonElement.Parse(_harness.Out).EnumerateArray(), item => Assert.Equal("entry", item.GetProperty("type").GetString()));
    }

    /// <summary>Without text, the listing is the one <c>ls</c> printed before it found items.</summary>
    [Fact]
    public void Without_text_the_listing_is_unchanged()
    {
        _harness.AssertExit(ExitCode.Success, Run("ls", "--flat"));

        Assert.Equal(["Bank", "acme/", "acme/acme portal", "home/", "home/router/", "home/router/admin", "home/router/printer", "old/", "work/", "work/GitHub"], Lines());
    }
}
