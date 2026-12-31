using System.Security.Cryptography;
using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// While the app has the vault open, a verb that edits items sends its change to
/// the holder, which asks the person and saves it: no master password is asked for or sent, a
/// refusal keeps the verb's exit code, an old script's leading master password sends nothing, and
/// <c>access</c> and <c>import</c> stay refused.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RoutedEditTests : IDisposable
{
    private const string _master = "routed-edit-master";

    private readonly CliHarness _harness = new();
    private readonly string _pipe = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    public RoutedEditTests()
    {
        _harness.SeedVault(_master, ("Work/github", "gh-before"));

        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            vault.SetFields(new EntryName("Work", "github"), [new FieldWrite("KEY", "field-before")]);
            ProjectVariables.Set(vault, "ci", "DEPLOY_KEY", "deploy-before");
            vault.Save();
        }

        _harness.Prompt.PromptsSeen.Clear();
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = _pipe;
        _harness.Environment[KeypasteHome.EnvironmentVariable] = _harness.Directory;
    }

    public void Dispose() => _harness.Dispose();

    public static TheoryData<string, OwnerKind> Verbs()
    {
        var data = new TheoryData<string, OwnerKind>();

        foreach (var verb in new[] { "set", "set --field", "set --username", "set --username --password", "set --generate", "rm", "rm --field", "env set", "env rm", "env pull", "env tag" })
        {
            data.Add(verb, OwnerKind.DesktopApp);
        }

        return data;
    }

    private UnlockedOwner Owner(ApprovalAnswer answer) => UnlockedOwner.Start(_harness, _pipe, _master, answer);

    private VaultClaim Hold(OwnerKind holder)
    {
        var home = KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]);
        Assert.True(VaultClaim.TryAcquire(home, _harness.VaultPath, holder, out var claim, out var refusal), refusal);
        return claim;
    }

    private (string[] Args, string[] Piped) Arguments(string verb)
    {
        var vault = new[] { "--vault", _harness.VaultPath };

        return verb switch
        {
            "set" => (["set", "Work/github", .. vault], ["gh-after"]),
            "set --field" => (["set", "Work/github", "--field", "OTHER", .. vault], ["other-after"]),
            "set --username" => (["set", "Work/new", "--username", "alex", "--url", "https://new.example", "--password", .. vault], ["new-after"]),
            "set --username --password" => (["set", "Work/github", "--username", "alex", "--password", .. vault], ["gh-after"]),
            "set --generate" => (["set", "Work/github", "--generate", .. vault], []),
            "rm" => (["rm", "Work/github", "--yes", .. vault], []),
            "rm --field" => (["rm", "Work/github", "--field", "KEY", .. vault], []),
            "env set" => (["project", "set", "ci", "DEPLOY_KEY", .. vault], ["deploy-after"]),
            "env rm" => (["project", "rm", "ci", "DEPLOY_KEY", "--yes", .. vault], []),
            "env pull" => (["project", "import", "ci", DotEnv("PULLED_KEY=pulled\n"), "--yes", "--keep", .. vault], []),
            "env tag" => (["project", "tag", "ci", "Work/github", "--yes", .. vault], []),
            _ => throw new ArgumentOutOfRangeException(nameof(verb), verb, null),
        };
    }

    private string DotEnv(string text)
    {
        var path = Path.Combine(_harness.Directory, ".env");
        File.WriteAllText(path, text);
        return path;
    }

    [Theory]
    [MemberData(nameof(Verbs))]
    public async Task An_allowed_edit_is_saved_by_the_holder_and_no_master_password_is_asked_for(string verb, OwnerKind holder)
    {
        var (args, piped) = Arguments(verb);
        var before = File.ReadAllBytes(_harness.VaultPath);
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(holder))
        {
            _harness.Prompt.Enqueue(piped);
            _harness.AssertExit(ExitCode.Success, _harness.Run(args));
        }

        Assert.DoesNotContain(CliHarness.MasterPasswordPrompt, _harness.Prompt.PromptsSeen);
        Assert.Equal(1, owner.Channel.EditsAsked);
        Assert.Contains("has this vault open; it will ask you to allow this change", _harness.Err, StringComparison.Ordinal);
        Assert.NotEqual(before, File.ReadAllBytes(_harness.VaultPath));
        Assert.Contains(owner.AuditLines(), line => line.Contains("\"terminal_edit\"", StringComparison.Ordinal) && line.Contains("\"granted\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_allowed_set_writes_the_value_the_terminal_sent()
    {
        await using (var owner = Owner(ApprovalAnswer.ApprovedOnce))
        {
            using (Hold(OwnerKind.DesktopApp))
            {
                _harness.Prompt.Enqueue("gh-after");
                _harness.AssertExit(ExitCode.Success, _harness.Run("set", "Work/github", "--vault", _harness.VaultPath));
            }

            Assert.DoesNotContain("gh-after", owner.Channel.LastEdit!.Changes.Concat([owner.Channel.LastEdit.Item]), StringComparer.Ordinal);
        }

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Equal("gh-after", vault.Find(new EntryName("Work", "github"))!.Password);
        Assert.Contains("updated Work/github", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// The holder writes the username, notes and generated password in one edit; the person is shown the new username,
    /// which is not a secret, and never the notes.
    /// </summary>
    [Fact]
    public async Task An_allowed_set_of_details_writes_them_and_generates_the_password_where_the_vault_is()
    {
        await using (var owner = Owner(ApprovalAnswer.ApprovedOnce))
        {
            using (Hold(OwnerKind.DesktopApp))
            {
                _harness.AssertExit(ExitCode.Success, _harness.Run(
                    "set", "Work/github", "--username", "alex-routed", "--notes", "routed-notes\r\nlines", "--generate", "--length", "32", "--vault", _harness.VaultPath));
            }

            Assert.Equal("keypaste set", owner.Channel.LastEdit!.Command);
            Assert.Contains("Changes the username of Work/github from none to 'alex-routed'.", owner.Channel.LastEdit.Changes);
            Assert.DoesNotContain(owner.Channel.LastEdit.Changes, change => change.Contains("routed-notes", StringComparison.Ordinal));
            Assert.Contains(
                owner.AuditLines().Select(line => JsonElement.Parse(line)).Select(line => (
                    line.TryGetProperty("args", out var args) && args.TryGetProperty("field", out var field) ? field.GetString() : null,
                    line.GetProperty("reason").GetString())),
                row => row == ("username, notes, password", "keypaste set sets the item's username, notes, password"));
        }

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        var entry = vault.Find(new EntryName("Work", "github"))!;
        Assert.Equal("alex-routed", entry.Username);
        Assert.Equal("routed-notes\nlines", entry.Notes);
        Assert.Equal(32, entry.Password.Length);
        Assert.DoesNotContain(entry.Password, _harness.Out + _harness.Err, StringComparison.Ordinal);
        Assert.Contains(
            "  ✓ set username, notes and password on Work/github · 32-character password generated · the item's earlier state stays in history",
            _harness.Err,
            StringComparison.Ordinal);
    }

    /// <summary>Details and a typed password reach the holder as one edit, and the password is never shown to the person asked.</summary>
    [Fact]
    public async Task An_allowed_set_of_details_and_a_password_is_one_edit()
    {
        await using (var owner = Owner(ApprovalAnswer.ApprovedOnce))
        {
            using (Hold(OwnerKind.DesktopApp))
            {
                _harness.Prompt.Enqueue("gh-routed-password");
                _harness.AssertExit(ExitCode.Success, _harness.Run(
                    "set", "Work/github", "--url", "https://routed.example", "--password", "--vault", _harness.VaultPath));
            }

            Assert.Equal(1, owner.Channel.EditsAsked);
            Assert.DoesNotContain(owner.Channel.LastEdit!.Changes, change => change.Contains("gh-routed-password", StringComparison.Ordinal));
        }

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        var entry = vault.Find(new EntryName("Work", "github"))!;
        Assert.Equal(("gh-routed-password", "https://routed.example"), (entry.Password, entry.Url));
        Assert.DoesNotContain("gh-routed-password", _harness.Out + _harness.Err, StringComparison.Ordinal);
        Assert.Contains("  ✓ set URL and password on Work/github · the item's earlier state stays in history", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// Details typed at a keyboard ask for a new item's password in the same words whether or not the item is there, before the
    /// person is asked once; a new item takes it, and one already there keeps its own, as the card and the command say.
    /// </summary>
    [Theory]
    [InlineData("Work/new", "new-routed-password")]
    [InlineData("Work/github", "gh-before")]
    public async Task Details_typed_ask_for_a_new_items_password_whichever_it_is(string item, string password)
    {
        await using (var owner = Owner(ApprovalAnswer.ApprovedOnce))
        {
            using (Hold(OwnerKind.DesktopApp))
            {
                _harness.Prompt.Interactive = true;
                _harness.Prompt.Enqueue("new-routed-password", "new-routed-password");
                _harness.AssertExit(ExitCode.Success, _harness.Run("set", item, "--username", "alex", "--vault", _harness.VaultPath));
            }

            Assert.Equal(["Password if it is new, or Return for none: ", "Confirm value: "], _harness.Prompt.PromptsSeen);
            Assert.Equal(1, owner.Channel.EditsAsked);
            Assert.DoesNotContain(owner.Channel.LastEdit!.Changes, change => change.Contains("new-routed-password", StringComparison.Ordinal));
            var row = Assert.Single(AuditRows(owner));
            Assert.Equal(("terminal_edit", "granted", "prompt"), (row.Item1, row.Item2, row.Item3));
            Assert.DoesNotContain(owner.AuditLines(), line => line.Contains("new-routed-password", StringComparison.Ordinal));
        }

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        var entry = vault.Find(EntryName.Parse(item))!;
        Assert.Equal(("alex", password), (entry.Username, entry.Password));
        Assert.Equal(item == "Work/github", _harness.Err.Contains("note: the password you typed was for a new item, so Work/github keeps its own.", StringComparison.Ordinal));
        Assert.DoesNotContain("new-routed-password", _harness.Out + _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>What the terminal shows and exits with is the same whether or not what it names is there, however the person's answer is missing.</summary>
    [Theory]
    [InlineData("set Work/absent --username alex", "set Work/github --username alex", true)]
    [InlineData("set Work/absent --username alex", "set Work/github --username alex", false)]
    [InlineData("rm Work/absent --yes", "rm Work/github --yes", false)]
    [InlineData("rm Work/github --field ABSENT", "rm Work/github --field KEY", false)]
    [InlineData("project rm absent DEPLOY_KEY --yes", "project rm ci DEPLOY_KEY --yes", false)]
    [InlineData("project rm ci ABSENT --yes", "project rm ci DEPLOY_KEY --yes", false)]
    public async Task Until_it_is_allowed_a_command_ends_the_same_whether_or_not_it_is_there(string missing, string there, bool typed)
    {
        foreach (var answer in new[] { ApprovalAnswer.Denied, ApprovalAnswer.TimedOut, ApprovalAnswer.Busy, ApprovalAnswer.Cooldown })
        {
            List<(int Exit, string Said, string Asked)> seen = [];

            foreach (var command in new[] { missing, there })
            {
                await using var owner = Owner(answer);
                using var held = Hold(OwnerKind.DesktopApp);
                _harness.ResetOutput();
                _harness.Prompt.PromptsSeen.Clear();
                _harness.Prompt.Interactive = typed;

                if (typed)
                {
                    _harness.Prompt.Enqueue(string.Empty);
                }

                var exit = _harness.Run([.. command.Split(' '), "--vault", _harness.VaultPath]);
                Assert.Equal(1, owner.Channel.EditsAsked);
                seen.Add((exit, _harness.Out + _harness.Err, string.Join('|', _harness.Prompt.PromptsSeen)));
            }

            Assert.NotEqual(ExitCode.Success, seen[0].Exit);
            Assert.Equal(seen[1], seen[0]);
        }
    }

    /// <summary>A new item's details without a password make nothing: the person is asked once whether to tell the terminal, which then says what to add.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Details_for_a_new_item_without_a_password_say_what_to_add(bool typed)
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.Prompt.Interactive = typed;

            if (typed)
            {
                _harness.Prompt.Enqueue(string.Empty);
            }

            _harness.AssertExit(ExitCode.NotFound, _harness.Run("set", "Work/new", "--username", "alex", "--vault", _harness.VaultPath));
        }

        Assert.Equal(1, owner.Channel.EditsAsked);
        Assert.Contains("keypaste set: no item 'Work/new' yet; creating it needs its password, which --password asks for and --generate makes", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    private static List<(string?, string?, string?, string?)> AuditRows(UnlockedOwner owner) =>
    [
        .. owner.AuditLines()
            .Select(line => JsonElement.Parse(line))
            .Where(line => line.GetProperty("tool").GetString() is "item_exists" or "terminal_edit")
            .Select(line => (line.GetProperty("tool").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("method").GetString(), line.GetProperty("reason").GetString())),
    ];

    /// <summary>Details for an item the holder has change only those, asking for no value.</summary>
    [Fact]
    public async Task Details_for_an_item_the_holder_has_ask_for_no_value()
    {
        await using (var owner = Owner(ApprovalAnswer.ApprovedOnce))
        {
            using (Hold(OwnerKind.DesktopApp))
            {
                _harness.AssertExit(ExitCode.Success, _harness.Run("set", "Work/github", "--username", "alex", "--vault", _harness.VaultPath));
            }

            // Piped stdin is still read once, unprompted, for a master password an older script pipes first.
            Assert.DoesNotContain(_harness.Prompt.PromptsSeen, prompt => prompt.Length > 0);
            Assert.Equal(1, owner.Channel.EditsAsked);
        }

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        var entry = vault.Find(new EntryName("Work", "github"))!;
        Assert.Equal(("alex", "gh-before"), (entry.Username, entry.Password));
        Assert.DoesNotContain("is a new item", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// A holder older than attachments through the app ends the connection at the file's first part, where the verb says to update
    /// it and that nothing was sent, or at the removal it can't read, where it says to update it and to check the item; nothing is written.
    /// </summary>
    [Theory]
    [InlineData("set")]
    [InlineData("rm")]
    public async Task A_holder_older_than_routed_attachments_is_named_and_nothing_is_written(string verb)
    {
        var file = Path.Combine(_harness.Directory, "notes.txt");
        File.WriteAllBytes(file, [1, 2, 3]);
        var before = File.ReadAllBytes(_harness.VaultPath);
        await using var older = new OlderOwner(_pipe);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(
                ExitCode.InternalError,
                verb == "set"
                    ? _harness.Run("set", "Work/github", "--attach", file, "--vault", _harness.VaultPath)
                    : _harness.Run("rm", "Work/github", "--attachment", "notes.txt", "--vault", _harness.VaultPath));
        }

        Assert.Equal(verb == "set" ? 0 : 1, older.EditsReceived);
        Assert.Contains(
            verb == "set"
                ? "closed the connection at the file's first part, as a version older than this keypaste does; update it. Nothing was sent."
                : "closed the connection without answering. A version older than this keypaste does that with a change it doesn't know, so update it. Check the item",
            _harness.Err,
            StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    /// <summary>A path two items have, or a title a new item can't take, is put to the person once, and the terminal then hears it in the verb's own words.</summary>
    [Theory]
    [InlineData("Work/twice", ExitCode.InternalError, "keypaste set: 'twice' in 'Work' names 2 items.")]
    [InlineData("Work/new ", ExitCode.UsageError, "keypaste set: The item title cannot begin or end with whitespace.")]
    public async Task A_name_the_vault_refuses_is_asked_once_and_then_said(string item, int exit, string said)
    {
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "twice", Password = "one" });
            vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "twice", Password = "two" });
            vault.Save();
        }

        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.Prompt.Enqueue("refused-routed-password");
            _harness.AssertExit(exit, _harness.Run("set", item, "--vault", _harness.VaultPath));
        }

        Assert.Contains(said, _harness.Err, StringComparison.Ordinal);
        Assert.Equal(1, owner.Channel.EditsAsked);
        Assert.StartsWith("Nothing changes.", owner.Channel.LastEdit!.Changes[^1], StringComparison.Ordinal);
        Assert.DoesNotContain("refused-routed-password", _harness.Out + _harness.Err + string.Join(' ', owner.Channel.LastEdit.Changes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_master_password_piped_before_the_value_sends_nothing()
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.Prompt.Enqueue(_master, "gh-after");
            _harness.AssertExit(ExitCode.UsageError, _harness.Run("set", "Work/github", "--vault", _harness.VaultPath));
        }

        Assert.Contains("stdin held more lines than this command reads", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, owner.Channel.EditsAsked);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
        Assert.DoesNotContain(owner.AuditLines(), line => line.Contains("\"terminal_edit\"", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Verbs))]
    public async Task A_persons_no_writes_nothing_and_exits_refused(string verb, OwnerKind holder)
    {
        var (args, piped) = Arguments(verb);
        var before = File.ReadAllBytes(_harness.VaultPath);
        await using var owner = Owner(ApprovalAnswer.Denied);

        using (Hold(holder))
        {
            _harness.Prompt.Enqueue(piped);
            _harness.AssertExit(ExitCode.Refused, _harness.Run(args));
        }

        Assert.Equal(1, owner.Channel.EditsAsked);
        Assert.Contains("a person refused this change", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
        Assert.Empty(_harness.Out);
    }

    [Theory]
    [MemberData(nameof(Verbs))]
    public async Task Json_on_an_allowed_edit_prints_one_object_of_what_was_done_and_no_value(string verb, OwnerKind holder)
    {
        var (args, piped) = Arguments(verb);
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(holder))
        {
            _harness.Prompt.Enqueue(piped);
            _harness.AssertExit(ExitCode.Success, _harness.Run([.. args, "--json"]));
        }

        using var done = JsonDocument.Parse(_harness.Out);
        Assert.Equal(JsonValueKind.Object, done.RootElement.ValueKind);
        Assert.False(string.IsNullOrEmpty(done.RootElement.GetProperty("action").GetString()), $"no action in {_harness.Out}");
        Assert.NotEqual("unchanged", done.RootElement.GetProperty("outcome").GetString());

        foreach (var value in piped)
        {
            Assert.DoesNotContain(value, _harness.Out, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_refusal_the_vault_gives_keeps_the_verbs_exit_code()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(ExitCode.NotFound, _harness.Run("rm", "Work/absent", "--field", "KEY", "--vault", _harness.VaultPath));
        }

        Assert.Contains("keypaste rm: no item 'Work/absent'. keypaste ls lists the items", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(1, owner.Channel.EditsAsked);
    }

    [Fact]
    public async Task An_env_pull_too_large_for_one_request_sends_nothing()
    {
        var lines = string.Concat(Enumerable.Range(0, 3000).Select(i => $"KEY_{i}={new string('v', 24)}\n"));
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(
                ExitCode.InternalError,
                _harness.Run("project", "import", "ci", DotEnv(lines), "--yes", "--keep", "--vault", _harness.VaultPath));
        }

        Assert.Contains("is too large to hand to", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, owner.Channel.EditsAsked);
    }

    [Theory]
    [InlineData("access")]
    [InlineData("import")]
    public async Task Access_and_import_are_refused_even_with_a_holder_listening(string verb)
    {
        var source = Path.Combine(_harness.Directory, "source.kdbx");
        using (var created = ClaimedVault.Create(source, "source-pw"))
        {
            created.Save();
        }

        string[] args = verb == "access"
            ? ["access", "--password", "--vault", _harness.VaultPath]
            : ["import", source, "--vault", _harness.VaultPath];

        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(ExitCode.InternalError, _harness.Run(args));
        }

        Assert.Contains("this vault is already unlocked in", _harness.Err, StringComparison.Ordinal);
        Assert.Contains(
            verb == "access"
                ? "Change its master password or key file there, in Settings › This vault › Unlock methods › Change…, or run `keypaste lock` and try again."
                : "Import into it there, with File › Import from another app…, or run `keypaste lock` and try again.",
            _harness.Err,
            StringComparison.Ordinal);
        Assert.DoesNotContain(CliHarness.MasterPasswordPrompt, _harness.Prompt.PromptsSeen);
        Assert.Equal(0, owner.Channel.EditsAsked);
    }

    [Fact]
    public async Task Another_command_holding_the_vault_is_still_waited_for()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(OwnerKind.CommandLine))
        {
            _harness.Prompt.Enqueue("gh-after");
            _harness.AssertExit(ExitCode.InternalError, _harness.Run("set", "Work/github", "--vault", _harness.VaultPath));
        }

        Assert.Contains("this vault is in use by", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, owner.Channel.EditsAsked);
    }

    /// <summary>An owner that attaches and then ends the connection on any edit, as one that cannot decode its action does.</summary>
    private sealed class OlderOwner : IApproverHandler, IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly ApproverListener _listener;
        private readonly Task _running;

        internal OlderOwner(string pipe)
        {
            // As 1.0.0's listener does, a kind it does not know ends the connection unanswered.
            _listener = new ApproverListener(pipe, this, PipeCaller.Identify, new HashSet<ApproverMessageKind> { ApproverMessageKind.Attach, ApproverMessageKind.Edit }, "older-");
            _running = _listener.RunAsync(_stop.Token);
        }

        internal int EditsReceived { get; private set; }

        public ValueTask<AttachReply> AttachAsync(AttachRequest request, string connectionId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new AttachReply("older-owner-session", null, string.Empty));

        public ValueTask<EditReply> EditAsync(EditRequest request, string connectionId, CancellationToken cancellationToken)
        {
            EditsReceived++;
            throw new InvalidDataException("an edit this owner cannot read");
        }

        public ValueTask<NamesReply> ListAsync(NamesRequest request, string connectionId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<CredentialReply> RequestAsync(CredentialRequest request, string connectionId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Disconnected(string connectionId)
        {
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();

            try
            {
                await _running;
            }
            catch (OperationCanceledException)
            {
                // Cancelling is how the listener stops.
            }

            _listener.Dispose();
            _stop.Dispose();
        }
    }
}
