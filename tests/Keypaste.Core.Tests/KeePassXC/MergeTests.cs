using System.Security.Cryptography;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>keypaste merges a save real KeePassXC made to the file it holds, and KeePassXC then reads every change both kept.</summary>
/// <remarks>
/// The merge's rules are <c>VaultMergeTests</c>' and <c>VaultMergeSaveTests</c>', whose other program is KeePassLib; here it is KeePassXC
/// itself. A merge keeps the newer of two versions by its stamp, which has whole seconds. keypaste stamps an edit at least a second after the version
/// it replaces, so a test seeds stamps an hour away to order an edit before KeePassXC's, and waits for the next second only to order KeePassXC's
/// after keypaste's, as KeePassXC stamps with its own clock.
/// </remarks>
[Trait("Level", "Process")]
public sealed class MergeTests
{
    private static readonly EntryName _stripe = new("work", "stripe");
    private static readonly EntryName _github = new("work", "github");
    private static readonly DateTime _anHourAgo = WholeSecond(DateTime.UtcNow.AddHours(-1));
    private static readonly DateTime _inAnHour = WholeSecond(DateTime.UtcNow.AddHours(1));

    [Fact]
    public void KeePassXCs_save_to_one_item_and_the_apps_edit_of_another_are_both_kept()
    {
        using var file = Seeded();
        using var open = file.Open();
        Update(open, _stripe, "mine");

        Edit(file, "work/github", "-u", "kpxc-user");
        var merged = Merge(open);

        Assert.True(merged.Report!.TookFromOpenCopy);
        AssertReads(file, "work/stripe", "Password", "mine");
        AssertReads(file, "work/github", "UserName", "kpxc-user");
    }

    /// <summary>KeePassXC writes nothing KeePassLib skips, so its save merged says nothing of another program's data.</summary>
    [Fact]
    public void KeePassXCs_save_holds_nothing_the_merged_save_leaves_out()
    {
        using var file = Seeded();
        using var open = file.Open();
        Update(open, _stripe, "mine");

        Edit(file, "work/github", "-u", "kpxc-user");

        Assert.Null(Merge(open).LeftBehind);
    }

    [Fact]
    public void KeePassXCs_save_keeps_the_count_of_keypastes_saves_and_the_merged_save_counts_on_from_it()
    {
        using var file = Seeded();
        using var open = file.Open();
        Update(open, _stripe, "mine");

        Edit(file, "work/github", "-u", "kpxc-user");
        using (var read = Vault.OpenReadOnly(file.Path_, KeePassXcCli.Password))
        {
            Assert.Equal(1, read.SaveCount);
        }

        var merged = open.MergeAnotherSave();
        using var copy = merged.Copy;

        Assert.Equal(VaultMergeSaveOutcome.Saved, merged.Outcome);
        Assert.Equal(2, copy!.SaveCount);
        file.AssertKdbx4();
    }

    // Which version is newer is read from the stamp KeePassXC wrote, since not every KeePassXC moves it on a CLI edit; a tie keeps the open copy's.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void One_item_both_changed_keeps_the_version_stamped_later_current_and_the_other_in_its_history(bool keePassXcFirst)
    {
        using var file = Seeded(keePassXcFirst ? _inAnHour : _anHourAgo);
        using var open = file.Open();
        if (keePassXcFirst)
        {
            EditPassword(file, "work/stripe", "kpxc-value");
            Update(open, _stripe, "app-value");
        }
        else
        {
            Update(open, _stripe, "app-value");
            WaitPastTheSecondOf(open, _stripe);
            EditPassword(file, "work/stripe", "kpxc-value");
        }

        var appIsNewer = Stamp(file, "stripe") <= WholeSecond(open.ReadTimes(_stripe)!.Modified.UtcDateTime);

        var merged = Merge(open);

        Assert.Contains(merged.Report!.Conflicts, conflict => conflict.Item == _stripe && conflict.OpenCopyCurrent == appIsNewer);
        AssertReads(file, "work/stripe", "Password", appIsNewer ? "app-value" : "kpxc-value");
        Assert.Contains(appIsNewer ? "kpxc-value" : "app-value", HistoryValues(file, "stripe"));
    }

