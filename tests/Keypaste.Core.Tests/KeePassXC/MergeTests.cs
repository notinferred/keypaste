using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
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

    /// <summary>KeePassXC's edit keeps the version both copies share without its hidden data; the other copy still tells that it alone changed the type.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_type_a_later_keypaste_gave_stays_beside_KeePassXCs_edit_of_a_copy(bool editedCopyIsTheVault)
    {
        using var file = Seeded();

        using (var vault = file.Open())
        {
            vault.SetFields(_stripe, [new FieldWrite("Phrase", "made up words", Type: FieldType.Secret)]);
            vault.Save();
        }

        var copy = Path.Combine(file.Directory_, "vault (conflicted copy 2026-11-09 120000).kdbx");
        File.Copy(file.Path_, copy);
        var (edited, typed) = editedCopyIsTheVault ? (file.Path_, copy) : (copy, file.Path_);
        ForeignEdit.Apply(typed, KeePassXcCli.Password, "stripe", DateTime.UtcNow.AddSeconds(2), entry =>
            entry.CustomData.Set("keypaste.fields", entry.CustomData.Get("keypaste.fields").Replace("\"secret\"", "\"seed-phrase\"", StringComparison.Ordinal)));
        KeePassXcCli.Run("edit", edited, "work/stripe", "-u", "kpxc-user");

        using (var open = file.Open())
        {
            var merged = open.MergeConflictedCopy(copy, save: true);
            merged.Copy?.Dispose();
            Assert.Equal(VaultMergeSaveOutcome.Saved, merged.Outcome);
        }

        AssertReads(file, "work/stripe", "UserName", "kpxc-user");
        Assert.Contains("\"seed-phrase\"", ForeignEdit.Read(file.Path_, KeePassXcCli.Password, database =>
            database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe("Title") == "stripe").CustomData.Get("keypaste.fields")), StringComparison.Ordinal);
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

    // Which version is newer is read from the stamp KeePassXC wrote, since not every KeePassXC moves it on a CLI edit; in a tie the versions' content decides.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void One_item_both_changed_keeps_the_version_stamped_later_current_and_the_other_in_its_history(bool keePassXcFirst)
    {
        using var file = Seeded(keePassXcFirst ? _inAnHour : _anHourAgo);
        using var open = file.Open(BehindThisMachine());
        if (keePassXcFirst)
        {
            EditPassword(file, "work/stripe", "kpxc-value");
            Update(open, _stripe, "app-value");
        }
        else
        {
            Update(open, _stripe, "app-value");
            EditPassword(file, "work/stripe", "kpxc-value");
        }

        var later = WholeSecond(open.ReadTimes(_stripe)!.Modified.UtcDateTime).CompareTo(Stamp(file, "stripe"));

        var merged = Merge(open);

        var appIsNewer = later == 0 ? merged.Report!.Conflicts.Single(conflict => conflict.Item == _stripe).OpenCopyCurrent : later > 0;

        Assert.Contains(merged.Report!.Conflicts, conflict => conflict.Item == _stripe && conflict.OpenCopyCurrent == appIsNewer);
        AssertReads(file, "work/stripe", "Password", appIsNewer ? "app-value" : "kpxc-value");
        Assert.Contains(appIsNewer ? "kpxc-value" : "app-value", HistoryValues(file, "stripe"));
    }

    [Fact]
    public void The_app_and_KeePassXC_changing_different_fields_of_one_item_keep_both_changes()
    {
        using var file = Seeded(_anHourAgo);
        using var open = file.Open(BehindThisMachine());
        Update(open, _stripe, "app-password");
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

        // KeePassXC recycles first, so the app's edit after it is stamped no earlier, and in a tie an edit wins over a stamp alone.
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
    /// holding the verifier, into the file or the file into it: a computer still on 1.0.0 verifies against the merged record.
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
    /// G9: the app narrows an agent, then a sync tool moves an older copy KeePassXC saved over the file, and the app's watch
    /// merges it: the narrowing holds, its count of rule changes current with the older record in history, and KeePassXC's edit kept.
    /// </summary>
    [Fact]
    public async Task An_older_KeePassXC_copy_moved_over_the_file_keeps_an_agent_the_app_narrowed_narrowed()
    {
        using var file = Seeded();
        var older = Path.Combine(file.Directory_, "older.kdbx");
        await using var app = HeldByTheApp.Start(file);

        Assert.True(app.Narrow(FieldType.Secret, AccessRule.Ask, out var said), said);
        File.Copy(file.Path_, older);
        Edit(older, "work/github", "-u", "kpxc-user");
        Assert.True(app.Narrow(FieldType.Secret, AccessRule.Block, out said), said);

        File.Move(older, file.Path_, overwrite: true);
        var merged = app.Merge();

        Assert.Equal(VaultMergeSaveOutcome.Saved, merged.Outcome);
        Assert.True(app.Rules.TryRead(out var rules, out var problem), problem);
        Assert.Equal(AccessRule.Block, rules.Answers(FieldType.Secret, ApproverFixture.Agent));
        var blocked = await app.RequestAsync(_stripe);
        Assert.Equal((AuditDecision.Denied, AuditMethod.Blocked), (blocked!.Decision, blocked.Method));

        file.AssertKdbx4();
        var count = KeePassXcCli.Export(file.Path_).Descendants("Entry")
            .Single(entry => KeePassXcVault.StringValue(entry, "Title")?.StartsWith(SealedAgentRules.KeyTitle + "-", StringComparison.Ordinal) == true
                && entry.Parent?.Name.LocalName == "Group");
        Assert.Equal("3", KeePassXcVault.StringValue(count, SealedAgentRules.CountField));
        Assert.Contains("2", count.Element("History")!.Elements("Entry").Select(version => KeePassXcVault.StringValue(version, SealedAgentRules.CountField)));
        Assert.Equal(["kpxc-user"], KeePassXcCli.Show(file.Path_, "work/github", "UserName"));
    }

    /// <summary>
    /// G10: KeePassXC saves while the app serves an agent: the next request waits, and once the app's watch merges the save it is
    /// served from the merged copy, asked again, in the same session.
    /// </summary>
    [Fact]
    public async Task KeePassXCs_save_while_the_app_serves_holds_the_next_request_then_serves_it_merged_in_the_same_session()
    {
        using var file = Seeded();
        await using var app = HeldByTheApp.Start(file);
        Assert.Equal("stripe-0", (await app.RequestAsync(_stripe))!.Value);

        EditPassword(file, "work/stripe", "kpxc-value");
        var waiting = app.RequestAsync(_stripe);
        await app.HoldsOneAsync();
        Assert.False(waiting.IsCompleted);
        var merged = app.Merge();
        var served = await waiting;

        Assert.Equal(VaultMergeSaveOutcome.Updated, merged.Outcome);
        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), (served!.Decision, served.Method));
        Assert.Equal("kpxc-value", served.Value);
        Assert.Equal(HeldByTheApp.Session, served.Session);
        Assert.Equal(2, app.Asked);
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

    /// <summary>
    /// A clock a minute behind this machine's, for an open copy whose edit KeePassXC's edit after it, stamped from this machine's clock, must
    /// follow without waiting for the next second.
    /// </summary>
    private static ManualClock BehindThisMachine() => new(new DateTimeOffset(WholeSecond(DateTime.UtcNow.AddMinutes(-1))));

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
    /// The app's unlock as it serves agents: the vault it holds, its sealed agent rules, its owner on a pipe of its own, and
    /// another program's save merged through that owner's <see cref="SessionAuthority.Merge(Vault, Func{Vault, bool}, string)"/>
    /// when the test says, as the app's file watch does.
    /// </summary>
    private sealed class HeldByTheApp : IAsyncDisposable
    {
        internal const string Session = "session-one";

        private static readonly TimeSpan _wait = TimeSpan.FromSeconds(30);

        private readonly SessionLifetime _lifetime = new(Session);
        private readonly FakeChannel _channel = new() { Answer = ApprovalAnswer.ApprovedOnce };
        private readonly OwnerLog _log;
        private readonly ServedOwner _owner;
        private readonly string _vault;
        private Vault _open;
        private ApproverClient? _client;

        private HeldByTheApp(KeePassXcVault file)
        {
            _vault = file.Path_;
            _log = new OwnerLog(file.Directory_);
            _open = file.Open();
            var identity = VaultIdentity.Of(file.Directory_, file.Path_);
            Rules = new SealedAgentRules(AgentRulesFile.For(file.Directory_, identity), () => _open, new RulesWrite(), Save);
            _owner = ServedOwner.Listen(new SessionServerOptions
            {
                Vault = identity,
                Lifetime = _lifetime,
                CurrentLifetime = () => _lifetime,
                UnlockedFor = asked => ReferenceEquals(asked, _lifetime) ? _open : null,
                Channel = _channel,
                Rules = Rules,
                Audit = () => _log.Log,
            });
            Assert.True(Rules.TryChange(TestRules.Connected, out var problem), problem);
        }

        internal SealedAgentRules Rules { get; }

        internal int Asked => _channel.Asked;

        internal static HeldByTheApp Start(KeePassXcVault file) => new(file);

        /// <summary>Sets what the agent gets of a type.</summary>
        internal bool Narrow(FieldType type, AccessRule rule, out string said) =>
            _owner.Authority.ChangeRules(ApproverFixture.Agent, rules => rules.Saying(type, rule, ApproverFixture.Agent), RequestRecords.RulesClient, out said).Changed;

        /// <summary>Merges the file another program saved, as the app's watch does once it sees the file changed.</summary>
        internal VaultMergeSave Merge()
        {
            Assert.Equal(VaultSaveStatus.ChangedOnDisk, _open.SaveState().Status);
            return _owner.Authority.Merge(_open, Swap, "keypaste app");
        }

        /// <summary>Waits until a request waits in the line for a reload.</summary>
        internal async Task HoldsOneAsync()
        {
            for (var left = _wait; _owner.Authority.Line.WaitingForReload.Count == 0; left -= TimeSpan.FromMilliseconds(5))
            {
                Assert.True(left > TimeSpan.Zero, "the request never waited for the reload");
                await Task.Delay(5, Token);
            }
        }

        internal async Task<CredentialReply?> RequestAsync(EntryName entry)
        {
            if (_client is null)
            {
                _client = await ApproverClient.TryConnectAsync(_owner.PipeName, _wait, Token);
                Assert.NotNull(_client);
                Assert.True((await _client.AttachAsync(new AttachRequest(_vault) { Client = new AttachClient(ApproverFixture.Agent, null, ApproverFixture.Agent) }, Token))?.Attached);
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

        private AgentSave Save(Func<Vault, bool> edit)
        {
            if (!edit(_open))
            {
                return AgentSave.Unchanged;
            }

            _open.Save();
            return AgentSave.Saved;
        }

        // The app's swap: the merged copy replaces the open one in the same unlock.
        private bool Swap(Vault merged)
        {
            var replaced = _open;
            _open = merged;
            replaced.Dispose();
            return true;
        }

        public async ValueTask DisposeAsync()
        {
            if (_client is not null)
            {
                await _client.DisposeAsync();
            }

            _lifetime.End();
            await _owner.DisposeAsync();
            _open.Dispose();
            _log.Dispose();
            _lifetime.Dispose();
        }
    }
}
