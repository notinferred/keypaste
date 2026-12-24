using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What an agent sees and gets, written out in full for one that sees everything and one that sees part, so a change to how items are
/// found or named shows here if it changes either.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AgentReachTests : IDisposable
{
    private static readonly string[] _everything = ["**"];
    private static readonly string[] _part = ["Work/**", "tag:env:shop"];
    private static readonly string[] _fields = ["password", "username", "GITHUB_TOKEN", "STRIPE_SECRET_KEY", "PIN"];

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-agent-reach-").FullName;
    private readonly ApproverFixture _fixture = new();
    private readonly Vault _vault;
    private readonly ApproverHandler _handler;

    public AgentReachTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), EnvStoreTests.MasterPassword);
        Add("Work", "GitHub", "https://github.com", "alex", null, null);
        Add("Work", "Deploy", "", "", "GITHUB_TOKEN", null);
        Add("Shop", "Stripe", "https://dashboard.stripe.com", "billing", "STRIPE_SECRET_KEY", "env:shop");
        Add("Personal", "Bank", "https://bank.example.com", "", "PIN", null);
        _vault.Save();

        _handler = new ApproverHandler(new VaultCredentialSource(() => _vault), new VaultEntryNameLister(() => _vault), _fixture.Gate, _fixture.Rules);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        _fixture.Rules.Rules = AgentRules.Defaults.Allowing(FieldType.Text);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _vault.Dispose();
        _fixture.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task An_agent_that_sees_everything_is_listed_and_finds_every_item_whole()
    {
        string[] seen =
        [
            "Personal/Bank: password url PIN",
            "Shop/Stripe: password username url STRIPE_SECRET_KEY",
            "Work/Deploy: password GITHUB_TOKEN",
            "Work/GitHub: password username url",
        ];

        Assert.Equal(seen, await ListedAsync(_everything));
        Assert.Equal(seen, await FoundAsync(_everything));
    }

    [Fact]
    public async Task An_agent_that_sees_part_is_listed_and_finds_that_part_alone()
    {
        string[] seen =
        [
            "Shop/Stripe: STRIPE_SECRET_KEY",
            "Work/Deploy: password GITHUB_TOKEN",
            "Work/GitHub: password username url",
        ];

        Assert.Equal(seen, await ListedAsync(_part));
        Assert.Equal(seen, await FoundAsync(_part));
    }

    [Fact]
    public async Task An_agent_that_sees_everything_gets_every_field_there_is() =>
        Assert.Equal(
            [
                "Personal/Bank password: Bank-password",
                "Personal/Bank username: InvalidRequest",
                "Personal/Bank GITHUB_TOKEN: InvalidRequest",
                "Personal/Bank STRIPE_SECRET_KEY: InvalidRequest",
                "Personal/Bank PIN: Bank-PIN",
                "Shop/Stripe password: Stripe-password",
                "Shop/Stripe username: billing",
                "Shop/Stripe GITHUB_TOKEN: InvalidRequest",
                "Shop/Stripe STRIPE_SECRET_KEY: Stripe-STRIPE_SECRET_KEY",
                "Shop/Stripe PIN: InvalidRequest",
                "Work/Deploy password: Deploy-password",
                "Work/Deploy username: InvalidRequest",
                "Work/Deploy GITHUB_TOKEN: Deploy-GITHUB_TOKEN",
                "Work/Deploy STRIPE_SECRET_KEY: InvalidRequest",
                "Work/Deploy PIN: InvalidRequest",
                "Work/GitHub password: GitHub-password",
                "Work/GitHub username: alex",
                "Work/GitHub GITHUB_TOKEN: InvalidRequest",
                "Work/GitHub STRIPE_SECRET_KEY: InvalidRequest",
                "Work/GitHub PIN: InvalidRequest",
            ],
            await GottenAsync(_everything));

    [Fact]
    public async Task An_agent_that_sees_part_gets_that_part_alone() =>
        Assert.Equal(
            [
                "Personal/Bank password: OutOfScope",
                "Personal/Bank username: OutOfScope",
                "Personal/Bank GITHUB_TOKEN: OutOfScope",
                "Personal/Bank STRIPE_SECRET_KEY: OutOfScope",
                "Personal/Bank PIN: OutOfScope",
                "Shop/Stripe password: OutOfScope",
                "Shop/Stripe username: OutOfScope",
                "Shop/Stripe GITHUB_TOKEN: InvalidRequest",
                "Shop/Stripe STRIPE_SECRET_KEY: Stripe-STRIPE_SECRET_KEY",
                "Shop/Stripe PIN: InvalidRequest",
                "Work/Deploy password: Deploy-password",
                "Work/Deploy username: InvalidRequest",
                "Work/Deploy GITHUB_TOKEN: Deploy-GITHUB_TOKEN",
                "Work/Deploy STRIPE_SECRET_KEY: InvalidRequest",
                "Work/Deploy PIN: InvalidRequest",
                "Work/GitHub password: GitHub-password",
                "Work/GitHub username: alex",
                "Work/GitHub GITHUB_TOKEN: InvalidRequest",
                "Work/GitHub STRIPE_SECRET_KEY: InvalidRequest",
                "Work/GitHub PIN: InvalidRequest",
            ],
            await GottenAsync(_part));

    /// <summary>The item holding the variable is first, above one titled with it.</summary>
    [Fact]
    public async Task The_item_with_a_field_of_exactly_the_name_searched_for_is_found_first()
    {
        Add("Aardvark", "GITHUB_TOKEN", "", "", null, null);
        _vault.Save();

        var found = await _handler.FindAsync(new FindRequest(_everything, "GITHUB_TOKEN", null, null, null), "conn-1", Token);

        Assert.Equal(["Deploy", "GITHUB_TOKEN"], found.Found.Select(item => item.Entry.Listing.Name.Title));
    }

    private async Task<string[]> ListedAsync(string[] exposure) =>
        Lines((await _handler.ListAsync(new NamesRequest(exposure), "conn-1", Token)).Names);

    /// <summary>What searches for every title, host, username, project and field here find between them.</summary>
    private async Task<string[]> FoundAsync(string[] exposure)
    {
        List<ListedEntry> found = [];

        foreach (var text in (string[])["GitHub", "Deploy", "Stripe", "Bank", "alex", "billing", "shop", "example", "Personal", .. _fields])
        {
            var reply = await _handler.FindAsync(new FindRequest(exposure, text, null, null, null), "conn-1", Token);
            Assert.True(reply.VaultUnlocked && reply.Complete);
            found.AddRange(reply.Found.Select(item => item.Entry.Listing));
        }

        return Lines(found.DistinctBy(entry => entry.Name));
    }

    /// <summary>What a request for each field of each item gives, by the item's path; its handle has to give the same.</summary>
    private async Task<string[]> GottenAsync(string[] exposure)
    {
        List<string> gotten = [];
        var handles = (await _handler.ListAsync(new NamesRequest(_everything), "conn-1", Token)).Names.ToDictionary(entry => PathOf(entry.Name), entry => EntryHandle.For(entry.Name));

        foreach (var (path, handle) in handles.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            foreach (var field in _fields)
            {
                var byPath = await AskAsync(path, field, exposure);
                Assert.Equal(byPath, await AskAsync(handle, field, exposure));
                gotten.Add($"{path} {field}: {byPath}");
            }
        }

        return [.. gotten];
    }

    private async Task<string> AskAsync(string entry, string field, string[] exposure)
    {
        var reply = await _handler.RequestAsync(
            new CredentialRequest { Entry = entry, Field = field, Reason = "deploy the shop", Exposure = exposure, ClientName = "claude-code", ClientLabel = ApproverFixture.Agent },
            "conn-1",
            Token);

        return reply.Decision == AuditDecision.Granted ? reply.Value! : reply.Method.ToString();
    }

    private static string PathOf(EntryName name) => $"{name.GroupPath}/{name.Title}";

    private static string[] Lines(IEnumerable<ListedEntry> entries) =>
        [.. entries.Select(entry => $"{PathOf(entry.Name)}: {string.Join(' ', entry.Fields)}").Order(StringComparer.Ordinal)];

    private void Add(string group, string title, string url, string username, string? field, string? tag)
    {
        var name = new EntryName(group, title);
        _vault.AddEntry(new VaultEntry { GroupPath = group, Title = title, Url = url, Username = username, Password = title + "-password" });

        if (field is not null)
        {
            Assert.True(_vault.SetFields(name, [new FieldWrite(field, $"{title}-{field}")]));
        }

        if (tag is not null)
        {
            _vault.AddTag(name, tag);
        }
    }
}
