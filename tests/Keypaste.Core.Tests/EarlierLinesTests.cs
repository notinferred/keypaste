using Keypaste.Core.Audit;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Who a line written before lines named an actor is read as, by keypaste's own words in it and never by a name an agent can
/// give itself, and what a line that names one keypaste does not know is read as (SECURITY law 3, T-3).
/// </summary>
[Trait("Level", "Unit")]
public sealed class EarlierLinesTests : IDisposable
{
    private const string _hash = "\"reason_excerpt\":\"seed\",\"reason_len\":4,\"reason_sha256\":\"19b25856e1c150ca834cffc8b59b23adbd0ec0389e58eb22b3b64768098d002b\"";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-earlier-lines-").FullName;

    /// <summary>Each shape a released keypaste wrote: its client, tool, arguments, method and the rest, and who acted.</summary>
    public static TheoryData<string, string, string, string, string, AuditActor?> Shapes { get; } = new()
    {
        { "\"name\":\"claude-code\",\"version\":\"2.1.0\",\"label\":\"cc\"", "list_entry_names", "", "exposure", "", AuditActor.Agent },
        { "\"name\":\"keypaste app\"", "find_access", "\"query\":{\"text\":\"db\"}", "exposure", "", AuditActor.Agent },
        { "\"name\":\"keypaste run --session\"", "request_credential", "\"entry\":\"work/github\",\"field\":\"password\"," + _hash, "prompt", "", AuditActor.Agent },
        { "\"name\":\"keypaste\"", "request_linked_set", "\"entry\":\"work/github\",\"field\":\"password\"", "prompt", "", AuditActor.Agent },
        { "\"name\":\"keypaste set\"", "request_save", "\"entry\":\"work/github\",\"field\":\"password\"", "prompt", "", AuditActor.Agent },
        { "\"name\":\"keypaste\"", "request_item_change", "\"entry\":\"work/github\",\"field\":\"tag\"", "prompt", "", AuditActor.Agent },
        { "", "list_entry_names", "", "not-initialized", "", AuditActor.Agent },
        { "\"name\":\"keypaste run --session\"", "run", "\"entry\":\"env/acme/dev\"," + _hash, "prompt", "", AuditActor.Agent },
        { "\"name\":\"keypaste run --session\"", "run", "\"entry\":\"env/acme/dev\"", "prompt", ",\"reason\":\"2 variable(s)\"", AuditActor.Terminal },
        { "\"name\":\"keypaste run --session\"", "run", "\"entry\":\"env/acme/dev\"", "prompt", ",\"reason\":\"2 variable(s), confirmed in the app\"", AuditActor.Person },
        { "\"name\":\"keypaste run --session\"", "run", "\"entry\":\"env/acme/dev\"", "pressed", ",\"reason\":\"2 variable(s), pressed in the app\"", AuditActor.Person },
        { "\"name\":\"keypaste run --token\"", "run", "\"entry\":\"env/acme/staging\"", "token", ",\"reason\":\"token t1 'ci': 4 variable(s)\"", AuditActor.Terminal },
        { "\"name\":\"keypaste hook zsh\"", "run", "\"entry\":\"env/acme/dev\"", "shell-grant", "", AuditActor.Hook },
        { "\"name\":\"keypaste token bundle\"", "token bundle", "\"entry\":\"env/acme/staging\"", "token", "", AuditActor.Terminal },
        { "\"name\":\"keypaste set\"", "terminal_edit", "\"entry\":\"work/github\"", "prompt", "", AuditActor.Terminal },
        { "\"name\":\"keypaste\"", "item_exists", "\"entry\":\"work/github\"", "looked-up", "", AuditActor.Terminal },
        { "\"name\":\"keypaste app\"", "vault_merge", "", "merged", "", AuditActor.Keypaste },
        { "\"name\":\"keypaste app\"", "kind_change", "\"entry\":\"work/github\"", "prompt", "", AuditActor.Person },
        { "\"name\":\"keypaste share\"", "share", "\"entry\":\"work/github\",\"field\":\"password\"", "share-created", "", null },
        { "\"name\":\"keypaste share\"", "share", "\"entry\":\"work/github\",\"field\":\"password\"", "share-revoked", "", null },
        { "\"name\":\"kabnajpeogcbndlfgibmhiichfkgpdla\",\"label\":\"laptop\"", "browser", "\"field\":\"fill\"", "picked", "", AuditActor.Browser },
        { "\"name\":\"kabnajpeogcbndlfgibmhiichfkgpdla\",\"label\":\"laptop\"", "browser", "\"field\":\"remove\"", "removed", "", AuditActor.Person },
        { "\"name\":\"kabnajpeogcbndlfgibmhiichfkgpdla\",\"label\":\"laptop\"", "browser", "\"field\":\"trust\"", "removed", "", AuditActor.Person },
        { "\"name\":\"terminal\",\"label\":\"terminal\"", "wait_for_unlock", "\"field\":\"unlock\"", "timed-out", "", AuditActor.Terminal },
        { "\"label\":\"terminal\"", "wait_for_unlock", "\"field\":\"unlock\"", "timed-out", "", AuditActor.Agent },
        { "\"name\":\"keypaste run\"", "request_value", "\"entry\":\"acme/dev\",\"field\":\"KEY\"", "prompt", ",\"requester\":\"run\"", AuditActor.Terminal },
        { "\"name\":\"keypaste hook zsh\"", "request_value", "\"entry\":\"acme/dev\",\"field\":\"KEY\"", "prompt", ",\"requester\":\"hook\"", AuditActor.Hook },
        { "\"name\":\"keypaste run\"", "request_value", "\"entry\":\"acme/dev\",\"field\":\"KEY\"", "prompt", ",\"requester\":\"agent\"", AuditActor.Agent },
        { "\"name\":\"keypaste app\"", "pick_variable_item", "\"entry\":\"work/pay\",\"field\":\"KEY\"", "prompt", ",\"reason\":\"a person picked work/pay to answer for KEY in this stage, in Projects\"", AuditActor.Person },
        { "\"name\":\"keypaste run\"", "pick_variable_item", "\"entry\":\"work/pay\",\"field\":\"KEY\"", "prompt", ",\"reason\":\"a person picked work/pay to answer for KEY in this stage, in keypaste run's terminal\"", AuditActor.Terminal },
        { "\"name\":\"keypaste run\",\"label\":\"cc\"", "pick_variable_item", "\"entry\":\"work/pay\",\"field\":\"KEY\"", "prompt", "", AuditActor.Agent },
        { "\"name\":\"claude-code\"", "pick_variable_item", "\"entry\":\"work/pay\",\"field\":\"KEY\"", "prompt", "", AuditActor.Agent },

        // A pick made in a prompt says nothing that tells keypaste run from an unlabelled agent of that name.
        { "\"name\":\"keypaste run\"", "pick_variable_item", "\"entry\":\"work/pay\",\"field\":\"KEY\"", "prompt", ",\"reason\":\"a person picked it\"", null },
        { "", "a_tool_no_release_had", "", "prompt", "", null },
    };

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [MemberData(nameof(Shapes))]
    public void An_earlier_line_says_who_acted_by_what_keypaste_wrote_in_it(string client, string tool, string args, string method, string rest, AuditActor? actor)
    {
        var entry = Read(Line(client, tool, args, method, rest));

        Assert.Equal((actor, (AuditActor?)null), (entry.Actor, entry.RecordedActor));
    }

