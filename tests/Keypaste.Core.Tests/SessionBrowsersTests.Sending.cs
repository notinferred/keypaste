using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Keypaste.Core.Activity;
using Keypaste.Core.Audit;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a browser is given leaves through the one path: recorded, then checked again as its reply is sent.</summary>
public sealed partial class SessionBrowsersTests
{
    private const string _password = "s3cret-never-sent";

    /// <summary>A lock or a reload that comes once the fill or the code is in the log sends none of it, and the log says so under the same request.</summary>
    [Theory]
    [InlineData("fill", false)]
    [InlineData("fill", true)]
    [InlineData("code", false)]
    [InlineData("code", true)]
    public async Task A_withdrawal_after_the_line_sends_nothing_and_the_log_says_so(string act, bool reload)
    {
        var github = AddLoginWithCode();
        await using var owner = Owner.Start(this);
        await PairedAsync(owner, "laptop");
        using var raw = await RawAsync(owner);
        OnNextLine(() => Withdraw(_lifetime, reload));

        var sent = await raw.AskAsync(act == "fill" ? ApproverProtocol.Encode(Release("https://github.com/", github)) : ApproverProtocol.Encode(Code("https://github.com/", github)));

        AssertHoldsNothing(sent);
        Assert.Equal(reload ? BrowserOutcome.Refused : BrowserOutcome.Locked, OutcomeOf(sent, act));
        AssertStopped(act, reload ? "vault-changed" : "vault-locked");
        Assert.Null(LastUseOf(github));
    }

    /// <summary>A login another open vault holds is stopped by that vault's lock, and by the lock of the vault its request came through.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_fill_from_another_vault_is_stopped_by_either_vaults_withdrawal(bool its, bool reload)
    {
        using var other = new SecondVault(this, "acme");
        var acme = other.AddLogin("GitHub", "dana@acme", _password, "https://github.com");
        await using var owner = Owner.Start(this, () => [new PairingVault(_vault, edit => Write(_lifetime, edit)), other.Pairing]);
        other.Serve(owner);
        await PairedAsync(owner, "laptop");
        using var raw = await RawAsync(owner);
        OnNextLine(() => Withdraw(its ? other.Lifetime : _lifetime, reload));

        var sent = await raw.AskAsync(ApproverProtocol.Encode(Release("https://github.com/", acme)));

        AssertHoldsNothing(sent);
        Assert.Equal(reload ? BrowserOutcome.Refused : BrowserOutcome.Locked, OutcomeOf(sent, "fill"));
        AssertStopped("fill", reload ? "vault-changed" : "vault-locked");
    }

    /// <summary>A pick that filled nothing leaves nothing for the next click to continue, whether it was stopped or could not be recorded.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_pick_that_filled_nothing_is_not_continued(bool recorded)
    {
        var github = AddLoginWithCode();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var pick = Release("https://github.com/", github) with { Fill = BrowserFill.Username };
        BrowserFillReply? picked;

        if (recorded)
        {
            OnNextLine(() => _lifetime.Withdraw());
            picked = await link.ReleaseAsync(pick, Token);
        }
        else
        {
            using var held = new FileStream(_log.Path + ".lock", FileMode.Create, FileAccess.Write, FileShare.None);
            picked = await link.ReleaseAsync(pick, Token);
            Assert.NotEmpty(held.Name);
        }

        var next = await link.ReleaseAsync(pick with { Fill = BrowserFill.Password, Continued = true }, Token);

        Assert.Equal((BrowserOutcome.Refused, 0), (picked!.Outcome, picked.Logins.Count));
        Assert.Equal((BrowserOutcome.Refused, 0), (next!.Outcome, next.Logins.Count));
        Assert.Contains("left to continue", next.Reason, StringComparison.Ordinal);
    }

    /// <summary>A login too large for one reply is refused whole before the log says it was given.</summary>
    [Fact]
    public async Task A_login_too_large_for_one_reply_is_refused_and_never_logged_as_given()
    {
        var github = AddLogin("web", "GitHub", "dana", new string('x', 70 * 1024), "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var fill = await link.ReleaseAsync(Release("https://github.com/", github), Token);

        Assert.Equal((BrowserOutcome.Refused, "the login would not fit one reply", 0), (fill!.Outcome, fill.Reason, fill.Logins.Count));
        var line = _log.Lines()[^1];
        Assert.Equal(("denied", "undeliverable"), (line.GetProperty("decision").GetString(), line.GetProperty("method").GetString()));
        Assert.DoesNotContain(_log.Lines(), each => each.GetProperty("decision").GetString() == "granted" && each.GetProperty("args").TryGetProperty("field", out var field) && field.GetString() == "fill");
    }

    /// <summary>A password made for a page is kept before it is sent, and a lock by then sends none of it.</summary>
    [Fact]
    public async Task A_lock_after_a_generated_passwords_line_sends_nothing_and_the_log_says_so()
    {
        await using var owner = Owner.Start(this);
        await PairedAsync(owner, "laptop");
        using var raw = await RawAsync(owner);
        OnNextLine(_lifetime.End);

        var sent = await raw.AskAsync(ApproverProtocol.Encode(Generate("https://shop.example/")));

        Assert.True(ApproverProtocol.TryDecode(sent, out BrowserGenerateReply? reply));
        Assert.Equal((BrowserOutcome.Locked, string.Empty, string.Empty), (reply.Outcome, reply.Password, reply.Generated));
        Assert.Single(_vault.ReadGeneratorHistory());
        AssertStopped("generate", "vault-locked");
    }

    /// <summary>Keeping a generated password can merge another program's save, which is no reason to keep it from the page.</summary>
    [Fact]
    public async Task A_generated_password_whose_own_save_merges_another_programs_is_sent()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        OnNextLine(() => _lifetime.Withdraw(SessionWithdrawal.Merge));

        var made = await link.GenerateAsync(Generate("https://shop.example/"), Token);

        Assert.Equal(BrowserOutcome.Done, made!.Outcome);
        Assert.NotEmpty(made.Password);
    }

