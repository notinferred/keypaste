using System.Text;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The owner merging another program's save, over a real pipe to a real vault: requests waiting from the
/// other program's save until the merged copy is saved, every grant ended and every request waiting on a person withdrawn as
/// merged, the next request answered from the merged copy and asked again, and one line naming items and never a value.
/// </summary>
[Trait("Level", "Integration")]
public sealed partial class SessionAuthorityMergeTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _surface = "keypaste app";
    private const string _mine = "MERGE-MINE-SENTINEL-5d2e";
    private const string _theirs = "MERGE-THEIRS-SENTINEL-a91c";

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);
    private static readonly EntryName _github = new("work", "github");
    private static readonly EntryName _stripe = new("work", "stripe");

    /// <summary>When the vault the owner holds stamps its changes, on a clock that never moves.</summary>
    private static readonly DateTime _now = new(2026, 7, 26, 14, 3, 11, DateTimeKind.Utc);

    /// <summary>When the other program saves an edit unless a test names its own time, a minute after the vault's changes.</summary>
    private static readonly DateTime _theirEdit = _now.AddMinutes(1);

    private readonly ManualClock _clock = new(new DateTimeOffset(_now));
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-authority-merge-").FullName;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly FakeChannel _channel = new();
    private readonly FakeAgentRules _settings = new();
    private Action? _duringWrite;
    private Vault _vault;

    public SessionAuthorityMergeTests()
    {
        _log = new OwnerLog(_directory);

        using (var seed = ClaimedVault.Create(VaultPath, _master, _clock))
        {
            seed.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = "github-0" });
            seed.AddEntry(new VaultEntry { GroupPath = _stripe.GroupPath, Title = _stripe.Title, Password = "stripe-0" });
            Assert.True(seed.WriteRecord(new EntryName(ReservedGroups.Agents, ApproverFixture.Agent), AcafIds.Agent, "acaf", """{"acaf":1,"mode":"automatic"}"""));
            seed.Save();
        }

        _vault = ClaimedVault.Open(VaultPath, _master, _clock);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _vault.Dispose();
        _lifetime.Dispose();
        _log.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task Agents_WaitFromAnotherProgramsSave_UntilTheMergedCopyIsSaved()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        await using var late = await owner.AttachAsync();

        Assert.Equal("github-0", (await client.RequestAsync(Request(_github), Token))!.Value);

        InFile(database => Edit(database, _github, _theirs));
        var beforeTheMerge = client.RequestAsync(Request(_github), Token).AsTask();
        await owner.HoldsAsync(1);

        // A change the owner's save refused because the file changed, which the merge carries.
        Update(_stripe, _mine);
        Assert.Throws<VaultChangedOnDiskException>(_vault.Save);

        Task<CredentialReply?>? whileSaving = null;
        var merged = await Task.Run(
            () => owner.Authority.Merge(_vault, Swap, _surface, open => open.MergeAnotherSave(
                waitBetweenAttempts: null,
                duringAttempt: _ => whileSaving ??= HeldNow(owner, late))),
            Token);

        Assert.Equal(VaultMergeSaveOutcome.Saved, merged.Outcome);

        foreach (var waited in new[] { beforeTheMerge, whileSaving! })
        {
            var reply = await waited.WaitAsync(_wait, Token);
            Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), (reply!.Decision, reply.Method));
            Assert.Equal(_theirs, reply.Value);
            Assert.Equal("session-one", reply.Session);
        }

        Assert.Equal(3, _channel.Asked);
        Assert.Equal(_mine, _vault.Find(_stripe)!.Password);
    }

    [Fact]
    public async Task ARequestWaitingOnAPerson_IsWithdrawn_AndRecordedAsMerged()
    {
        _channel.Hold = true;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var pending = client.RequestAsync(Request(_github), Token);
        await _channel.Waiting.WaitAsync(_wait, Token);

        InFile(database => Edit(database, _stripe, _theirs));
        var merged = owner.Authority.Merge(_vault, Swap, _surface);
        var reply = await pending.AsTask().WaitAsync(_wait, Token);

        Assert.Equal(VaultMergeSaveOutcome.Updated, merged.Outcome);
        Assert.True(_channel.Withdrawn);
        Assert.Equal((AuditDecision.Denied, AuditMethod.VaultChanged), (reply!.Decision, reply.Method));
        Assert.Equal("the vault was merged with another program's save before anybody answered", reply.Reason);
        Assert.Null(reply.Value);
        Assert.True(_lifetime.IsLive);

        var line = Assert.Single(_log.Lines());
        Assert.Equal(AuditTools.Credential, line.GetProperty("tool").GetString());
        Assert.Equal("vault-changed", line.GetProperty("method").GetString());
        Assert.Equal("the vault was merged with another program's save before anybody answered", line.GetProperty("reason").GetString());
    }

    /// <summary>
    /// A merge the owner saved writes one line, naming the item changed in both copies and the one kept against a deletion, and no
    /// value from either copy.
    /// </summary>
    [Fact]
    public async Task ASavedMerge_IsRecordedOnOneLine_NamingItemsAndNeverAValue()
    {
        await using var owner = Owner.Start(this);
        Update(_github, _mine);
        Update(_stripe, _mine);
        InFile(database =>
        {
            var later = _now.AddHours(1);
            Edit(database, _github, _theirs, later);
            Purge(database, _stripe, later);
        });

        var merged = owner.Authority.Merge(_vault, Swap, _surface);

        Assert.Equal(VaultMergeSaveOutcome.Saved, merged.Outcome);
        Assert.True(merged.Recorded);
        Assert.Equal([new MergeConflict(_github, OpenCopyCurrent: false)], merged.Report!.Conflicts);
        Assert.Equal([new MergeKeptItem(_stripe, DeletedInFile: true, Recycled: true)], merged.Report.Kept);

        var line = Assert.Single(_log.Lines());
        Assert.Equal(AuditTools.Merge, line.GetProperty("tool").GetString());
        Assert.Equal("keypaste", line.GetProperty("actor").GetString());
        Assert.Equal(("granted", "merged"), (line.GetProperty("decision").GetString(), line.GetProperty("method").GetString()));
        Assert.Equal(_surface, line.GetProperty("client").GetProperty("name").GetString());
        Assert.Equal("session-one", line.GetProperty("session").GetString());
        Assert.Equal(["work/github", "work/stripe"], line.GetProperty("entries").EnumerateArray().Select(entry => entry.GetString()));
        Assert.Equal(
            "merged another program's save with the changes this copy held, and saved it: 1 item changed in both copies; 1 item kept against a deletion",
            line.GetProperty("reason").GetString());

        var text = _log.Text();
        Assert.DoesNotContain(_mine, text, StringComparison.Ordinal);
        Assert.DoesNotContain(_theirs, text, StringComparison.Ordinal);
        Assert.DoesNotContain("github-0", text, StringComparison.Ordinal);
        Assert.DoesNotContain("stripe-0", text, StringComparison.Ordinal);
    }

    /// <summary>A retired agent record the other program changed is merged like any entry, and the line says nothing of settings, since no request reads that record.</summary>
    [Fact]
    public async Task AMergeChangingARetiredAgentRecord_CarriesIt_AndItsLineSaysNothingOfSettings()
    {
        const string changed = """{"acaf":1,"mode":"ask"}""";
        await using var owner = Owner.Start(this);
        Update(_stripe, _mine);
        InFile(database =>
        {
            var agent = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == ApproverFixture.Agent);
            agent.CreateBackup(database);
            agent.Strings.Set("acaf", new ProtectedString(false, changed));
            agent.LastModificationTime = _now.AddHours(1);
        });

        var merged = owner.Authority.Merge(_vault, Swap, _surface);

        Assert.Equal(VaultMergeSaveOutcome.Saved, merged.Outcome);
        Assert.Contains(changed, _vault.ReadRecords(ReservedGroups.Agents, "acaf").Select(record => record.Value));
        Assert.Equal(
            "merged another program's save with the changes this copy held, and saved it",
            Assert.Single(_log.Lines()).GetProperty("reason").GetString());
    }

    /// <summary>
    /// A terminal's edit whose save merged another program's change of the same item says whether the value it replaced is still in
    /// history, where the merge keeps the other program's version past the vault's limit first.
    /// </summary>
    [Theory]
    [InlineData(10, 1, true)]
    [InlineData(2, 1, true)]
    [InlineData(2, 2, false)]
    [InlineData(1, 1, false)]
    public async Task AnEditMergedWithAnotherProgramsChange_SaysWhetherHistoryKeptWhatItReplaced(int limit, int changes, bool isKept)
    {
        InFile(database => database.HistoryMaxItems = limit);
        Swap(ClaimedVault.Open(VaultPath, _master, _clock));
        _channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        _duringWrite = () =>
        {
            foreach (var change in Enumerable.Range(1, changes))
            {
                InFile(database => Edit(database, _github, $"{_theirs}-{change}", _now.AddMinutes(change)));
            }
        };

        var reply = await client.EditAsync(new EditRequest(new SetPassword(_github, NewSecret.Of(_mine))) { Vault = VaultPath, Session = "session-one" }, Token);

        Assert.Equal(AuditDecision.Granted, reply!.Decision);
        Assert.Equal(isKept, _vault.ReadHistory(_github)!.Any(version => version.Fields.Password == "github-0"));
        Assert.Equal(isKept ? null : "The version this edit replaced wasn't kept: the item didn't fit this vault's history limits, which count attachments.", reply.Done!.HistoryNote);
    }

    /// <summary>A second request made from inside the merge, which runs on a thread of its own, waiting before the merge goes on.</summary>
    private Task<CredentialReply?> HeldNow(Owner owner, ApproverClient client)
    {
        var asked = client.RequestAsync(Request(_github), Token).AsTask();
        owner.HoldsAsync(2).GetAwaiter().GetResult();
        return asked;
    }

    private CredentialRequest Request(EntryName entry) => new()
    {
        Entry = $"{entry.GroupPath}/{entry.Title}",
        Field = "password",
        Reason = "deploy billing",
        Exposure = ["work/**"],
        ClientLabel = ApproverFixture.Agent,
        Vault = VaultPath,
        Session = "session-one",
    };

    /// <summary>Puts the merged copy in place of the open one, as an owner does under its edit gate.</summary>
    private bool Swap(Vault merged)
    {
        var replaced = Interlocked.Exchange(ref _vault, merged);
        replaced.Dispose();
        return true;
    }

    /// <summary>Makes an edit an owner was asked for, and saves it.</summary>
    private AgentSave Write(Func<Vault, bool> edit)
    {
        _duringWrite?.Invoke();
        return OwnersWrite.Merging(_vault, edit, merged => Swap(merged));
    }

    private void Update(EntryName name, string password) =>
        Assert.True(_vault.UpdateEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title, Password = password }));

    /// <summary>Changes the vault's file as another KeePass program would, and saves it there.</summary>
    private void InFile(Action<PwDatabase> work)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(_master), false));
        PwDatabase database = new();

        try
        {
            database.Open(IOConnectionInfo.FromPath(VaultPath), key, null);
            work(database);
            database.Save(null);
        }
        finally
        {
            database.Close();
        }
    }

    /// <summary>An edit as KeePass saves one: the entry as it was into its history, then the change, stamped as given or at <see cref="_theirEdit"/>.</summary>
    private static void Edit(PwDatabase database, EntryName name, string password, DateTime? at = null)
    {
        var entry = Entry(database, name);
        entry.CreateBackup(database);
        entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, password));
        entry.LastModificationTime = at ?? _theirEdit;
    }

    /// <summary>Deletes an entry for good as KeePass does, leaving its tombstone.</summary>
    private static void Purge(PwDatabase database, EntryName name, DateTime at)
    {
        var entry = Entry(database, name);
        entry.ParentGroup.Entries.Remove(entry);
        database.DeletedObjects.Add(new PwDeletedObject(entry.Uuid, at));
    }

    private static PwEntry Entry(PwDatabase database, EntryName name) =>
        database.RootGroup.GetEntries(true).Single(entry =>
            entry.Strings.ReadSafe(PwDefs.TitleField) == name.Title && entry.ParentGroup.Name == name.GroupPath);

    /// <summary>The owner's server for this unlock, listening on a pipe of its own, its vault the test's open copy.</summary>
    private sealed class Owner : IAsyncDisposable
    {
        private readonly ServedOwner _served;
        private readonly string _vault;

        private Owner(ServedOwner served, string vault)
        {
            _served = served;
            _vault = vault;
        }

        internal SessionAuthority Authority => _served.Authority;

        /// <summary>Waits until that many requests wait in the line for a reload.</summary>
        internal Task HoldsAsync(int count) =>
            Eventually.HoldsAsync(() => Authority.Line.WaitingForReload.Count == count, _wait, () => $"{Authority.Line.WaitingForReload.Count} waiting for a reload, not {count}");

        internal static Owner Start(SessionAuthorityMergeTests test, TimeProvider? clock = null)
        {
            return new Owner(
                ServedOwner.Listen(new SessionServerOptions
                {
                    Vault = VaultIdentity.Of(test._directory, test.VaultPath),
                    Lifetime = test._lifetime,
                    CurrentLifetime = () => test._lifetime,
                    UnlockedFor = lifetime => ReferenceEquals(lifetime, test._lifetime) && lifetime.IsLive ? Volatile.Read(ref test._vault) : null,
                    Channel = test._channel,
                    Rules = test._settings,
                    Audit = () => test._log.Log,
                    Clock = clock ?? TimeProvider.System,
                    WriteEdit = (_, edit) => test.Write(edit),
                }),
                test.VaultPath);
        }

        internal async Task<ApproverClient> AttachAsync(string? bridge = null, string? label = ApproverFixture.Agent)
        {
            var client = await ApproverClient.TryConnectAsync(_served.PipeName, _wait, Token);
            Assert.NotNull(client);
            Assert.True((await client.AttachAsync(new AttachRequest(_vault) { Bridge = bridge, Client = new AttachClient("claude-code", null, label) }, Token))?.Attached);
            return client;
        }

        public ValueTask DisposeAsync() => _served.DisposeAsync();
    }
}