    /// <summary>A refused run of the app's own Run was written as a terminal's is, so only a refusal that came after the person was asked, which the app's Run never is, says a terminal ran it.</summary>
    [Theory]
    [InlineData("prompt", AuditActor.Terminal)]
    [InlineData("timed-out", AuditActor.Terminal)]
    [InlineData("cooldown", AuditActor.Terminal)]
    [InlineData("busy", AuditActor.Terminal)]
    [InlineData("name-denied", AuditActor.Terminal)]
    [InlineData("invalid-request", null)]
    [InlineData("out-of-scope", null)]
    [InlineData("vault-locked", null)]
    [InlineData("no-session", null)]
    [InlineData("vault-changed", null)]
    [InlineData("cancelled", null)]
    [InlineData("no-approver", null)]
    [InlineData("failed", null)]
    public void An_earlier_refused_run_says_a_terminal_ran_it_only_where_the_person_was_asked(string method, AuditActor? actor)
    {
        var entry = Read(Line("\"name\":\"keypaste run --session\"", "run", "\"entry\":\"env/acme/dev\"", method, string.Empty).Replace("granted", "denied", StringComparison.Ordinal));

        Assert.Equal((actor, "keypaste run --session"), (entry.Actor, entry.Client));
        Assert.Equal(actor ?? AuditActor.Agent, entry.ListedUnder);
    }

    /// <summary>A filter by who acted keeps an earlier line that can't tell where it was listed before lines told: a share and a bundle with the person's, anything else with an agent's.</summary>
    [Theory]
    [InlineData("\"name\":\"keypaste share\"", "share", "share-created", null, AuditActor.Person)]
    [InlineData("\"name\":\"keypaste share\"", "share", "share-revoked", null, AuditActor.Person)]
    [InlineData("\"name\":\"keypaste token bundle\"", "token bundle", "token", AuditActor.Terminal, AuditActor.Person)]
    [InlineData("\"name\":\"keypaste run --token\"", "run", "token", AuditActor.Terminal, AuditActor.Agent)]
    [InlineData("\"name\":\"keypaste run\"", "pick_variable_item", "prompt", null, AuditActor.Agent)]
    [InlineData("", "a_tool_no_release_had", "prompt", null, AuditActor.Agent)]
    [InlineData("\"name\":\"keypaste set\"", "terminal_edit", "prompt", AuditActor.Terminal, AuditActor.Terminal)]
    [InlineData("\"name\":\"keypaste app\"", "request_credential", "prompt", AuditActor.Agent, AuditActor.Agent)]
    public void An_earlier_line_that_cannot_tell_stays_where_a_filter_listed_it(string client, string tool, string method, AuditActor? actor, AuditActor listed)
    {
        var entry = Read(Line(client, tool, string.Empty, method, string.Empty));

        Assert.Equal((actor, (AuditActor?)listed), (entry.Actor, entry.ListedUnder));
    }

