using Keypaste.Core.Approval;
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
        { "\"name\":\"keypaste share\"", "share", "\"entry\":\"work/github\",\"field\":\"password\"", "share-created", "", AuditActor.Person },
        { "\"name\":\"keypaste share\"", "share", "\"entry\":\"work/github\",\"field\":\"password\"", "share-revoked", "", AuditActor.Person },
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

    /// <summary>An earlier change to an agent's rules held the agent as its client's label: it is read as what was changed, and the client's name says who changed it.</summary>
    [Theory]
    [InlineData("keypaste app", "", "rules-changed", "changed and sealed on this computer", AuditActor.Person)]
    [InlineData("keypaste agents", "", "prompt", "changed and sealed on this computer", AuditActor.Terminal)]
    [InlineData("keypaste clients mode", "", "narrowing", "changed", AuditActor.Terminal)]
    [InlineData("keypaste", "\"entry\":\"acme/dev\",\"field\":\"KEY\"", "rules-changed", "the person let claude-code ask again for KEY, which they had denied until the vault locked", AuditActor.Person)]
    [InlineData("keypaste", "\"entry\":\"work/github\",\"field\":\"password\"", "until-locked-ended", UntilLockedAnswers.EndedByPerson, AuditActor.Person)]
    [InlineData("keypaste", "\"entry\":\"work/github\",\"field\":\"password\"", "until-locked-ended", UntilLockedAnswers.EndedByForget + "; it answered the name KEY", AuditActor.Person)]
    [InlineData("keypaste", "\"entry\":\"work/github\",\"field\":\"password\"", "until-locked-ended", UntilLockedAnswers.EndedAtLock, AuditActor.Keypaste)]
    [InlineData("keypaste", "\"entry\":\"work/github\",\"field\":\"password\"", "until-locked-ended", UntilLockedAnswers.EndedByRuleChange, AuditActor.Keypaste)]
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
