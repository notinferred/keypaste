using Keypaste.Core.Audit;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A command's failed giving is shown once, and never at the cost of a mark on one of its lines.</summary>
[Trait("Level", "Unit")]
public sealed class FailedGivingsTests
{
    private static readonly AuditEntry _given = new()
    {
        Line = 1,
        RecordedActor = AuditActor.Terminal,
        NamesActor = true,
        Client = "keypaste get",
        Tool = "request_credential",
        Entry = "work/GitHub",
        Decision = "granted",
        Method = "master-password",
        Reason = "giving to the clipboard",
        Request = "0000000000000001",
        Vault = "0123456789abcdef",
    };

    private static readonly AuditEntry _failed = _given with { Line = 2, Method = "failed", Reason = "giving it failed" };

    [Fact]
    public void A_failed_giving_is_one_line_that_says_so()
    {
        var shown = Assert.Single(FailedGivings.Fold([_given, _failed]));

        Assert.Equal((1, "failed", "giving to the clipboard; giving it failed"), (shown.Line, shown.Method, shown.Reason));
    }

    /// <summary>Folding an unverified line into a verified one would say the chain vouches for it.</summary>
    [Fact]
    public void Lines_marked_differently_stay_apart()
    {
        Assert.Equal([_given, _failed], FailedGivings.Fold([_given, _failed], new HashSet<int> { 2 }));
        Assert.Single(FailedGivings.Fold([_given, _failed], new HashSet<int> { 1, 2 }));
    }

    [Fact]
    public void A_failure_goes_with_the_vault_that_gave_the_value_even_when_a_different_one_took_its_path()
    {
        var failure = _failed with { VaultId = "kept" };
        var moved = _given with { Vault = "old", VaultId = "kept" };
        var other = _given with { VaultId = "another" };
        Assert.Equal("failed", Assert.Single(FailedGivings.Fold([moved, failure])).Method);
        Assert.Equal([other, failure], FailedGivings.Fold([other, failure]));
    }

    [Fact]
    public void Another_requests_line_or_another_vaults_or_a_refusal_is_left_as_it_is()
    {
        AuditEntry[] others = [_failed with { Request = "0000000000000002" }, _failed with { Vault = "fedcba9876543210" }, _failed with { Decision = "denied" }, _failed with { RecordedActor = AuditActor.Agent }];

        Assert.All(others, other => Assert.Equal([_given, other], FailedGivings.Fold([_given, other])));
    }
}