    /// <summary>A line that records who acted is listed under that party alone, whatever its tool, and under none when this keypaste does not know the kind.</summary>
    [Theory]
    [InlineData("terminal", "share", "share-created", AuditActor.Terminal)]
    [InlineData("person", "share", "share-created", AuditActor.Person)]
    [InlineData("terminal", "pick_variable_item", "prompt", AuditActor.Terminal)]
    [InlineData("a-later-kind", "share", "share-created", null)]
    public void A_line_that_names_its_actor_is_listed_under_that_party_alone(string word, string tool, string method, AuditActor? listed)
    {
        var entry = Read(Line("\"name\":\"keypaste share\"", tool, string.Empty, method, $",\"actor\":\"{word}\""));

        Assert.Equal((listed, listed), (entry.Actor, entry.ListedUnder));
    }

    /// <summary>An earlier change to an agent's rules held the agent as its client's label: it is read as what was changed, and the client's name says who changed it.</summary>
    [Theory]
    [InlineData("keypaste app", "", "rules-changed", "changed and sealed on this computer", AuditActor.Person)]
    [InlineData("keypaste agents", "", "prompt", "changed and sealed on this computer", AuditActor.Terminal)]
    [InlineData("keypaste clients mode", "", "narrowing", "changed", AuditActor.Terminal)]
    [InlineData("keypaste", "\"entry\":\"acme/dev\",\"field\":\"KEY\"", "rules-changed", "the person let claude-code ask again for KEY, which they had denied until the vault locked", AuditActor.Person)]
    [InlineData("keypaste", "\"entry\":\"work/github\",\"field\":\"password\"", "until-locked-ended", "the person ended this agent's access until the vault locks", AuditActor.Person)]
    [InlineData("keypaste", "\"entry\":\"work/github\",\"field\":\"password\"", "until-locked-ended", "the person forgot it on the agent's page; it answered the name KEY", AuditActor.Person)]
    [InlineData("keypaste", "\"entry\":\"work/github\",\"field\":\"password\"", "until-locked-ended", "the vault locked, which ends an Always allow that lasts until the vault locks", AuditActor.Keypaste)]
    [InlineData("keypaste", "\"entry\":\"work/github\",\"field\":\"password\"", "until-locked-ended", "a rule for this agent changed, which ends its Always allows that last until the vault locks", AuditActor.Keypaste)]
    public void An_earlier_change_to_an_agents_rules_names_that_agent_as_changed(string name, string args, string method, string reason, AuditActor actor)
    {
        var entry = Read(Line($"\"name\":\"{name}\",\"version\":\"1.0.2\",\"label\":\"claude-code\"", "access_change", args, method, $",\"reason\":\"{reason}\""));

        Assert.Equal((actor, name, "claude-code"), (entry.Actor, entry.Client, entry.Agent));
    }

    [Fact]
    public void Keypaste_writing_the_rules_file_again_is_its_own_act_on_no_agent()
    {
        var entry = Read(Line("\"name\":\"keypaste\",\"version\":\"1.0.2\"", "access_change", "", "rules-changed", string.Empty));

        Assert.Equal((AuditActor.Keypaste, string.Empty), (entry.Actor, entry.Agent));
    }

    /// <summary>A line that records who acted is believed over every other word in it, and one that names a kind this keypaste does not know is said to be none.</summary>
    [Theory]
    [InlineData("terminal", AuditActor.Terminal)]
    [InlineData("keypaste", AuditActor.Keypaste)]
    [InlineData("a-later-kind", null)]
    public void A_line_that_names_its_actor_is_read_as_it_says(string word, AuditActor? actor)
    {
        var entry = Read(Line("\"name\":\"claude-code\"", "request_credential", "", "prompt", $",\"actor\":\"{word}\""));

        Assert.Equal(actor, entry.Actor);
    }

    /// <summary>Every kind of party has its own word, which reads back as that kind.</summary>
    [Fact]
    public void Every_kind_of_party_reads_back_from_its_word() =>
        Assert.All(Enum.GetValues<AuditActor>(), kind => Assert.Equal(kind, AuditActors.Of(AuditActors.Wire(kind))));

    private static string Line(string client, string tool, string args, string method, string rest) =>
        $"{{\"v\":2,\"ts\":\"2026-12-01T10:00:00.000Z\",\"seq\":1,\"pid\":1,\"client\":{{{client}}},\"tool\":\"{tool}\",\"args\":{{{args}}},\"decision\":\"granted\",\"method\":\"{method}\"{rest}}}";

    private AuditEntry Read(string line)
    {
        var path = Path.Combine(_directory, "audit.jsonl");
        File.WriteAllText(path, line + "\n");
        Assert.True(AuditReader.TryRead(path, out var entries, out var unreadable, out var error), error);
        Assert.Equal(0, unreadable);
        return Assert.Single(entries);
    }
}
