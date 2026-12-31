using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The app's session answers agents from the vault as last saved: an edit made on a screen is the next
/// value released, what it touched is asked about again, and a file another program saved holds requests
/// until keypaste has merged that save in the same session, or a person reloads a file it would not
/// merge, either withdrawing what was waiting on a person.
/// </summary>
/// <remarks>
/// Each act goes through the screen a person uses, and each request through the app's real endpoint,
/// so a grant withdrawn only in a view model would not pass.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class CurrentStateTests : IDisposable
{
    private const string _token = "env/dev/TOKEN";

    private static readonly TimeSpan _connect = TimeSpan.FromSeconds(10);

    private readonly TempVault _fixture = new();
    private readonly ApprovingPrompt _prompt = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly WaitingToUnlock _line;
    private readonly AppVaultSession _session;
    private readonly SessionHost _host;

    public CurrentStateTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "env/dev", Title = "TOKEN", Password = "v1" });
            vault.AddEntry(new VaultEntry { GroupPath = "personal", Title = "KEEP", Password = "k" });
            vault.AddEntry(new VaultEntry { GroupPath = "env/dev", Title = "SPARE", Password = "k" });
            TempVault.Sees(vault, TempVault.Agent);
            vault.Save();
        }

        _line = new WaitingToUnlock(_clock);
        _session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home);
        _host = new SessionHost(_session, approverOverride: null, () => _prompt, line: _line);
        Unlock();
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        // A test that failed while a request was held lets it go, so the host stops rather than waiting on it.
        _prompt.Allow();
        _host.Dispose();
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task An_edit_saved_in_the_app_is_the_next_value_released_and_is_asked_about_again()
    {
        await using var agent = await Agent.AttachAsync(this);

        Assert.Equal((AuditMethod.Prompt, "v1"), await agent.RequestAsync(_token));
        Assert.Equal((AuditMethod.Prompt, "v1"), await agent.RequestAsync(_token));

        OnScreen(entries =>
        {
            var detail = Select(entries, _token);
            detail.EditCommand.Press();
            detail.NewPassword.Clear();

            foreach (var c in "v2")
            {
                detail.NewPassword.Type(c);
            }

            detail.SaveCommand.Press();
            Assert.False(detail.IsEditing, entries.Error);
        });

        Assert.Equal((AuditMethod.Prompt, "v2"), await agent.RequestAsync(_token));
        Assert.Equal(3, _prompt.Asked);
    }

    public static TheoryData<string> Changes => ["delete", "rename"];

    /// <summary>
    /// Each change refuses the next request for the name it took the entry from, and undoing it puts
    /// the entry back under that name to be asked about again rather than served from the grant.
    /// </summary>
    [Theory]
    [MemberData(nameof(Changes))]
    public async Task A_deleted_or_renamed_entry_is_refused(string change)
    {
        await using var agent = await Agent.AttachAsync(this);
        Assert.Equal((AuditMethod.Prompt, "v1"), await agent.RequestAsync(_token));

        OnScreen(entries =>
        {
            switch (change)
            {
                case "delete":
                    Select(entries, _token);
                    entries.DeleteCommand.Press();
                    break;

                case "rename":
                    Rename(entries, _token, "TOKEN_OLD");
                    break;
            }

            Assert.Null(entries.Error);
        });

        var refused = await agent.RequestAsync(_token);
        Assert.Equal(AuditMethod.OutOfScope, refused.Method);
        Assert.Null(refused.Value);

        OnScreen(entries =>
        {
            switch (change)
            {
                case "delete":
                    Rename(entries, "env/dev/SPARE", "TOKEN");
                    break;

                case "rename":
                    Rename(entries, "env/dev/TOKEN_OLD", "TOKEN");
                    break;
            }

            Assert.Null(entries.Error);
        });

        var again = await agent.RequestAsync(_token);
        Assert.Equal(AuditMethod.Prompt, again.Method);
        Assert.Equal(change == "delete" ? "k" : "v1", again.Value);
        Assert.Equal(2, _prompt.Asked);
    }

    [Fact]
    public async Task After_an_access_change_nothing_earlier_releases_anything()
    {
        await using var agent = await Agent.AttachAsync(this);
        Assert.Equal((AuditMethod.Prompt, "v1"), await agent.RequestAsync(_token));

        var notices = new SaidNotices();
        using (var access = new VaultAccessViewModel(_session, _fixture.Home, new FakeVaultFilePicker()) { Toast = notices.Tell })
        {
            foreach (var c in TempVault.Password)
            {
                access.TypeCurrent(c);
            }

            access.SetPassword = true;

            foreach (var c in "a different master password")
            {
                access.TypeNew(c);
                access.TypeConfirm(c);
            }

            access.ReviewCommand.Press();
            await access.ChangeAsync();
            var notice = Assert.Single(notices.All);
            Assert.Equal(ToastTone.Success, notice.Tone);
            Assert.StartsWith("Changed.", notice.Text, StringComparison.Ordinal);
            Assert.Empty(access.Message);
        }

        Assert.True(_session.IsUnlocked);
        Assert.Equal((AuditMethod.Prompt, "v1"), await agent.RequestAsync(_token));
        Assert.Equal(2, _prompt.Asked);
    }

    /// <summary>
    /// Another program's save holds requests until keypaste merges it; the app's edit whose save it refused is merged with it
    /// and saved, and the held request is answered from the merged copy in the same session, asked about again.
    /// </summary>
    [Fact]
    public async Task A_merge_keeps_the_session_and_the_held_request_is_asked()
    {
        await using var agent = await Agent.AttachAsync(this);
        var session = _session.SessionId;
        Assert.Equal((AuditMethod.Prompt, "v1"), await agent.RequestAsync(_token));
        Assert.Equal((AuditMethod.Prompt, "v1"), await agent.RequestAsync(_token));

        using (var writer = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            writer.UpdateEntry(new VaultEntry { GroupPath = "personal", Title = "KEEP", Password = "external" });
            writer.Save();
        }

        var held = await HeldAsync(agent);

        OnScreen(entries =>
        {
            var detail = Select(entries, _token);
            detail.EditCommand.Press();
            detail.NewPassword.Clear();
            detail.NewPassword.Type('x');
            detail.SaveCommand.Press();
            Assert.False(detail.IsEditing, entries.Error);
        });

        Assert.Equal(session, _session.SessionId);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal((AuditMethod.Prompt, "x"), await held);
        Assert.Equal(3, _prompt.Asked);

        using var saved = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        Assert.Equal("x", saved.Find(_token)!.Password);
        Assert.Equal("external", saved.Find("personal/KEEP")!.Password);
    }

    /// <summary>
    /// A link a terminal ends through the app is recorded as the terminal's, while one made on the app's own sheet is the person's: here
    /// its record names a server on this computer, which is the one the app then asks to end it.
    /// </summary>
    [Fact]
    public async Task A_share_a_terminal_ends_through_the_app_is_recorded_as_the_terminals()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = new Uri(string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}"));
        using var server = new FakeShareServer();
        var shares = new ShareService(new ShareClient(server, endpoint), new ManualClock(AppClock.Start), _fixture.Home, AuditActor.Person, () => AuditLog.TryOpen(KeypasteHome.AuditPath(_fixture.Home), TimeProvider.System, out var log, out _) ? log : null);
        var made = await shares.CreateAsync(_session.Unlocked!, new ShareRequest(new EntryName("personal", "KEEP"), ShareContents.Of("password"), TimeSpan.FromHours(1), 1, null, null), Cancel);
        Assert.True(made.Ok, made.Message);
        await using var agent = await Agent.AttachAsync(this);
        var answering = AnswerNoContentAsync(listener);

        var reply = await agent.EditAsync(new RevokeShare(made.Info!.Id));

        Assert.Equal((AuditDecision.Granted, "DELETE"), (reply.Decision, (await answering).Split(' ')[0]));
        Assert.True(AuditReader.TryRead(KeypasteHome.AuditPath(_fixture.Home), out var lines, out _, out var error), error);
        Assert.Equal(
            [("share-created", AuditActor.Person), ("share-revoked", AuditActor.Terminal)],
            lines.Where(line => line.Method.StartsWith("share-", StringComparison.Ordinal)).Select(line => (line.Method, line.RecordedActor)));
    }

    /// <summary>Takes one request and answers it 204, returning its head.</summary>
    private static async Task<string> AnswerNoContentAsync(TcpListener listener)
    {
        using var client = await listener.AcceptTcpClientAsync(Cancel);
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, leaveOpen: true);
        var head = new StringBuilder();

        while (await reader.ReadLineAsync(Cancel) is { Length: > 0 } line)
        {
            head.AppendLine(line);
        }

        await stream.WriteAsync("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"u8.ToArray(), Cancel);
        return head.ToString();
    }

    /// <summary>
    /// A terminal's edit allowed after another program saved the vault under another key is answered, and the app then locks as a
    /// refused merge locks, rather than the lock waiting for the very connection the edit came on.
    /// </summary>
    [Fact]
    public async Task A_terminal_edit_meeting_another_key_is_answered_and_the_app_locks()
    {
        var locked = new TaskCompletionSource<VaultLockReason>(TaskCreationOptions.RunContinuationsAsynchronously);
        _session.Locked += (_, reason) => locked.TrySetResult(reason);
        await using var agent = await Agent.AttachAsync(this);
        var held = _prompt.HoldNext();
        var editing = agent.EditAsync(new SetPassword(new EntryName("personal", "KEEP"), NewSecret.Of("terminal")));
        await held.WaitAsync(_connect, Cancel);

        using (var other = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            const string next = "a different horse battery staple";
            Assert.Equal(
                VaultAccessOutcome.Changed,
                other.ChangeAccess(new VaultAccessChange(true, AccessKeyfileChange.Keep), next, next).Outcome);
        }

        _prompt.Allow();

        var reply = await editing.WaitAsync(_connect, Cancel);
        Assert.Equal((AuditDecision.Denied, AuditMethod.VaultChanged), (reply.Decision, reply.Method));
        Assert.Equal(VaultLockReason.ReloadRefused, await locked.Task.WaitAsync(_connect, Cancel));
        Assert.False(_session.IsUnlocked);
    }

    /// <summary>
    /// A file holding another vault is not merged: requests stay held, the notice says why and offers Reload, and Reload
    /// answers from what the file holds in the same session, asking again.
    /// </summary>
    [Fact]
    public async Task Reload_serves_a_file_keypaste_would_not_merge_in_the_same_session_and_reads_none_of_it_unset()
    {
        await using var agent = await Agent.AttachAsync(this);
        Assert.Equal((AuditMethod.Prompt, "v1"), await agent.RequestAsync(_token));
        var session = _session.SessionId;

        var other = Path.Combine(_fixture.Home, "other.kdbx");

        using (var vault = ClaimedVault.Create(other, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "env/dev", Title = "TOKEN", Password = "another-vault" });
            Assert.True(vault.AddTag(new EntryName("env/dev", "TOKEN"), "env:app:dev"));
            TempVault.Sees(vault, TempVault.Agent);
            vault.Save();
        }

        File.Copy(other, _fixture.Path_, overwrite: true);

        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clock: new ManualClock(AppClock.Start));
        await shell.Merging.WaitAsync(_connect, Cancel);

        Assert.True(shell.HasVaultChanged);
        Assert.Contains("Couldn’t merge: the file now holds another vault.", shell.VaultChanged, StringComparison.Ordinal);
        var held = await HeldAsync(agent);

        shell.ReloadCommand.Press();

        Assert.False(shell.HasVaultChanged);
        Assert.Equal(session, _session.SessionId);
        _clock.Advance(TimeSpan.FromSeconds(1));

        // What was set, reading values among it, was set for the vault the file held before.
        Assert.Equal((AuditMethod.Blocked, null), await held);
        Assert.Equal(1, _prompt.Asked);
    }

    /// <summary>
    /// The person presses Allow only after the shell merged another program's save, on the prompt the merge withdrew: nothing
    /// leaves, the line says the vault was merged, and the agent's next request is asked about anew.
    /// </summary>
    [Fact]
    public async Task A_prompt_waiting_when_another_programs_save_is_merged_is_withdrawn_and_releases_nothing()
    {
        await using var agent = await Agent.AttachAsync(this);
        var shown = _prompt.HoldNext();
        var asked = agent.RequestAsync(_token);
        var withdrawal = await shown.WaitAsync(_connect, Cancel);

        using (var writer = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            writer.UpdateEntry(new VaultEntry { GroupPath = "env/dev", Title = "TOKEN", Password = "external" });
            writer.Save();
        }

        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clock: new ManualClock(AppClock.Start));
        await shell.Merging.WaitAsync(_connect, Cancel);

        Assert.False(shell.HasVaultChanged);
        Assert.True(withdrawal.IsCancellationRequested);

        _prompt.Allow();
        var refused = await asked.WaitAsync(_connect, Cancel);

        Assert.Equal(AuditMethod.VaultChanged, refused.Method);
        Assert.Null(refused.Value);

        using (var line = LastAuditLine())
        {
            Assert.Equal("denied", line.RootElement.GetProperty("decision").GetString());
            Assert.Equal("vault-changed", line.RootElement.GetProperty("method").GetString());
            Assert.Equal("the vault was merged with another program's save before anybody answered", line.RootElement.GetProperty("reason").GetString());
        }

        Assert.Equal((AuditMethod.Prompt, "external"), await agent.RequestAsync(_token));
        Assert.Equal(2, _prompt.Asked);
    }

    /// <summary>Asks for the token and returns once the request waits in the line for the reload, unasked.</summary>
    private async Task<Task<(AuditMethod Method, string? Value)>> HeldAsync(Agent agent)
    {
        var asked = _prompt.Asked;
        var asking = agent.RequestAsync(_token);
        await Eventually.HoldsAsync(() => _line.WaitingForReload.Count == 1, _connect, "the request never waited for the reload");
        Assert.Equal(asked, _prompt.Asked);
        return asking;
    }

    private void Unlock()
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }

    /// <summary>Does something on the entries screen, as a person would, over the held session.</summary>
    private void OnScreen(Action<EntriesViewModel> act)
    {
        using var countdown = new ClipboardCountdown(new FakeClipboard(), new ManualClock(AppClock.Start));
        using var entries = new EntriesViewModel(_session, countdown);
        act(entries);
    }

    /// <summary>The newest audit line, read beside the session holding the log open for writing.</summary>
    private JsonDocument LastAuditLine()
    {
        using var stream = new FileStream(KeypasteHome.AuditPath(_fixture.Home), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);

        return JsonDocument.Parse(reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)[^1]);
    }

    private static EntryDetailViewModel Select(EntriesViewModel entries, string path)
    {
        entries.Selected = entries.Rows.Single(row => row.Path == path);
        return entries.Detail!;
    }

    private static void Rename(EntriesViewModel entries, string path, string title)
    {
        entries.Selected = entries.Rows.Single(candidate => candidate.Path == path);
        entries.Detail!.EditCommand.Press();
        entries.Detail.DraftTitle = title;
        entries.Detail.SaveCommand.Press();
    }

    /// <summary>An agent attached to the app's session over its real endpoint.</summary>
    private sealed class Agent : IAsyncDisposable
    {
        private readonly ApproverClient _client;
        private readonly string _vault;
        private readonly string _session;

        private Agent(ApproverClient client, string vault, string session)
        {
            _client = client;
            _vault = vault;
            _session = session;
        }

        internal static async Task<Agent> AttachAsync(CurrentStateTests test)
        {
            Assert.NotNull(test._host.Endpoint);
            var client = await ApproverClient.TryConnectAsync(test._host.Endpoint, _connect, Cancel);
            Assert.NotNull(client);

            var attached = await Within(client.AttachAsync(new AttachRequest(test._fixture.Path_) { Client = new AttachClient("claude-code", null, TempVault.Agent) }, Cancel).AsTask(), "attaching");
            Assert.True(attached!.Attached);

            return new Agent(client, test._fixture.Path_, attached.Session!);
        }

        internal async Task<(AuditMethod Method, string? Value)> RequestAsync(string entry)
        {
            var reply = await Within(
                _client.RequestAsync(
                    new CredentialRequest
                    {
                        Entry = entry,
                        Field = "password",
                        Reason = "deploy",
                        Exposure = ["env/**"],
                        ClientLabel = TempVault.Agent,
                        Vault = _vault,
                        Session = _session,
                    },
                    Cancel).AsTask(),
                $"the request for {entry}");

            Assert.NotNull(reply);
            Assert.Equal(_session, reply.Session);
            return (reply.Method, reply.Value);
        }

        internal async Task<EditReply> EditAsync(TerminalEdit edit)
        {
            var reply = await Within(_client.EditAsync(new EditRequest(edit) { Vault = _vault, Session = _session }, Cancel).AsTask(), "the edit");

            Assert.NotNull(reply);
            return reply;
        }

        public ValueTask DisposeAsync() => _client.DisposeAsync();

        private static async Task<T> Within<T>(Task<T> answer, string what)
        {
            try
            {
                return await answer.WaitAsync(_connect, Cancel);
            }
            catch (TimeoutException e)
            {
                throw new TimeoutException($"{what} had no answer within {_connect.TotalSeconds:0} seconds", e);
            }
        }
    }

    /// <summary>A person who approves every request put to them, at once unless told to hold the next one.</summary>
    private sealed class ApprovingPrompt : IApprovalChannel
    {
        private readonly TaskCompletionSource _allowed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<CancellationToken>? _held;

        internal int Asked { get; private set; }

        /// <summary>Keeps the next request on screen until <see cref="Allow"/>.</summary>
        /// <returns>What withdraws that request, once it is on screen.</returns>
        internal Task<CancellationToken> HoldNext()
        {
            _held = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            return _held.Task;
        }

        /// <summary>Presses Allow on the held request, whether or not it was withdrawn meanwhile.</summary>
        internal void Allow() => _allowed.TrySetResult();

        public async ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken)
        {
            await AnswerAsync(cancellationToken).ConfigureAwait(false);
            return new CardAnswer(ApprovalAnswer.ApprovedOnce);
        }

        public async ValueTask<ApprovalAnswer> AskAsync(TerminalEditPrompt prompt, CancellationToken cancellationToken)
        {
            await AnswerAsync(cancellationToken).ConfigureAwait(false);
            return ApprovalAnswer.ApprovedOnce;
        }

        private async Task AnswerAsync(CancellationToken cancellationToken)
        {
            Asked++;

            if (Interlocked.Exchange(ref _held, null) is { } held)
            {
                held.SetResult(cancellationToken);
                await _allowed.Task.ConfigureAwait(false);
            }
        }
    }
}