    [Fact]
    public void The_app_and_KeePassXC_changing_different_fields_of_one_item_keep_both_changes()
    {
        using var file = Seeded(_anHourAgo);
        using var open = file.Open();
        Update(open, _stripe, "app-password");
        WaitPastTheSecondOf(open, _stripe);
        Edit(file, "work/stripe", "--url", "https://kpxc.example");

        Merge(open);

        Assert.Equal(["app-password", "https://kpxc.example"], KeePassXcCli.Show(file.Path_, "work/stripe", "Password", "URL"));
    }

    [Fact]
    public void An_item_KeePassXC_purged_goes_unless_the_app_changed_it_and_one_KeePassXC_recycled_keeps_the_apps_edit_in_the_bin()
    {
        using var file = new KeePassXcVault();
        using (var vault = file.Create())
        {
            foreach (var title in new[] { "untouched", "edited", "recycled" })
            {
                vault.AddEntry(new VaultEntry { GroupPath = "work", Title = title, Password = $"{title}-0" });
            }

            vault.Save();
        }

        using var open = file.Open();
        Update(open, new EntryName("work", "edited"), "edited-by-app");
        foreach (var title in new[] { "untouched", "edited" })
        {
            KeePassXcCli.Run("rm", file.Path_, $"work/{title}");
            KeePassXcCli.Run("rm", file.Path_, $"Recycle Bin/{title}");
        }

        // KeePassXC recycles first, so the app's edit after it is stamped no earlier, and a tie keeps the open copy's.
        KeePassXcCli.Run("rm", file.Path_, "work/recycled");
        Update(open, new EntryName("work", "recycled"), "recycled-by-app");

        var merged = Merge(open);

        var tree = KeePassXcCli.Run("ls", file.Path_, "-R", "-f").Split('\n');
        Assert.DoesNotContain(tree, line => line.EndsWith("/untouched", StringComparison.Ordinal));
        Assert.Contains(merged.Report!.Kept, kept => kept.Item.Title == "edited" && kept.DeletedInFile);
        Assert.Contains(tree, line => line.EndsWith("/edited", StringComparison.Ordinal));
        Assert.Equal(["recycled-by-app"], KeePassXcCli.Show(file.Path_, "Recycle Bin/recycled", "Password"));
    }

    [Fact]
    public void An_attachment_KeePassXC_added_survives_the_merge_byte_for_byte()
    {
        using var file = Seeded();
        var statement = Path.Combine(file.Directory_, "statement.bin");
        File.WriteAllBytes(statement, System.Security.Cryptography.RandomNumberGenerator.GetBytes(4096));
        using var open = file.Open();
        Update(open, _stripe, "mine");

        KeePassXcCli.Run("attachment-import", file.Path_, "work/github", "statement.bin", statement);
        Merge(open);

        var exported = Path.Combine(file.Directory_, "statement.out");
        KeePassXcCli.Run("attachment-export", file.Path_, "work/github", "statement.bin", exported);
        Assert.Equal(File.ReadAllBytes(statement), File.ReadAllBytes(exported));
        AssertReads(file, "work/stripe", "Password", "mine");
    }

    [Fact]
    public void Items_KeePassXC_only_restamped_while_saving_another_gain_no_history()
    {
        using var file = Seeded();
        using var open = file.Open();
        var historyBefore = HistoryValues(file, "github").Count;
        Update(open, _stripe, "mine");

        Edit(file, "work/stripe", "--notes", "kpxc-notes");
        var merged = Merge(open);

        Assert.DoesNotContain(merged.Report!.Conflicts, conflict => conflict.Item == _github);
        Assert.Equal(historyBefore, HistoryValues(file, "github").Count);
    }

