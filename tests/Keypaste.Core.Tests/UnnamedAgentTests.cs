using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>An AI tool set up without a name gets what all agents get, within what its own setup line shows; a named one is held to the person's sentences alone.</summary>
[Trait("Level", "Unit")]
public sealed class UnnamedAgentTests : IDisposable
{
    private readonly ApproverFixture _fixture = new();

    public UnnamedAgentTests()
    {
        _fixture.Rules.Rules = TestRules.Open;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
    }

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData(null, "env/**", false)]
    [InlineData(null, "tag:env:billing", false)]
    [InlineData(null, "**", true)]
    [InlineData(null, EntryExposure.DefaultGlob, true)]
    [InlineData(null, null, true)]
    [InlineData(ApproverFixture.Agent, "env/**", true)]
    public async Task Only_a_line_that_shows_less_limits_a_tool_without_a_name(string? label, string? pattern, bool isSeen)
    {
        IReadOnlyList<string> line = pattern is null ? [] : [pattern];

        var listed = await _fixture.Handler.ListAsync(new NamesRequest(line) { ClientLabel = label }, "conn-1", TestContext.Current.CancellationToken);
        var found = await _fixture.Handler.FindAsync(new FindRequest(line, "bank", null, null, null) { ClientLabel = label }, "conn-1", TestContext.Current.CancellationToken);
        var asked = await _fixture.Handler.RequestAsync(Bank(line, label), "conn-1", TestContext.Current.CancellationToken);

        Assert.Equal(isSeen, listed.Names.Any(entry => entry.Name.Title == "bank"));
        Assert.Equal(isSeen, found.Found.Count > 0);
        Assert.Equal(isSeen ? AuditMethod.Prompt : AuditMethod.OutOfScope, asked.Method);
        Assert.Equal(isSeen ? 1 : 0, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task Its_line_shows_nothing_that_all_agents_may_not_see()
    {
        _fixture.Rules.Rules = TestRules.Open.Viewing("env/**");

        Assert.Equal(AuditMethod.OutOfScope, (await _fixture.Handler.RequestAsync(Bank(["personal/**"], null), "conn-1", TestContext.Current.CancellationToken)).Method);
    }

    private static CredentialRequest Bank(IReadOnlyList<string> line, string? label) => new()
    {
        Entry = "personal/bank",
        Field = "password",
        Reason = "deploy billing to staging",
        Exposure = line,
        ClientName = "claude-code",
        ClientLabel = label,
    };
}
