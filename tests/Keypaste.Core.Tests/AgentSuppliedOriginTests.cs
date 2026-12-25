using System.Text;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Where a value an agent supplied came from: the saved field records it, Details reads it, it stops counting once the value changes,
/// and the audit line names it without the value; a project's variable answers with its reference and ID.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AgentSuppliedOriginTests : IDisposable
{
    private const string _supplied = "rk_test_ORIGIN-SENTINEL-9a1b";
    private static readonly EntryName _stripe = new("work", "stripe");

    private readonly SuppliedValueOwner _owner = new();

    public AgentSuppliedOriginTests() => _owner.Channel.Answer = ApprovalAnswer.ApprovedOnce;

    public void Dispose() => _owner.Dispose();

    [Fact]
    public async Task The_saved_field_records_who_supplied_it_and_when_and_Details_says_to_rotate_it()
    {
        var reply = await _owner.SaveAsync(new SaveRequest { Item = "work/stripe", Field = "STRIPE_KEY", Reason = "new key", Exposure = ["**"], Value = _supplied });

        Assert.Equal((AuditDecision.Granted, "work/stripe"), (reply.Decision, reply.Where));
        Assert.Equal(_supplied, _owner.Reopened(vault => vault.ReadField(_stripe, "STRIPE_KEY")));
        var origin = Assert.Single(_owner.Reopened(vault => vault.FieldOrigins(_stripe)));
        Assert.Equal(("STRIPE_KEY", FieldOrigin.Supplied, "claude-code"), (origin.Field, origin.Kind, origin.By));
        Assert.Equal(DateOnly.FromDateTime(_owner.Clock.GetLocalNow().DateTime), origin.On);
        Assert.StartsWith("Supplied by claude-code on ", origin.Shown, StringComparison.Ordinal);
        Assert.EndsWith("; rotate it", origin.Shown, StringComparison.Ordinal);
    }

    /// <summary>S-0024: two items of the stage sharing a folder and title stopped every new value an agent saved there.</summary>
    [Fact]
    public async Task Two_items_sharing_a_name_never_stop_a_save_to_their_stage()
    {
        foreach (var user in new[] { "alice", "bob" })
        {
            _owner.Vault.AddEntry(new VaultEntry { GroupPath = "env/acme", Title = "Mail", Username = user });
            var item = _owner.Vault.ReadEntries().Single(entry => entry.Username == user);
            _owner.Vault.AddTag(EntryName.Of(item) with { Uuid = item.Uuid }, "env:acme:dev");
        }

        _owner.Vault.Save();

        var reply = await _owner.SaveAsync(new SaveRequest { Project = "acme", Environment = "dev", Key = "STRIPE_KEY", Reason = "new key", Exposure = ["**"], Value = _supplied });

        Assert.Equal(AuditDecision.Granted, reply.Decision);
        Assert.DoesNotContain(_owner.Channel.SuppliedPrompts[^1].Targets, target => target.Title == "Mail");
        Assert.Equal(_supplied, _owner.Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme", "STRIPE_KEY"), "STRIPE_KEY")));
    }

    [Fact]
    public async Task The_origin_stops_counting_once_the_value_changes_here_or_in_another_app()
    {
        await _owner.SaveAsync(new SaveRequest { Item = "work/stripe", Field = "STRIPE_KEY", Reason = "new key", Exposure = ["**"], Value = _supplied });
        Assert.Single(_owner.Vault.FieldOrigins(_stripe));

        Assert.True(_owner.Vault.SetFields(_stripe, [new FieldWrite("STRIPE_KEY", "rotated-by-the-person")]));
        _owner.Vault.Save();

        Assert.Empty(_owner.Vault.FieldOrigins(_stripe));
        Assert.Empty(_owner.Reopened(vault => vault.FieldOrigins(_stripe)));
    }

    [Fact]
    public async Task A_value_the_agent_supplied_is_marked_apart_from_one_the_person_typed_for_it()
    {
        await _owner.SaveAsync(new SaveRequest { Item = "work/stripe", Field = "STRIPE_KEY", Reason = "new key", Exposure = ["**"], Value = _supplied });

        Assert.Null(_owner.Vault.TypedFor(_stripe, "STRIPE_KEY"));
        Assert.Single(_owner.Vault.FieldOrigins(_stripe));
    }

    [Fact]
    public async Task Replacing_a_value_an_agent_supplied_names_who_supplied_it_and_when()
    {
        await _owner.SaveAsync(new SaveRequest { Item = "work/stripe", Field = "STRIPE_KEY", Reason = "new key", Exposure = ["**"], Value = _supplied });
        _owner.Channel.AnswerSupplied = _ => (0, true);
        _owner.Clock.Advance(TimeSpan.FromMinutes(2));

        await _owner.SaveAsync(new SaveRequest { Item = "work/stripe", Field = "STRIPE_KEY", Reason = "another key", Exposure = ["**"], Value = "rk_test_SECOND" });

        var target = _owner.Channel.SuppliedPrompts[^1].Targets[0];
        Assert.True(target.Replaces);
        Assert.Equal([false, true], _owner.Log.Lines().Select(line => line.GetProperty("reason").GetString()!.EndsWith(RequestRecords.InPlaceOfAnother, StringComparison.Ordinal)));
        Assert.Equal($"supplied by claude-code on {DateOnly.FromDateTime(_owner.Clock.GetLocalNow().DateTime).ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}", target.Changed);
    }

    [Fact]
    public async Task The_audit_line_names_the_origin_and_never_the_value()
    {
        await _owner.SaveAsync(new SaveRequest { Item = "work/stripe", Field = "STRIPE_KEY", Reason = "new key", Exposure = ["**"], Value = _supplied });

        var line = Assert.Single(_owner.Log.Lines());
        Assert.Equal("request_save", line.GetProperty("tool").GetString());
        Assert.Equal("supplied by claude-code; a model has seen it", line.GetProperty("origin").GetString());
        Assert.DoesNotContain(_supplied, _owner.Log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_variable_answers_with_its_reference_and_ID_and_no_reply_carries_the_value()
    {
        var reply = await _owner.SaveAsync(new SaveRequest { Project = "acme-api", Environment = "dev", Key = "STRIPE_KEY", Reason = "new key", Exposure = ["**"], Value = _supplied });

        Assert.Equal(AuditDecision.Granted, reply.Decision);
        Assert.StartsWith("kp://acme-api/STRIPE_KEY?id=", reply.Reference, StringComparison.Ordinal);
        Assert.Equal(_supplied, _owner.Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme-api", "STRIPE_KEY"), "STRIPE_KEY")));
        Assert.Single(_owner.Reopened(vault => vault.FieldOrigins(EnvStore.VariableItem("acme-api", "STRIPE_KEY"))));

        var frame = Encoding.UTF8.GetString(ApproverProtocol.Encode(reply));
        Assert.DoesNotContain(_supplied, frame, StringComparison.Ordinal);
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out SaveReply? decoded));
        Assert.Equal(reply.Reference, decoded.Reference);
    }

    [Fact]
    public void A_supplied_value_crosses_the_wire_toward_the_owner_and_its_request_never_prints_it()
    {
        var request = new SaveRequest { Item = "work/stripe", Field = "STRIPE_KEY", Reason = "why", Exposure = ["**"], Value = _supplied, Vault = "/v", Session = "s" };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out SaveRequest? decoded));
        Assert.Equal(_supplied, decoded.Value);
        Assert.DoesNotContain(_supplied, request.ToString(), StringComparison.Ordinal);
        Assert.True(new SaveRequest { Item = "a/b", Field = "password", Reason = "r", Exposure = [] }.Value is null);
    }
}
