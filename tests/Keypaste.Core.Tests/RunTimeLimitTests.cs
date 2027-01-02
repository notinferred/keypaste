using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>How long a command may run is part of what the person is asked and of what the log keeps.</summary>
[Trait("Level", "Integration")]
public sealed class RunTimeLimitTests : IDisposable
{
    private readonly DecidingOwner _owner = new();

    public void Dispose() => _owner.Dispose();

    [Theory]
    [InlineData(300)]
    [InlineData(null)]
    public async Task The_limit_is_asked_about_and_recorded_or_said_to_be_missing(int? seconds)
    {
        _owner.Person.Says = ApprovalAnswer.ApprovedOnce;

        var reply = await RunAsync(seconds);

        Assert.Equal(AuditMethod.Prompt, reply.Method);
        Assert.Equal(seconds, _owner.Person.Last.TimeLimit?.TotalSeconds);
        var line = _owner.Log.Lines()[^1];
        Assert.Equal(seconds, line.TryGetProperty("time_limit_seconds", out var limit) ? limit.GetInt32() : null);
        Assert.True(AuditReader.TryRead(_owner.Log.Path, out var entries, out _, out var error), error);
        Assert.Equal(seconds, entries.First(entry => entry.Command.Length > 0).TimeLimitSeconds);
    }

    /// <summary>An answer for one limit isn't an answer for another, so a longer run is asked about again.</summary>
    [Fact]
    public async Task Another_limit_is_another_question()
    {
        await RunAsync(60, waits: false);
        var card = await _owner.Person.NextAsync();
        card.Answer(ApprovalAnswer.ApprovedOnce);
        await Eventually.HoldsAsync(() => _owner.Gate.Waiting is null, TimeSpan.FromSeconds(10), "the answer was never taken");

        await RunAsync(600, waits: false);
        var longer = await _owner.Person.NextAsync();

        Assert.Equal((60d, 600d), (card.Question.Ask.TimeLimit?.TotalSeconds, longer.Question.Ask.TimeLimit?.TotalSeconds));
        Assert.False(card.Question.IsSame(longer.Question));
        Assert.Equal(AuditMethod.Prompt, (await RunAsync(60)).Method);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(601)]
    public async Task A_limit_outside_the_bounds_is_refused_unasked(int seconds)
    {
        Assert.Equal(AuditMethod.InvalidRequest, (await RunAsync(seconds)).Method);
        Assert.Equal(0, _owner.Person.Shown);
    }

    [Theory]
    [InlineData("300", 300)]
    [InlineData(null, null)]
    public void The_frame_carries_the_limit_or_nothing(string? sent, int? read)
    {
        Assert.True(ApproverProtocol.TryDecode(Frame(sent), out RunRequest? request));
        Assert.Equal(read, request.TimeoutSeconds);
    }

    [Theory]
    [InlineData("\"300\"")]
    [InlineData("1.5")]
    [InlineData("null")]
    [InlineData("99999999999")]
    public void A_limit_that_is_no_whole_number_makes_the_frame_malformed(string sent) => Assert.False(ApproverProtocol.TryDecode(Frame(sent), out RunRequest? _));

    private static byte[] Frame(string? limit) => System.Text.Encoding.UTF8.GetBytes(
        $$"""{"v":3,"kind":"run","vault":"v","session":"s","program":"npm","command":["npm"],"directory":"/d","project":"api","profile":"dev","reason":"r"{{(limit is null ? "" : $",\"timeout_seconds\":{limit}")}},"exposure":["**"]}""");

    private Task<RunReply> RunAsync(int? seconds, bool waits = true) => _owner.RunAsync("shop", ["STRIPE_KEY"], waits: waits, with: request => request with { TimeoutSeconds = seconds });
}