    /// <summary>
    /// A scoped token 1.0.0 revoked, a newer version of its record with no verifier, stays revoked when KeePassXC merges a copy still
    /// holding the verifier, into the file or the file into it: a computer still on 1.0.0 verifies against the merged record (SECURITY law 14).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_revoked_token_stays_revoked_when_KeePassXC_merges_a_copy_still_holding_it_either_way_round(bool intoTheFile)
    {
        using var file = new KeePassXcVault();
        var older = Path.Combine(file.Directory_, "older.kdbx");
        var record = new EntryName(ReservedGroups.Tokens, "t7d2e");
        const string revokedNotes = """{"v":1,"scopes":["read:a/dev/*"],"expires":"2026-12-01T00:00:00Z","revoked":"2026-11-15T00:00:00Z"}""";
        using (var vault = file.Create())
        {
            vault.AddEntry(new VaultEntry
            {
                GroupPath = record.GroupPath,
                Title = record.Title,
                Username = "ci",
                Password = new string('v', 43),
                Notes = """{"v":1,"scopes":["read:a/dev/*"],"expires":"2026-12-01T00:00:00Z"}""",
            });
            vault.Save();
        }

        Restamp(file, _anHourAgo);
        File.Copy(file.Path_, older);
        using (var vault = file.Open())
        {
            Assert.True(vault.UpdateEntry(vault.Find(record)! with { Password = string.Empty, Notes = revokedNotes }));
            vault.Save();
        }

        var (target, source) = intoTheFile ? (file.Path_, older) : (older, file.Path_);
        Assert.Equal(0, KeePassXcCli.Try(KeePassXcCli.Password, ["merge", "-q", "-s", target, source]).Exit);

        using var merged = ClaimedVault.Open(target, KeePassXcCli.Password);
        var token = merged.Find(record)!;
        Assert.Equal((string.Empty, revokedNotes), (token.Password, token.Notes));
    }

    /// <summary>
    /// G9: <c>keypaste approve</c> narrows an agent, then a sync tool moves an older copy KeePassXC saved over the file, and its watch
    /// merges it: the narrowing holds, its count of rule changes current with the older record in history, and KeePassXC's edit kept.
    /// </summary>
    [Fact]
    public async Task An_older_KeePassXC_copy_moved_over_the_file_keeps_an_agent_keypaste_approve_narrowed_narrowed()
    {
        using var file = Seeded();
        var older = Path.Combine(file.Directory_, "older.kdbx");
        await using var approver = HeldApprover.Start(file);

        Assert.True(approver.Narrow(FieldCategory.CustomField, CategoryRule.Ask, out var said), said);
        File.Copy(file.Path_, older);
        Edit(older, "work/github", "-u", "kpxc-user");
        Assert.True(approver.Narrow(FieldCategory.Password, CategoryRule.Block, out said), said);

        File.Move(older, file.Path_, overwrite: true);
        var merged = await approver.MergeAsync();

        Assert.Equal(VaultMergeSaveOutcome.Saved, merged.Outcome);
        Assert.True(approver.Rules.TryRead(out var rules, out var problem), problem);
        Assert.Equal(CategoryRule.Block, rules.RuleFor(ApproverFixture.Agent, FieldCategory.Password));
        var blocked = await approver.RequestAsync(_stripe);
        Assert.Equal((AuditDecision.Denied, AuditMethod.Blocked), (blocked!.Decision, blocked.Method));

        file.AssertKdbx4();
        var count = KeePassXcCli.Export(file.Path_).Descendants("Entry")
            .Single(entry => KeePassXcVault.StringValue(entry, "Title")?.StartsWith(SealedAgentRules.KeyTitle + "-", StringComparison.Ordinal) == true
                && entry.Parent?.Name.LocalName == "Group");
        Assert.Equal("2", KeePassXcVault.StringValue(count, SealedAgentRules.CountField));
        Assert.Contains("1", count.Element("History")!.Elements("Entry").Select(version => KeePassXcVault.StringValue(version, SealedAgentRules.CountField)));
        Assert.Equal(["kpxc-user"], KeePassXcCli.Show(file.Path_, "work/github", "UserName"));
    }

