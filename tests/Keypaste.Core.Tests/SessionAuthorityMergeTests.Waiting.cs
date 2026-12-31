using Keypaste.Core.Audit;
using Keypaste.Core.Editing;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

// Requests that wait in the line while another program's save waits to be reloaded, and how each wait ends.
public sealed partial class SessionAuthorityMergeTests
{
    [Fact]
    public async Task AnAlwaysAllow_ReleasesNothingUntilTheReload_ThenTheReloadedValueOnce()
    {
        _settings.Rules = TestRules.Open.Letting(FieldType.Secret);
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        InFile(database => Edit(database, _github, _theirs));

        var pending = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);
        await Task.Delay(TimeSpan.FromMilliseconds(400), Token);

        Assert.False(pending.IsCompleted);
        Assert.Empty(_log.Lines());

        owner.Authority.Merge(_vault, Swap, _surface);
        var reply = await pending.WaitAsync(_wait, Token);

        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed, _theirs), (reply!.Decision, reply.Method, reply.Value));
        Assert.Equal(0, _channel.Asked);
        Assert.Empty(owner.Authority.Line.WaitingForReload);
        Assert.Equal(("granted", "allowed"), Decided(Assert.Single(_log.Lines())));
    }

    [Fact]
    public async Task ARuleChangedWhileARequestWaits_DecidesIt()
    {
        _settings.Rules = TestRules.Open.Letting(FieldType.Secret);
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        InFile(database => Edit(database, _github, _theirs));

        var pending = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);
        _settings.Rules = TestRules.Open.Saying(AccessActions.Read, AccessRule.Block, type: FieldType.Secret);
        owner.Authority.Merge(_vault, Swap, _surface);
        var reply = await pending.WaitAsync(_wait, Token);

        Assert.Equal((AuditDecision.Denied, AuditMethod.Blocked, null), (reply!.Decision, reply.Method, reply.Value));
        Assert.Equal(("denied", "blocked"), Decided(Assert.Single(_log.Lines())));
    }

    [Fact]
    public async Task AnItemTheReloadDeleted_IsRefusedAsNotThere()
    {
        _settings.Rules = TestRules.Open.Letting(FieldType.Secret);
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        InFile(database => Purge(database, _github, _theirEdit));

        var pending = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);
        owner.Authority.Merge(_vault, Swap, _surface);
        var reply = await pending.WaitAsync(_wait, Token);
        var absent = await client.RequestAsync(Request(new EntryName("work", "never-there")), Token);

        Assert.Equal((AuditDecision.Denied, null), (reply!.Decision, reply.Value));
        Assert.Equal((absent!.Method, absent.Reason), (reply.Method, reply.Reason));
        Assert.NotEqual(AuditMethod.VaultChanged, reply.Method);
        Assert.DoesNotContain("github-0", _log.Text(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "another program saved the vault, and nobody reloaded it in keypaste in time")]
    [InlineData(true, "another program saved the vault, keypaste could not merge that save, and nobody reloaded it in time")]
    public async Task AWaitNobodyEnds_ExpiresWithItsReason(bool mergeRefused, string reason)
    {
        _settings.Rules = TestRules.Open.Letting(FieldType.Secret);
        await using var owner = Owner.Start(this, _clock);
        await using var client = await owner.AttachAsync();
        InFile(database => Edit(database, _github, _theirs));

        var pending = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);

        if (mergeRefused)
        {
            owner.Authority.Merge(_vault, Swap, _surface, _ => new VaultMergeSave(VaultMergeSaveOutcome.DuplicateUuids, "two items share an identity"));
        }

        _clock.Advance(WaitingToUnlock.Expiry - TimeSpan.FromSeconds(1));
        await Task.Delay(50, Token);
        Assert.False(pending.IsCompleted);

        _clock.Advance(TimeSpan.FromSeconds(1));
        var reply = await pending.WaitAsync(_wait, Token);

        Assert.Equal((AuditDecision.Denied, AuditMethod.VaultChanged, reason, null), (reply!.Decision, reply.Method, reply.Reason, reply.Value));
        var line = Assert.Single(_log.Lines());
        Assert.Equal(("denied", "vault-changed"), Decided(line));
        Assert.Equal(reason, line.GetProperty("reason").GetString());
    }

    [Theory]
    [InlineData(false, "the vault was locked before it was reloaded")]
    [InlineData(true, "keypaste closed before the vault was reloaded")]
    public async Task ALock_AndAQuit_EndTheWaitWithTheirReason(bool closing, string reason)
    {
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        InFile(database => Edit(database, _github, _theirs));

        var pending = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);

        if (closing)
        {
            owner.Authority.Line.Close();
        }

        _lifetime.End();
        var line = await LineAsync();

        Assert.Equal(("denied", "vault-locked"), Decided(line));
        Assert.Equal(reason, line.GetProperty("reason").GetString());
        Assert.Empty(owner.Authority.Line.WaitingForReload);
        await AnsweredOrDroppedAsync(pending);
    }

    [Fact]
    public async Task ARequesterThatGoesAway_LeavesTheLine_AndIsRecordedAsWithdrawn()
    {
        await using var owner = Owner.Start(this);
        InFile(database => Edit(database, _github, _theirs));

        var client = await owner.AttachAsync();
        var pending = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);
        await client.DisposeAsync();
        await owner.HoldsAsync(0);

        var line = await LineAsync();
        Assert.Equal(("denied", "cancelled"), Decided(line));
        Assert.Equal("the request was withdrawn before the vault was reloaded", line.GetProperty("reason").GetString());
        await AnsweredOrDroppedAsync(pending);
    }

    /// <summary>A requester gone while the vault is being reloaded is given nothing, and no line says it was.</summary>
    [Fact]
    public async Task ARequesterThatGoesAwayDuringTheReload_IsGivenNothing()
    {
        await using var owner = Owner.Start(this, _clock);
        InFile(database => Edit(database, _github, _theirs));

        var client = await owner.AttachAsync();
        var pending = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);

        var merged = await Task.Run(
            () => owner.Authority.Merge(
                _vault,
                reloaded =>
                {
                    client.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    owner.HoldsAsync(0).GetAwaiter().GetResult();
                    return Swap(reloaded);
                },
                _surface),
            Token);

        Assert.Equal(VaultMergeSaveOutcome.Updated, merged.Outcome);
        Assert.Equal(("denied", "cancelled"), Decided(await LineAsync()));
        await AnsweredOrDroppedAsync(pending);
        Assert.Equal(0, _channel.Asked);
    }

    [Fact]
    public async Task TheLinesLimits_HoldForOneRequester_AndInAll()
    {
        _settings.Rules = TestRules.Open.Connecting([.. Enumerable.Range(0, WaitingToUnlock.MostWaiting / WaitingToUnlock.MostPerRequester + 1).Select(i => $"agent-{i}"), "one-more"]).Letting(FieldType.Secret);
        await using var owner = Owner.Start(this);
        List<ApproverClient> clients = [];
        InFile(database => Edit(database, _github, _theirs));

        async Task<Task<CredentialReply?>> AskAsync(string agent)
        {
            var client = await owner.AttachAsync(label: agent);
            clients.Add(client);
            return client.RequestAsync(Request(_github) with { ClientLabel = agent }, Token).AsTask();
        }

        try
        {
            List<Task<CredentialReply?>> held = [];

            for (var i = 0; i < WaitingToUnlock.MostWaiting; i++)
            {
                held.Add(await AskAsync($"agent-{i / WaitingToUnlock.MostPerRequester}"));
                await owner.HoldsAsync(i + 1);

                if (i == WaitingToUnlock.MostPerRequester - 1)
                {
                    var over = await (await AskAsync("agent-0")).WaitAsync(_wait, Token);
                    Assert.Equal((AuditDecision.Denied, AuditMethod.Busy, null), (over!.Decision, over.Method, over.Value));
                    Assert.StartsWith("this requester already has as many requests waiting", over.Reason, StringComparison.Ordinal);
                }
            }

            var full = await (await AskAsync("one-more")).WaitAsync(_wait, Token);
            Assert.Equal((AuditMethod.Busy, "too many requests are waiting for the vault to be reloaded; ask again once it is"), (full!.Method, full.Reason));

            owner.Authority.Merge(_vault, Swap, _surface);

            foreach (var reply in await Task.WhenAll(held).WaitAsync(_wait, Token))
            {
                Assert.Equal(_theirs, reply!.Value);
            }
        }
        finally
        {
            foreach (var client in clients)
            {
                await client.DisposeAsync();
            }
        }
    }

    /// <summary>An agent holds its places under its label, or its bridge where it has none, whatever each request calls it.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(ApproverFixture.Agent)]
    public async Task ANameThatChangesWithEachRequest_HoldsNoMorePlaces(string? label)
    {
        _settings.Rules = TestRules.Open.Letting(FieldType.Secret);
        await using var owner = Owner.Start(this);
        List<ApproverClient> clients = [];
        InFile(database => Edit(database, _github, _theirs));

        async Task<Task<CredentialReply?>> AskAsync(string name, string bridge)
        {
            var client = await owner.AttachAsync(bridge, label);
            clients.Add(client);
            return client.RequestAsync(Request(_github) with { ClientLabel = label, ClientName = name }, Token).AsTask();
        }

        try
        {
            List<Task<CredentialReply?>> held = [];

            for (var i = 0; i < WaitingToUnlock.MostPerRequester; i++)
            {
                held.Add(await AskAsync($"tool-{i}", "one"));
                await owner.HoldsAsync(i + 1);
            }

            var over = await (await AskAsync("one-more", "one")).WaitAsync(_wait, Token);
            Assert.Equal(AuditDecision.Denied, over!.Decision);
            Assert.Equal(label is null, over.Reason == UnnamedRefusal.Reason);
            var line = _log.Lines()[^1];
            Assert.Equal(("denied", "busy"), Decided(line));
            Assert.StartsWith("this requester already has as many requests waiting", line.GetProperty("reason").GetString(), StringComparison.Ordinal);

            if (label is null)
            {
                // Another agent that calls itself the same has places of its own.
                held.Add(await AskAsync("tool-0", "two"));
                await owner.HoldsAsync(WaitingToUnlock.MostPerRequester + 1);
            }
        }
        finally
        {
            foreach (var client in clients)
            {
                await client.DisposeAsync();
            }
        }
    }

    /// <summary>Another program's save that lands once a request is being decided sends it back to the line, and refuses and records nothing.</summary>
    [Fact]
    public async Task ASaveLandingWhileARequestIsDecided_HoldsIt_ThenItIsDecidedAgain()
    {
        _settings.Rules = TestRules.Open.Letting(FieldType.Secret);
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        _settings.NextRead = () => InFile(database => Edit(database, _github, _theirs));

        var pending = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);
        Assert.Empty(_log.Lines());
        owner.Authority.Merge(_vault, Swap, _surface);
        var reply = await pending.WaitAsync(_wait, Token);

        Assert.Equal((AuditDecision.Granted, _theirs), (reply!.Decision, reply.Value));
        Assert.Equal(("granted", "allowed"), Decided(Assert.Single(_log.Lines())));
    }

    /// <summary>Requests that arrive as the vault is reloaded are given the reloaded value, whichever comes first, and never the one before it.</summary>
    [Fact]
    public async Task RequestsArrivingDuringAReload_AreGivenOnlyTheReloadedValue()
    {
        _settings.Rules = TestRules.Open.Letting(FieldType.Secret);
        await using var owner = Owner.Start(this);
        await using var first = await owner.AttachAsync();
        await using var second = await owner.AttachAsync();

        for (var round = 1; round <= 12; round++)
        {
            var saved = $"github-{round}";
            var at = _theirEdit.AddMinutes(round);
            InFile(database => Edit(database, _github, saved, at));

            var early = first.RequestAsync(Request(_github), Token).AsTask();
            var merging = Task.Run(() => owner.Authority.Merge(_vault, Swap, _surface), Token);
            await Task.Delay(round, Token);
            var late = second.RequestAsync(Request(_github), Token).AsTask();

            Assert.Equal(VaultMergeSaveOutcome.Updated, (await merging).Outcome);

            foreach (var reply in await Task.WhenAll(early, late).WaitAsync(_wait, Token))
            {
                Assert.Equal((AuditDecision.Granted, saved), (reply!.Decision, reply.Value));
            }
        }

        Assert.All(_log.Lines(), line => Assert.Equal("granted", line.GetProperty("decision").GetString()));
    }

    /// <summary>A vault saved again as it is reloaded waits for the next reload, and gives nothing of the first.</summary>
    [Fact]
    public async Task ASecondSaveDuringTheReload_KeepsTheRequestWaitingForTheSecondReload()
    {
        _settings.Rules = TestRules.Open.Letting(FieldType.Secret);
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        InFile(database => Edit(database, _github, "github-first"));

        var pending = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);

        await Task.Run(
            () => owner.Authority.Merge(
                _vault,
                reloaded =>
                {
                    InFile(database => Edit(database, _github, _theirs, _theirEdit.AddMinutes(1)));
                    return Swap(reloaded);
                },
                _surface),
            Token);
        await Task.Delay(TimeSpan.FromMilliseconds(400), Token);

        Assert.False(pending.IsCompleted);
        await owner.HoldsAsync(1);
        Assert.DoesNotContain("credential", _log.Lines().Select(line => line.GetProperty("tool").GetString()));

        owner.Authority.Merge(_vault, Swap, _surface);
        Assert.Equal(_theirs, (await pending.WaitAsync(_wait, Token))!.Value);
    }

    /// <summary>A field another program added, which keypaste kept no type for, leaves nothing refused after the merge or the reload that converts it.</summary>
    [Theory]
    [InlineData("otp", "merge")]
    [InlineData("KP2A_URL_1", "merge")]
    [InlineData("KPEX_PASSKEY_PRIVATE_KEY_PEM", "merge")]
    [InlineData("API key", "merge")]
    [InlineData("otp", "reload")]
    [InlineData("KP2A_URL_1", "reload")]
    [InlineData("KPEX_PASSKEY_PRIVATE_KEY_PEM", "reload")]
    [InlineData("API key", "reload")]
    public async Task AFieldAddedElsewhere_LeavesNoRequestRefused(string field, string route)
    {
        _settings.Rules = TestRules.Open.Letting(FieldType.Secret);
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        AddField(field);

        var pending = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);

        if (route == "merge")
        {
            Assert.Equal(VaultMergeSaveOutcome.Updated, owner.Authority.Merge(_vault, Swap, _surface).Outcome);
        }
        else
        {
            var reloaded = _vault.Reload();
            _lifetime.Withdraw();
            Swap(reloaded);
        }

        var waited = await pending.WaitAsync(_wait, Token);
        var next = await client.RequestAsync(Request(_github), Token);

        Assert.Equal((AuditDecision.Granted, _theirs), (waited!.Decision, waited.Value));
        Assert.Equal((AuditDecision.Granted, _theirs), (next!.Decision, next.Value));
        Assert.Equal(VaultSaveStatus.Saved, _vault.SaveState().Status);
        Assert.DoesNotContain(_log.Lines(), line => line.GetProperty("tool").GetString() == AuditTools.Merge);
        using var file = ClaimedVault.Open(VaultPath, _master);
        Assert.Equal(_theirs, file.Find(_github)!.Password);
        Assert.False(file.ConvertToCurrentFormat().Changed);
    }

    /// <summary>A save that lands as the converted copy is saved is not written over: the merge starts again from it.</summary>
    [Fact]
    public void ASaveLandingBeforeTheConvertedCopysSave_IsMergedToo()
    {
        AddField("API key");
        var attempts = 0;

        var merged = _vault.MergeAnotherSave(
            waitBetweenAttempts: null,
            duringAttempt: _ =>
            {
                if (attempts++ == 0)
                {
                    InFile(database => Edit(database, _stripe, _theirs));
                }
            });

        Assert.Equal((VaultMergeSaveOutcome.Updated, 2), (merged.Outcome, attempts));
        Swap(merged.Copy!);
        using var file = ClaimedVault.Open(VaultPath, _master);
        Assert.Equal(_theirs, file.Find(_stripe)!.Password);
        Assert.Equal(VaultSaveStatus.Saved, _vault.SaveState().Status);
    }

    /// <summary>However often the file is saved again, one request waits for one expiry in all, across every wait it makes.</summary>
    [Fact]
    public async Task ARequestSentBackToTheLine_WaitsOnlyForWhatIsLeftOfItsFirstWait()
    {
        _settings.Rules = TestRules.Open.Letting(FieldType.Secret);
        await using var owner = Owner.Start(this, _clock);
        await using var client = await owner.AttachAsync();
        InFile(database => Edit(database, _github, "github-first"));

        var pending = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);
        var first = Assert.Single(owner.Authority.Line.WaitingForReload);
        _clock.Advance(TimeSpan.FromSeconds(30));

        _settings.NextRead = () => InFile(database => Edit(database, _github, _theirs, _theirEdit.AddMinutes(1)));
        owner.Authority.Merge(_vault, Swap, _surface);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await Eventually.HoldsAsync(
            () => owner.Authority.Line.WaitingForReload is [var again] && again.Token != first.Token, _wait, "the request was not sent back to the line");

        Assert.Equal(first.Expires, Assert.Single(owner.Authority.Line.WaitingForReload).Expires);
        _clock.Advance(TimeSpan.FromSeconds(13));
        await Task.Delay(50, Token);
        Assert.False(pending.IsCompleted);
        _clock.Advance(TimeSpan.FromSeconds(1));
        var reply = await pending.WaitAsync(_wait, Token);
        Assert.Equal((AuditMethod.VaultChanged, null), (reply!.Method, reply.Value));
    }

    /// <summary>Whoever asked is told that the request waits, so it waits as long as the request does.</summary>
    [Fact]
    public async Task AWaitForAReload_IsToldToWhoeverAsked()
    {
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        InFile(database => Edit(database, _github, _theirs));
        System.Collections.Concurrent.ConcurrentQueue<int> heard = new();
        LinePlaces.Heard = heard.Enqueue;

        var pending = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);

        await Eventually.HoldsAsync(() => !heard.IsEmpty, _wait, "the peer was never told that its request waits");
        Assert.False(pending.IsCompleted);
        Assert.Equal([0], heard);
        owner.Authority.Merge(_vault, Swap, _surface);
        await pending.WaitAsync(_wait, Token);
    }

    /// <summary>A reload forgets that the merge before it was refused, so a later wait that runs out doesn't blame it.</summary>
    [Fact]
    public async Task AReloadAfterARefusedMerge_IsNotBlamedForTheNextWait()
    {
        await using var owner = Owner.Start(this, _clock);
        await using var client = await owner.AttachAsync();
        InFile(database => Edit(database, _github, "github-first"));
        owner.Authority.Merge(_vault, Swap, _surface, _ => new VaultMergeSave(VaultMergeSaveOutcome.DuplicateUuids, "two items share an identity"));
        Swap(_vault.Reload());
        InFile(database => Edit(database, _github, _theirs, _theirEdit.AddMinutes(1)));

        var pending = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);
        _clock.Advance(WaitingToUnlock.Expiry);

        Assert.Equal("another program saved the vault, and nobody reloaded it in keypaste in time", (await pending.WaitAsync(_wait, Token))!.Reason);
    }

    /// <summary>A file saved again while it waits keeps one request in its place in the line until its expiry.</summary>
    [Fact]
    public async Task AFileSavedAgainAsItIsReloaded_DoesNotLengthenTheWait()
    {
        _settings.Rules = TestRules.Open.Letting(FieldType.Secret);
        await using var owner = Owner.Start(this, _clock);
        await using var client = await owner.AttachAsync();
        InFile(database => Edit(database, _github, "github-first"));

        var pending = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);
        _clock.Advance(TimeSpan.FromSeconds(30));

        await Task.Run(
            () => owner.Authority.Merge(
                _vault,
                reloaded =>
                {
                    InFile(database => Edit(database, _github, _theirs, _theirEdit.AddMinutes(1)));
                    return Swap(reloaded);
                },
                _surface),
            Token);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await owner.HoldsAsync(1);
        Assert.False(pending.IsCompleted);

        _clock.Advance(TimeSpan.FromSeconds(14));
        var reply = await pending.WaitAsync(_wait, Token);
        Assert.Equal((AuditMethod.VaultChanged, null), (reply!.Method, reply.Value));
    }

    /// <summary>Every request an owner answers, but a shell's load, waits, and is answered once the vault is reloaded, never as changed.</summary>
    [Theory]
    [InlineData("list")]
    [InlineData("find")]
    [InlineData("credential")]
    [InlineData("set")]
    [InlineData("save")]
    [InlineData("change")]
    [InlineData("value")]
    [InlineData("agent-run")]
    [InlineData("terminal-edit")]
    public async Task EveryWayIn_WaitsForTheReload(string way)
    {
        const string connection = "way-in";
        await using var owner = Owner.Start(this);
        var authority = owner.Authority;
        Assert.True((await authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", ApproverFixture.Agent) }, connection, Token)).Attached);
        InFile(database => Edit(database, _github, _theirs));

        string[] program = [OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm", "npm"];
        var answering = way switch
        {
            "list" => Method(authority.ListAsync(new NamesRequest(["work/**"]) { ClientLabel = ApproverFixture.Agent, Vault = VaultPath, Session = "session-one" }, connection, Token), reply => reply.Refusal),
            "find" => Method(authority.FindAsync(new FindRequest(["work/**"], "git", null, null, null) { ClientLabel = ApproverFixture.Agent, Vault = VaultPath, Session = "session-one" }, connection, Token), reply => reply.Refusal),
            "credential" => Method(authority.RequestAsync(Request(_github), connection, Token), reply => reply.Method),
            "set" => Method(
                authority.RequestSetAsync(
                    new SetRequest { Items = [new SetItem("work/github", "password")], Reason = "deploy", Exposure = ["work/**"], ClientLabel = ApproverFixture.Agent, Vault = VaultPath, Session = "session-one" }, connection, Token),
                reply => reply.Method),
            "save" => Method(
                authority.SaveAsync(new SaveRequest { Item = "work/github", Field = "API_TOKEN", Reason = "rotate", Exposure = ["**"], ClientLabel = ApproverFixture.Agent, Vault = VaultPath, Session = "session-one" }, connection, Token),
                reply => reply.Method),
            "change" => Method(
                authority.ChangeItemAsync(
                    new ItemChangeRequest { Entry = "work/github", Change = ItemChangeRules.MarkNeedsUpdate, Reason = "old", Exposure = ["**"], ClientLabel = ApproverFixture.Agent, Vault = VaultPath, Session = "session-one" }, connection, Token),
                reply => reply.Method),
            "value" => Method(
                authority.RequestValueAsync(
                    new ValueRequest { Item = "work/github", Field = "API_TOKEN", Reason = "deploy", Exposure = ["**"], ClientLabel = ApproverFixture.Agent, Vault = VaultPath, Session = "session-one" }, connection, Token),
                reply => reply.Method),
            "agent-run" => Method(
                authority.ReleaseRunAsync(
                    new RunRequest { Program = program[0], Command = ["npm"], Directory = _directory, Project = "billing", Reason = "run", Exposure = ["**"], ClientLabel = ApproverFixture.Agent, Vault = VaultPath, Session = "session-one" },
                    connection,
                    Token),
                reply => reply.Method),
            "terminal-edit" => Method(
                authority.EditAsync(new EditRequest(new RemoveItem("work/github")) { Vault = VaultPath, Session = "session-one" }, connection, Token), reply => reply.Method),
            _ => throw new ArgumentOutOfRangeException(nameof(way), way, null),
        };

        await owner.HoldsAsync(1);
        Assert.False(answering.IsCompleted);
        Assert.Equal(way.StartsWith("terminal", StringComparison.Ordinal) ? UnlockWaitKind.Terminal : UnlockWaitKind.Agent, Assert.Single(authority.Line.WaitingForReload).Kind);
        Assert.Empty(authority.Line.Waiting);
        Assert.Equal(0, _channel.Asked);

        owner.Authority.Merge(_vault, Swap, _surface);
        Assert.NotEqual(AuditMethod.VaultChanged, await answering.WaitAsync(_wait, Token));
        Assert.Empty(authority.Line.WaitingForReload);
    }

    /// <summary>A bridge serving several vaults asks each without waiting first, so one that waits for a reload does not hold the others' answer.</summary>
    [Fact]
    public async Task AListingThatDoesNotWait_IsRefusedAtOnce()
    {
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        InFile(database => Edit(database, _github, _theirs));

        var listed = await client.ListAsync(new NamesRequest(["work/**"]) { ClientLabel = ApproverFixture.Agent, Vault = VaultPath, Session = "session-one", Waits = false }, Token).AsTask().WaitAsync(_wait, Token);
        var found = await client.FindAsync(new FindRequest(["work/**"], "git", null, null, null) { ClientLabel = ApproverFixture.Agent, Vault = VaultPath, Session = "session-one", Waits = false }, Token).AsTask().WaitAsync(_wait, Token);

        Assert.Equal([AuditMethod.VaultChanged, AuditMethod.VaultChanged], [listed!.Refusal, found!.Refusal]);
        Assert.Empty(owner.Authority.Line.WaitingForReload);
    }

    /// <summary>Adds a field to the login as another program does, with none of keypaste's own data about it.</summary>
    private void AddField(string field) => InFile(database =>
    {
        Edit(database, _github, _theirs);
        Entry(database, _github).Strings.Set(field, new KeePassLib.Security.ProtectedString(true, "otpauth://totp/x?secret=JBSWY3DPEHPK3PXP"));
    });

    private static async Task<AuditMethod?> Method<T>(ValueTask<T> answering, Func<T, AuditMethod?> method) => method(await answering);

    private static (string? Decision, string? Method) Decided(System.Text.Json.JsonElement line) =>
        (line.GetProperty("decision").GetString(), line.GetProperty("method").GetString());

    /// <summary>The one line the log holds of a credential request, once it is written.</summary>
    private async Task<System.Text.Json.JsonElement> LineAsync()
    {
        for (var left = _wait; ; left -= TimeSpan.FromMilliseconds(20))
        {
            var lines = _log.Lines().Where(line => line.GetProperty("tool").GetString() == AuditTools.Credential).ToList();

            if (lines.Count > 0 || left <= TimeSpan.Zero)
            {
                return Assert.Single(lines);
            }

            await Task.Delay(20, Token);
        }
    }

    /// <summary>Whatever a requester whose connection may be gone read, it was no value.</summary>
    private static async Task AnsweredOrDroppedAsync(Task<CredentialReply?> pending)
    {
        try
        {
            Assert.Null((await pending.WaitAsync(_wait, Token))?.Value);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Its connection ended with it.
        }
    }
}
