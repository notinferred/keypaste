using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Online;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>What becomes of a share link when its vault is locked, reloaded or merged while the service still answers.</summary>
/// <remarks>Alone, because the service's address is the whole process's.</remarks>
[Collection(nameof(SaveGateHeld))]
[Trait("Level", "Integration")]
public sealed class ShareWhileTheServiceAnswersTests : IDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(20);
    private static readonly EntryName _example = new(string.Empty, "example");

    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly FakeShareServer _server;
    private readonly LoopbackShareServer _service;

    public ShareWhileTheServiceAnswersTests()
    {
        _server = new FakeShareServer { Now = _clock.GetUtcNow() };
        _service = new LoopbackShareServer(_server);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _service.Dispose();
        _server.Dispose();
        _fixture.Dispose();
    }

    /// <summary>The lock closes the window that made the link, and the link its vault can no longer record is still withdrawn.</summary>
    [Fact]
    public async Task A_link_answered_after_the_lock_closed_the_window_is_withdrawn_and_named()
    {
        using var session = Opened();
        List<DroppedEdit> lost = [];
        session.NotSavedAtLock += (_, edit) => lost.Add(edit);
        var clipboard = new Clipboard.FakeClipboard();
        using var shell = Shell(session, clipboard);
        var sheet = shell.Share!;

        await LockWhileAnsweringAsync(session, shell, () => sheet.CreateCommand.ExecuteAsync(null));

        Assert.Empty(_server.Shares);
        Assert.Equal("shared links", Assert.Single(lost).Item);
        Assert.Null(sheet.Link);
        Assert.Equal(0, clipboard.SetCount);
        Assert.Empty(InTheFile());
    }

    /// <summary>A sheet still open copies its link and holds its passphrase; one the person closed copies and holds nothing, and its link is recorded all the same.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_a_sheet_still_open_takes_the_link_it_asked_for(bool closes)
    {
        using var session = Opened();
        var clipboard = new Clipboard.FakeClipboard();
        using var shell = Shell(session, clipboard);
        var sheet = shell.Share!;
        sheet.PassphraseChoice = SharePassphraseChoice.Generated;
        var (acting, answer) = await AskedAsync(() => CreatedAsync(sheet));

        if (closes)
        {
            sheet.CancelCommand.Execute(null);
            Assert.Null(shell.Share);
        }

        clipboard.ReplaceExternally("copied since");
        answer();
        await acting.WaitAsync(_wait, Token);

        Assert.Equal(Assert.Single(_server.Shares).Key, Assert.Single(InTheFile()).Id);
        Assert.Null(sheet.Error);
        Assert.Equal(closes ? "copied since" : sheet.Link, clipboard.Content);
        Assert.Equal(closes, sheet.Link is null);
        Assert.Equal(!closes, sheet.MadePassphrase.HasValue);
        Assert.False(sheet.Passphrase.HasValue);
    }

    /// <summary>A refusal that comes after the person closed the sheet changes nothing in it.</summary>
    [Fact]
    public async Task A_refusal_answered_after_its_sheet_closed_says_nothing_in_it()
    {
        using var session = Opened();
        using var shell = Shell(session, new Clipboard.FakeClipboard());
        var sheet = shell.Share!;
        _server.Answer = _ => FakeShareServer.Json(System.Net.HttpStatusCode.TooManyRequests, "{\"error\":\"quota\"}");
        var (acting, answer) = await AskedAsync(() => CreatedAsync(sheet));

        sheet.CancelCommand.Execute(null);
        answer();
        await acting.WaitAsync(_wait, Token);

        Assert.Null(sheet.Error);
        Assert.False(sheet.IsUnavailable);
    }

    private static async Task<bool> CreatedAsync(SharingViewModel sheet)
    {
        await sheet.CreateCommand.ExecuteAsync(null);
        return true;
    }

    /// <summary>A link ended as the vault locks no longer opens; its record stays in the file, which the lock says was not changed.</summary>
    [Fact]
    public async Task A_revoke_answered_after_the_lock_closed_the_window_ends_the_link()
    {
        using var session = Opened();
        List<DroppedEdit> lost = [];
        session.NotSavedAtLock += (_, edit) => lost.Add(edit);
        using var shell = Shell(session, new Clipboard.FakeClipboard());
        var sheet = shell.Share!;
        await sheet.CreateCommand.ExecuteAsync(null).WaitAsync(_wait, Token);
        await sheet.RefreshCommand.ExecuteAsync(null).WaitAsync(_wait, Token);
        sheet.Selected = Assert.Single(sheet.Rows);

        await LockWhileAnsweringAsync(session, shell, () => sheet.RevokeCommand.ExecuteAsync(null));

        Assert.Empty(_server.Shares);
        Assert.Equal("shared links", Assert.Single(lost).Item);
        Assert.Single(InTheFile());
    }

    /// <summary>A terminal gets the link it asked for, which the vault open by then records.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_terminals_link_answered_after_a_reload_or_a_merge_is_handed_over_and_recorded(bool merges)
    {
        using var authority = Serving();
        var session = authority.Session;
        await using var terminal = await TerminalAsync(authority);
        var (asking, answer) = await AskedAsync(() => terminal.ShareAsync());
        Replace(session, merges);
        answer();
        var reply = await asking.WaitAsync(_wait, Token);

        Assert.True(reply!.Done is not null, reply.Reason);
        var made = Assert.Single(_server.Shares);
        Assert.True(reply!.Done is { Handover: not null }, reply.Reason);
        Assert.Equal(made.Key, Assert.Single(reply.Done.Names));
        Assert.Equal(made.Value.RevokeSha256, FakeShareServer.Sha256(reply.Done.Handover.RevokeToken!));
        Assert.Equal(made.Key, Assert.Single(new ShareStore(session.Unlocked!).List()).Id);
        Assert.Equal(made.Key, Assert.Single(InTheFile()).Id);
    }

    /// <summary>A lock hands a terminal no link, whether it comes before the link's record is saved or while it is, and says what became of it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_terminals_link_answered_after_a_lock_is_ended_and_the_terminal_is_told(bool saving)
    {
        using var authority = Serving();
        var session = authority.Session;
        await using var terminal = await TerminalAsync(authority);
        Task locking = Task.CompletedTask;

        void Lock()
        {
            locking = Task.Run(() => session.LockAsync(VaultLockReason.Manual), Token);
            Eventually.Holds(() => !session.IsUnlocked, _wait, "the vault stayed open");
        }

        var (asking, answer) = await AskedAsync(() => terminal.ShareAsync());

        if (saving)
        {
            session.Unlocked!.WhileWriting = _ => Lock();
        }
        else
        {
            Lock();
        }

        answer();
        var reply = await asking.WaitAsync(_wait, Token);
        await locking.WaitAsync(_wait, Token);
        await session.LockFinished.WaitAsync(_wait, Token);

        Assert.Null(reply!.Done);
        Assert.Contains(saving ? "so the link was ended" : "so the link was withdrawn", reply.Reason, StringComparison.Ordinal);
        Assert.Empty(_server.Shares);
        Assert.Equal(saving ? 1 : 0, InTheFile().Count);
    }

    private AppAuthority Serving()
    {
#pragma warning disable CA2000 // The authority owns the session, as at launch.
        var authority = new AppAuthority(NewSession(), null, () => new Allows());
#pragma warning restore CA2000
        Unlock(authority.Session);
        return authority;
    }

    private async Task<Terminal> TerminalAsync(AppAuthority authority)
    {
        var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _wait, Token);
        var attached = await client!.AttachAsync(new AttachRequest(_fixture.Path_), Token);
        return new Terminal(client, _fixture.Path_, attached!.Session!);
    }

    private void Replace(AppVaultSession session, bool merges)
    {
        var before = session.Unlocked;

        if (merges)
        {
            using (var elsewhere = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
            {
                elsewhere.AddEntry(new VaultEntry { Title = "from elsewhere", Password = "x" });
                elsewhere.Save();
            }

            session.Merge();
        }
        else
        {
            Assert.Equal(ReloadOutcome.Reloaded, session.Reload().Outcome);
        }

        Assert.NotSame(before, session.Unlocked);

        // The copy before stays open for a moment for whoever still reads it, and is closed by the time the service answers.
        _clock.Advance(VaultReads.FinishWithin);
    }

    private async Task LockWhileAnsweringAsync(AppVaultSession session, ShellViewModel shell, Func<Task> act)
    {
        var (acting, answer) = await AskedAsync(async () =>
        {
            await act();
            return true;
        });

        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        shell.Dispose();
        answer();

        await acting.WaitAsync(_wait, Token);
        await session.LockFinished.WaitAsync(_wait, Token);
    }

    /// <summary>Asks the service, and returns once it has the request, with what lets it answer.</summary>
    private async Task<(Task<T> Asking, Action Answer)> AskedAsync<T>(Func<Task<T>> ask)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.OnRequest = _ =>
        {
            _server.OnRequest = null;
            reached.SetResult();
        };
        _server.Held = answered.Task;
        var asking = ask();
        await reached.Task.WaitAsync(_wait, Token);
        return (asking, answered.SetResult);
    }

    private IReadOnlyList<ShareInfo> InTheFile()
    {
        using var file = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        return new ShareStore(file).List();
    }

    private ShellViewModel Shell(AppVaultSession session, Clipboard.FakeClipboard clipboard)
    {
        var shell = new ShellViewModel(session, _fixture.Home, authority: null, clipboard: clipboard, clock: _clock);
        shell.OpenShare(_example);
        return shell;
    }

    private AppVaultSession NewSession() => new(CheapKeyDerivation.Policy, _clock, home: _fixture.Home);

    private AppVaultSession Opened()
    {
        var session = NewSession();
        Unlock(session);
        return session;
    }

    private void Unlock(AppVaultSession session)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(_fixture.Path_, master.Value));
    }

    /// <summary>A terminal attached to the open vault.</summary>
    private sealed class Terminal(ApproverClient client, string vault, string session) : IAsyncDisposable
    {
        internal Task<EditReply?> ShareAsync() => client.EditAsync(
            new EditRequest(new CreateShare("example", "password", 3600, 1, ShareSeal.None, null, null)) { Vault = vault, Session = session }, Token).AsTask();

        public ValueTask DisposeAsync() => client.DisposeAsync();
    }

    private sealed class Allows : IApprovalChannel
    {
        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) => ValueTask.FromResult(new CardAnswer(ApprovalAnswer.NoChannel));

        public ValueTask<ApprovalAnswer> AskAsync(TerminalEditPrompt prompt, CancellationToken cancellationToken) => ValueTask.FromResult(ApprovalAnswer.ApprovedOnce);
    }
}
