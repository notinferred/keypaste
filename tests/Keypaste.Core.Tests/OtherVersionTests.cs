using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Keypaste.Core.Ownership;
using Keypaste.Infrastructure;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A program and the app that speak different wire versions still refuse each other, and say which of them to update or start again.</summary>
[Trait("Level", "Integration")]
public sealed class OtherVersionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("""{"kind":"attach","vault":"/v.kdbx","client_name":"claude-code","client_label":"claude-code"}""", "claude-code still uses an older keypaste; restart it to go on")]
    [InlineData("""{"kind":"attach","vault":"/v.kdbx","client_name":"my tool"}""", "my tool still uses an older keypaste; restart it to go on")]
    [InlineData("""{"kind":"attach","vault":"/v.kdbx","browser":"chrome-extension://a/"}""", "the browser still uses an older keypaste; restart it to go on")]
    [InlineData("""{"kind":"attach","vault":"/v.kdbx"}""", "this keypaste command is older than the app; update it to go on")]
    public async Task An_older_program_is_refused_in_its_own_version_and_told_to_restart_or_update(string request, string reason)
    {
        var handler = new NeverAsked();
        var reply = await AskAsync(handler, ApproverFrame.Versioned(request, ApproverWire.Version - 1));

        Assert.Equal((ApproverWire.Version - 1, "attach", (int)AuditMethod.Failed, reason, "caller"), Read(reply));
        Assert.False(reply!.RootElement.TryGetProperty("session", out _));
        Assert.Equal(0, handler.Asked);
    }

    [Fact]
    public async Task A_newer_program_is_told_the_app_is_the_older_one()
    {
        var handler = new NeverAsked();
        var reply = await AskAsync(handler, ApproverFrame.Versioned("""{"kind":"attach","vault":"/v.kdbx","client_name":"x","later":{"a":1}}""", ApproverWire.Version + 4));

        Assert.Equal((ApproverWire.Version + 4, "attach", (int)AuditMethod.Failed, OlderSides.App, "app"), Read(reply));
        Assert.Equal(0, handler.Asked);
    }

    /// <summary>Only a request to attach is answered across versions: a request for a value, or a frame that asks nothing, ends the connection as before.</summary>
    [Theory]
    [InlineData("""{"kind":"credential","vault":"/v.kdbx","session":"s","entry":"a","field":"password","reason":"r"}""")]
    [InlineData("""{"kind":"names","vault":"/v.kdbx","session":"s"}""")]
    [InlineData("""{"kind":"attach"}""")]
    public async Task Nothing_else_of_another_version_is_answered(string request)
    {
        var handler = new NeverAsked();
        Assert.Null(await AskAsync(handler, ApproverFrame.Versioned(request, ApproverWire.Version - 1)));
        Assert.Equal(0, handler.Asked);
    }

    [Theory]
    [InlineData(1, "this AI tool still uses an older keypaste; restart it to go on", OlderSide.Caller)]
    [InlineData(-1, OlderSides.App, OlderSide.App)]
    public void An_answer_in_another_version_says_which_side_is_older(int apart, string reason, OlderSide older)
    {
        var frame = ApproverFrame.Versioned("""{"kind":"attach","session":"one","reason":""}""", ApproverWire.Version + apart);
        var reply = ApproverProtocol.FromOtherVersion(frame, new AttachRequest("/v.kdbx") { Client = new AttachClient("claude-code", "2", "claude-code") });

        Assert.Equal((false, null, reason, older), (reply!.Attached, reply.Session, reply.Reason, reply.Older));
    }

    [Fact]
    public void The_side_an_app_names_is_read_and_an_unknown_one_is_left_aside()
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"attach","method":12,"reason":"x","older":"caller"}"""), out AttachReply? reply));
        Assert.Equal(OlderSide.Caller, reply.Older);
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"attach","method":12,"reason":"x","older":"both"}"""), out reply));
        Assert.Null(reply.Older);
    }

    /// <summary>What a later app takes or decides beyond this version is left aside, so nothing is asked of it that isn't known here.</summary>
    [Fact]
    public void Only_the_features_and_edits_known_here_are_read_of_a_later_app()
    {
        var many = string.Join(',', Enumerable.Range(0, 200).Select(at => $"\"later-{at}\""));
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned($$"""{"kind":"attach","session":"s","reason":"","browser_features":[{{many}},"fill"],"edits":[{{many}},"set","set"]}"""), out AttachReply? reply));
        Assert.Equal([BrowserFeatures.Fill], reply.BrowserFeatures);
        Assert.Equal(["set"], reply.Edits);
    }

    /// <summary>A request or answer of keypaste 1.0.2 or a later one is not read as one of this version.</summary>
    [Theory]
    [InlineData(ApproverWire.Version - 1)]
    [InlineData(ApproverWire.Version + 1)]
    public void An_attach_of_another_wire_version_is_not_read(int version)
    {
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"attach","vault":"/v.kdbx"}""", version), out AttachRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"attach","session":"one","reason":""}""", version), out AttachReply? _));
    }

    /// <summary>A later app that decides more for a browser is still attached to; what this version doesn't know is left aside.</summary>
    [Fact]
    public void An_app_that_names_many_more_browser_features_is_attached_to()
    {
        var features = string.Join(',', Enumerable.Range(0, 20).Select(number => $"\"later-{number}\""));
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned($$"""{"kind":"attach","session":"one","reason":"","browser_features":["fill",{{features}}]}"""), out AttachReply? _));
    }

    private static (int, string?, int, string?, string?) Read(JsonDocument? reply)
    {
        var root = reply!.RootElement;
        return (root.GetProperty("v").GetInt32(), root.GetProperty("kind").GetString(), root.GetProperty("method").GetInt32(), root.GetProperty("reason").GetString(), root.GetProperty("older").GetString());
    }

    private static async Task<JsonDocument?> AskAsync(IApproverHandler handler, byte[] frame)
    {
        var name = ServedOwner.NewPipeName();
        using var listener = new ApproverListener(name, handler, PipeCaller.Identify);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var running = listener.RunAsync(stop.Token);

        await using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await pipe.ConnectAsync(Token);
            using var framer = new MessageFramer(pipe, ownsStream: false);
            await framer.WriteAsync(frame, Token);

            try
            {
                return await framer.ReadAsync(Token) is { } reply ? JsonDocument.Parse(Encoding.UTF8.GetString(reply)) : null;
            }
            catch (IOException)
            {
                return null;
            }
            finally
            {
                await stop.CancelAsync();
                await running.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }
    }

    private sealed class NeverAsked : IApproverHandler
    {
        private int _asked;

        internal int Asked => _asked;

        public ValueTask<AttachReply> AttachAsync(AttachRequest request, string connectionId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _asked);
            return ValueTask.FromResult(AttachReply.To("one"));
        }

        public ValueTask<NamesReply> ListAsync(NamesRequest request, string connectionId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _asked);
            return ValueTask.FromResult(new NamesReply(false, [], string.Empty, true));
        }

        public ValueTask<CredentialReply> RequestAsync(CredentialRequest request, string connectionId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _asked);
            throw new InvalidOperationException("asked for a value");
        }

        public void Disconnected(string connectionId)
        {
        }
    }
}