    /// <summary>
    /// G10: KeePassXC saves while <c>keypaste approve</c> serves a bridge: the next request is refused as <c>vault-changed</c>, and once its
    /// watch merges the save the one after is served from the merged copy, asked again, in the same session.
    /// </summary>
    [Fact]
    public async Task KeePassXCs_save_while_keypaste_approve_serves_is_refused_then_served_merged_in_the_same_session()
    {
        using var file = Seeded();
        await using var approver = HeldApprover.Start(file);
        Assert.Equal("stripe-0", (await approver.RequestAsync(_stripe))!.Value);

        EditPassword(file, "work/stripe", "kpxc-value");
        var refused = await approver.RequestAsync(_stripe);
        var merged = await approver.MergeAsync();
        var served = await approver.RequestAsync(_stripe);

        Assert.Equal((AuditDecision.Denied, AuditMethod.VaultChanged), (refused!.Decision, refused.Method));
        Assert.Null(refused.Value);
        Assert.Equal(VaultMergeSaveOutcome.Updated, merged.Outcome);
        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), (served!.Decision, served.Method));
        Assert.Equal("kpxc-value", served.Value);
        Assert.Equal(HeldApprover.Session, served.Session);
        Assert.Equal(2, approver.Asked);
    }

    private static KeePassXcVault Seeded(DateTime? stamped = null)
    {
        var file = new KeePassXcVault();
        using (var vault = file.Create())
        {
            vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "stripe", Username = "user", Password = "stripe-0" });
            vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "github", Username = "user", Password = "github-0" });
            vault.Save();
        }

        if (stamped is { } at)
        {
            Restamp(file, at);
        }

        return file;
    }

    /// <summary>Stamps every item as last changed at this time, as a copy whose clock read it would have.</summary>
    private static void Restamp(KeePassXcVault file, DateTime at) =>
        ForeignEdit.InFile(file.Path_, KeePassXcCli.Password, database =>
        {
            foreach (var entry in database.RootGroup.GetEntries(true))
            {
                entry.LastModificationTime = at;
            }
        });

    /// <summary>Waits for the second after the open copy's stamp of this item, the first a later edit can be stamped in.</summary>
    private static void WaitPastTheSecondOf(Vault open, EntryName name)
    {
        var next = WholeSecond(open.ReadTimes(name)!.Modified.UtcDateTime).AddSeconds(1);
        for (var left = next - DateTime.UtcNow; left > TimeSpan.Zero; left = next - DateTime.UtcNow)
        {
            Thread.Sleep(left + TimeSpan.FromMilliseconds(1));
        }
    }

    private static void Update(Vault vault, EntryName name, string password) =>
        Assert.True(vault.UpdateEntry(name, new VaultEntry { GroupPath = name.GroupPath, Title = name.Title, Username = "user", Password = password }));

    private static void Edit(KeePassXcVault file, string entry, params string[] change) => Edit(file.Path_, entry, change);

    private static void Edit(string vault, string entry, params string[] change) => KeePassXcCli.Run("edit", vault, [.. change, entry]);

    // keepassxc-cli reads the vault's password, then the new one twice.
    private static void EditPassword(KeePassXcVault file, string entry, string password) =>
        Assert.Equal(0, KeePassXcCli.Try($"{KeePassXcCli.Password}\n{password}\n{password}", ["edit", "-q", "-p", file.Path_, entry]).Exit);

    /// <summary>Merges KeePassXC's save into the open copy and saves the result, which KeePassXC must still open as KDBX 4.</summary>
    private static VaultMergeSave Merge(Vault open)
    {
        var merged = open.MergeAnotherSave();
        merged.Copy?.Dispose();
        Assert.Equal((VaultMergeSaveOutcome.Saved, string.Empty), (merged.Outcome, merged.Reason));
        return merged;
    }

    private static void AssertReads(KeePassXcVault file, string entry, string attribute, string value)
    {
        file.AssertKdbx4();
        Assert.Equal([value], KeePassXcCli.Show(file.Path_, entry, attribute));
    }

    private static DateTime WholeSecond(DateTime at) => new(at.Ticks - (at.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);

    /// <summary>When KeePassXC's file says the item was last changed, outside its history.</summary>
    /// <remarks>A KDBX 4 export writes a time as base64 of its seconds since 0001-01-01; an older one as ISO 8601.</remarks>
    private static DateTime Stamp(KeePassXcVault file, string title)
    {
        var written = KeePassXcVault.Entry(file.Current(), title).Element("Times")!.Element("LastModificationTime")!.Value;
        Span<byte> seconds = stackalloc byte[8];
        return Convert.TryFromBase64String(written, seconds, out var length) && length == 8
            ? DateTime.SpecifyKind(DateTime.MinValue.AddSeconds(BitConverter.ToInt64(seconds)), DateTimeKind.Utc)
            : DateTime.Parse(
                written,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
    }

    private static HashSet<string> HistoryValues(KeePassXcVault file, string title)
    {
        var entry = KeePassXcCli.Export(file.Path_).Descendants("Entry").First(e => KeePassXcVault.StringValue(e, "Title") == title);
        return entry.Element("History")?.Descendants("Value").Select(v => v.Value).ToHashSet() ?? [];
    }
    /// <summary>
    /// <c>keypaste approve</c>'s owner as it composes one: the vault it holds, its sealed agent settings, its server on a pipe of its
    /// own and its file watch, on a clock the test moves so the watch merges when the test says.
    /// </summary>
    private sealed class HeldApprover : IAsyncDisposable
    {
        internal const string Session = "session-one";

        private static readonly TimeSpan _wait = TimeSpan.FromSeconds(30);

        private readonly SessionLifetime _lifetime = new(Session);
        private readonly ManualClock _clock = new();
        private readonly FakeChannel _channel = new() { Answer = ApprovalAnswer.ApprovedOnce };
        private readonly CancellationTokenSource _stop = new();
        private readonly OwnerLog _log;
        private readonly HeldVault _held;
        private readonly SessionServer _server;
        private readonly VaultFileWatch _watch;
        private readonly Task _running;
        private readonly string _pipe = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        private readonly string _vault;
        private ApproverClient? _client;

        private HeldApprover(KeePassXcVault file)
        {
            _vault = file.Path_;
            _log = new OwnerLog(file.Directory_);
            // The held vault owns the copy it is given and disposes whichever copy it ends with.
#pragma warning disable CA2000
            _held = new HeldVault(file.Open(), _lifetime, _clock);
#pragma warning restore CA2000
            var identity = VaultIdentity.Of(file.Directory_, file.Path_);
            Rules = new SealedAgentRules(AgentRulesFile.For(file.Directory_, identity), () => _held.Open, _held.Save);
            _server = SessionServer.Listen(_pipe, new SessionServerOptions
            {
                Vault = identity,
                Lifetime = _lifetime,
                CurrentLifetime = () => _lifetime,
                UnlockedFor = _held.UnlockedFor,
                Channel = _channel,
                Rules = Rules,
                Audit = () => _log.Log,
            });
            _held.MergeThrough(_server.Authority, "keypaste approve");
            _watch = new VaultFileWatch(_held);
            _running = _server.RunAsync(_stop.Token);
        }

        internal SealedAgentRules Rules { get; }

        internal int Asked => _channel.Asked;

        internal static HeldApprover Start(KeePassXcVault file) => new(file);

        /// <summary>Narrows the agent's rule for a category, as <c>keypaste clients</c> asks the approver to.</summary>
        internal bool Narrow(FieldCategory category, CategoryRule rule, out string said) =>
            _server.Authority.ChangeRules(ApproverFixture.Agent, rules => rules.Narrowing(ApproverFixture.Agent, category, rule), RequestRecords.RulesClient, out said).Changed;

        /// <summary>Moves the clock past the watch's poll and waits for the merge it starts.</summary>
        internal async Task<VaultMergeSave> MergeAsync()
        {
            var merged = new TaskCompletionSource<VaultMergeSave>(TaskCreationOptions.RunContinuationsAsynchronously);
            _held.Merged += (_, result) => merged.TrySetResult(result);
            _clock.Advance(VaultFileWatch.Poll);
            return await merged.Task.WaitAsync(_wait, Token);
        }

        internal async Task<CredentialReply?> RequestAsync(EntryName entry)
        {
            if (_client is null)
            {
                _client = await ApproverClient.TryConnectAsync(_pipe, _wait, Token);
                Assert.NotNull(_client);
                Assert.True((await _client.AttachAsync(new AttachRequest(_vault), Token))?.Attached);
            }

            return await _client.RequestAsync(new CredentialRequest
            {
                Entry = $"{entry.GroupPath}/{entry.Title}",
                Field = "password",
                Reason = "deploy billing",
                Exposure = ["work/**"],
                ClientLabel = ApproverFixture.Agent,
                Vault = _vault,
                Session = Session,
            }, Token);
        }

        private static CancellationToken Token => TestContext.Current.CancellationToken;

        public async ValueTask DisposeAsync()
        {
            if (_client is not null)
            {
                await _client.DisposeAsync();
            }

            _lifetime.End();
            await _stop.CancelAsync();

            try
            {
                await _running;
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // Tearing the listener down is how it stops.
            }

            _watch.Dispose();
            _server.Dispose();
            _held.Dispose();
            _log.Dispose();
            _lifetime.Dispose();
            _stop.Dispose();
        }
    }
}