    private static void Withdraw(SessionLifetime lifetime, bool reload)
    {
        if (reload)
        {
            lifetime.Withdraw();
        }
        else
        {
            lifetime.End();
        }
    }

    /// <summary>Acts once, as the next line has been written and before its reply is.</summary>
    private void OnNextLine(Action act)
    {
        _log.Log.AppendFinished += Once;

        void Once(string? failure)
        {
            _log.Log.AppendFinished -= Once;
            act();
        }
    }

    private string AddLoginWithCode()
    {
        var github = AddLogin("web", "GitHub", "dana", _password, "https://github.com");
        _vault.SetTotp(_vault.EntryNameOf(github.ToUpperInvariant())!, _base32Secret);
        _vault.Save();
        return github;
    }

    private static void AssertHoldsNothing(byte[] sent)
    {
        var text = Encoding.UTF8.GetString(sent);
        Assert.DoesNotContain(_password, text, StringComparison.Ordinal);
        Assert.DoesNotMatch("[0-9]{6}", text);
    }

    private static BrowserOutcome OutcomeOf(byte[] sent, string act)
    {
        if (act == "fill")
        {
            Assert.True(ApproverProtocol.TryDecode(sent, out BrowserFillReply? fill));
            return fill.Outcome;
        }

        Assert.True(ApproverProtocol.TryDecode(sent, out BrowserCodeReply? code));
        return code.Outcome;
    }

    /// <summary>The log's last two lines are one request's: granted, then denied before it was sent, about the same item in the same vault.</summary>
    private void AssertStopped(string act, string method)
    {
        var lines = _log.Lines()[^2..];
        Assert.Equal([("granted", act), ("denied", act)], lines.Select(line => (line.GetProperty("decision").GetString(), line.GetProperty("args").GetProperty("field").GetString())));
        Assert.Equal(method, lines[1].GetProperty("method").GetString());
        Assert.Contains("before this was sent, on https://", lines[1].GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Equal(Named(lines[0]), Named(lines[1]));

        static (string?, string?, string?, string?) Named(JsonElement line) => (
            line.GetProperty("request").GetString(),
            line.GetProperty("vault").GetString(),
            line.GetProperty("args").TryGetProperty("item", out var item) ? item.GetString() : null,
            line.GetProperty("caller").GetProperty("path").GetString());
    }

    private DateTimeOffset? LastUseOf(string item)
    {
        Assert.True(AuditReader.TryRead(_log.Path, out var entries, out _, out var error), error);
        return EntryActivity.Fold(entries, VaultIdentity.Of(_directory, VaultPath).Key).LastUseOf(item.ToUpperInvariant());
    }

    /// <summary>A checked browser's connection whose replies a test reads as the bytes that were sent.</summary>
    private async Task<RawBrowser> RawAsync(Owner owner)
    {
        var raw = new RawBrowser(owner.PipeName);
        await raw.AskAsync(ApproverProtocol.Encode(new AttachRequest(VaultPath) { Browser = BrowserIdentity.ChromeWebStore.Caller }));
        Assert.True(ApproverProtocol.TryDecode(await raw.AskAsync(ApproverProtocol.Encode(Check("laptop", _key))), out BrowserReply? check));
        Assert.Equal(BrowserOutcome.Done, check.Outcome);
        return raw;
    }

    private sealed class RawBrowser : IDisposable
    {
        private readonly NamedPipeClientStream _pipe;
        private readonly MessageFramer _framer;

        internal RawBrowser(string pipeName)
        {
            _pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            _framer = new MessageFramer(_pipe, ownsStream: false);
        }

        internal async Task<byte[]> AskAsync(byte[] request)
        {
            if (!_pipe.IsConnected)
            {
                await _pipe.ConnectAsync(Token);
            }

            await _framer.WriteAsync(request, Token);

            while (true)
            {
                var frame = await _framer.ReadAsync(Token);
                Assert.NotNull(frame);

                if (!ApproverProtocol.TryDecodeWaiting(frame, out _))
                {
                    return frame;
                }
            }
        }

        public void Dispose()
        {
            _framer.Dispose();
            _pipe.Dispose();
        }
    }
}
