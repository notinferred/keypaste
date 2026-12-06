using System.Security.Cryptography;
using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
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
            "set --username" => (["set", "Work/new", "--username", "dan", "--url", "https://new.example", .. vault], ["new-after"]),
            "set --username --password" => (["set", "Work/github", "--username", "dan", "--password", .. vault], ["gh-after"]),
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
            _harness.AssertExit(CliApp.ExitSuccess, _harness.Run(args));
        }

        Assert.DoesNotContain(CliHarness.MasterPasswordPrompt, _harness.Prompt.PromptsSeen);
        Assert.Equal(1, owner.Channel.EditsAsked);
        Assert.Contains("has this vault open; it will ask you to allow this change", _harness.Err, StringComparison.Ordinal);
        Assert.NotEqual(before, File.ReadAllBytes(_harness.VaultPath));
        Assert.Contains(owner.AuditLines(), line => line.Contains("\"terminal_edit\"", StringComparison.Ordinal) && line.Contains("\"granted\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_project_verb_naming_no_project_takes_it_from_the_folder_file_the_app_verifies()
    {
        _harness.WorkingDirectory = ProjectVerbTests.SealProject(_harness, _master, "ci");
        var home = _harness.Environment[KeypasteHome.EnvironmentVariable]!;

        await using (var owner = UnlockedOwner.Start(_harness, _pipe, _master, ApprovalAnswer.ApprovedOnce, folderHome: home))
        {
            using (Hold(OwnerKind.DesktopApp))
            {
                _harness.Prompt.Enqueue("deploy-after");
                _harness.AssertExit(CliApp.ExitSuccess, _harness.Run("project", "set", "DEPLOY_KEY", "--vault", _harness.VaultPath));
            }

            Assert.Equal(1, owner.Channel.EditsAsked);
        }

        Assert.Contains("ci/dev", _harness.Err, StringComparison.Ordinal);
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Equal("deploy-after", EnvResolution.List(vault, "ci", "dev").Variables.Single(variable => variable.Key == "DEPLOY_KEY").Value);
    }

    [Theory]
    [InlineData(null, "1.0.1", false)]
    [InlineData("0.5.0", "1.0.1", false)]
    [InlineData("1.0.0", "1.0.1", false)]
    [InlineData("1.0.1-rc.1", "1.0.1", true)]
    [InlineData("1.0.1", "1.0.2", true)]
    [InlineData("1.0.0", "1.0.0", true)]
    [InlineData("not a version", "1.0.1", true)]
    public void Only_an_app_older_than_folder_files_is_told_to_update_before_a_project_verb_sends_one(string? owner, string here, bool takes) =>
        Assert.True(
            OwnerEdit.TakesFolderFile(owner, here) == takes,
            $"an app reporting {owner ?? "no version"} to keypaste {here} should {(takes ? "take" : "not take")} a folder's file");

    [Fact]
    public async Task A_project_line_the_app_cannot_verify_chooses_no_project_and_nothing_is_written()
    {
        _harness.WorkingDirectory = ProjectVerbTests.SealProject(_harness, _master, "ci");
        var file = Path.Combine(_harness.WorkingDirectory, EnvReferenceFile.FileName);

        // A cloned repository can write any project line; without the seal it names nothing the app writes to.
        File.WriteAllText(file, File.ReadAllText(file).Split('\n')[0] + "\n");
        var before = File.ReadAllBytes(_harness.VaultPath);
        var home = _harness.Environment[KeypasteHome.EnvironmentVariable]!;

        await using (var owner = UnlockedOwner.Start(_harness, _pipe, _master, ApprovalAnswer.ApprovedOnce, folderHome: home))
        {
            using (Hold(OwnerKind.DesktopApp))
            {
                _harness.Prompt.Enqueue("planted");
                Assert.NotEqual(CliApp.ExitSuccess, _harness.Run("project", "set", "DEPLOY_KEY", "--vault", _harness.VaultPath));
            }

            Assert.Equal(0, owner.Channel.EditsAsked);
        }

        Assert.Contains("not sealed", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Fact]
    public async Task An_allowed_set_writes_the_value_the_terminal_sent()
    {
        await using (var owner = Owner(ApprovalAnswer.ApprovedOnce))
        {
            using (Hold(OwnerKind.DesktopApp))
            {
                _harness.Prompt.Enqueue("gh-after");
                _harness.AssertExit(CliApp.ExitSuccess, _harness.Run("set", "Work/github", "--vault", _harness.VaultPath));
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
                _harness.AssertExit(CliApp.ExitSuccess, _harness.Run(
                    "set", "Work/github", "--username", "dan-routed", "--notes", "routed-notes", "--generate", "--length", "32", "--vault", _harness.VaultPath));
            }

            Assert.Equal("keypaste set", owner.Channel.LastEdit!.Command);
            Assert.Contains("Changes the username of Work/github from none to 'dan-routed'.", owner.Channel.LastEdit.Changes);
            Assert.DoesNotContain(owner.Channel.LastEdit.Changes, change => change.Contains("routed-notes", StringComparison.Ordinal));
            Assert.Contains(
                owner.AuditLines().Select(line => JsonDocument.Parse(line).RootElement).Select(line => (
                    line.TryGetProperty("args", out var args) && args.TryGetProperty("field", out var field) ? field.GetString() : null,
                    line.GetProperty("reason").GetString())),
                row => row == ("username, notes, password", "keypaste set sets the item's username, notes, password"));
        }

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        var entry = vault.Find(new EntryName("Work", "github"))!;
        Assert.Equal("dan-routed", entry.Username);
        Assert.Equal("routed-notes", entry.Notes);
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
                _harness.AssertExit(CliApp.ExitSuccess, _harness.Run(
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
    /// Details for an item the holder does not have ask for its password, once piped and twice typed, and the person is
    /// asked once: the holder answers that the item is not there before anyone is asked, and the password goes with the
    /// details as one edit.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Details_for_a_new_item_ask_for_its_password_and_the_person_once(bool typed)
    {
        string[] asked = typed ? ["Value: ", "Confirm value: "] : ["Value: "];

        await using (var owner = Owner(ApprovalAnswer.ApprovedOnce))
        {
            using (Hold(OwnerKind.DesktopApp))
            {
                _harness.Prompt.Interactive = typed;
                _harness.Prompt.Enqueue([.. Enumerable.Repeat("new-routed-password", asked.Length)]);
                _harness.AssertExit(CliApp.ExitSuccess, _harness.Run("set", "Work/new", "--username", "dan", "--vault", _harness.VaultPath));
            }

            // A piped run also reads stdin once more, unprompted, to find a master password an older script pipes first.
            Assert.Equal(asked, _harness.Prompt.PromptsSeen.Where(prompt => prompt.Length > 0));
            Assert.Equal(1, owner.Channel.EditsAsked);
            Assert.Contains("Creates Work/new with the username 'dan' and the password the terminal sent.", owner.Channel.LastEdit!.Changes);
            Assert.DoesNotContain(owner.Channel.LastEdit.Changes, change => change.Contains("new-routed-password", StringComparison.Ordinal));
        }

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        var entry = vault.Find(new EntryName("Work", "new"))!;
        Assert.Equal(("dan", "new-routed-password"), (entry.Username, entry.Password));
        Assert.Contains("keypaste set: 'Work/new' is a new item, so it needs a password too; --generate makes one", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("  ✓ created Work/new", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("new-routed-password", _harness.Out + _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// Details for a new item ask the holder whether it exists, which it answers unasked, and then put the one change to the person:
    /// the CLI says it asks once, and the log holds the lookup and the item made.
    /// </summary>
    [Fact]
    public async Task Details_for_a_new_item_look_it_up_then_ask_once_and_log_both()
    {
        await using (var owner = Owner(ApprovalAnswer.ApprovedOnce))
        {
            using (Hold(OwnerKind.DesktopApp))
            {
                _harness.Prompt.Enqueue("new-routed-password");
                _harness.AssertExit(CliApp.ExitSuccess, _harness.Run("set", "Work/new", "--username", "dan", "--vault", _harness.VaultPath));
            }

            Assert.Single(_harness.Err.Split('\n'), line => line.StartsWith("asking ", StringComparison.Ordinal));
            Assert.Equal(1, owner.Channel.EditsAsked);
            Assert.Equal(
                [
                    ("item_exists", "granted", "looked-up", "a terminal asked whether the item exists: it does not"),
                    ("terminal_edit", "granted", "prompt", "keypaste set creates the item with its username and password"),
                ],
                AuditRows(owner));
            Assert.DoesNotContain(owner.AuditLines(), line => line.Contains("new-routed-password", StringComparison.Ordinal));
        }
    }

    /// <summary>Details for an item the holder has look it up, then send only the details and say it asks once.</summary>
    [Fact]
    public async Task Details_for_an_item_the_holder_has_look_it_up_then_ask_once()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(CliApp.ExitSuccess, _harness.Run("set", "Work/github", "--username", "dan", "--vault", _harness.VaultPath));
        }

        Assert.Single(_harness.Err.Split('\n'), line => line.StartsWith("asking ", StringComparison.Ordinal));
        Assert.Equal(
            [
                ("item_exists", "granted", "looked-up", "a terminal asked whether the item exists: it does"),
                ("terminal_edit", "granted", "prompt", "keypaste set sets the item's username"),
            ],
            AuditRows(owner));
    }

    private static List<(string?, string?, string?, string?)> AuditRows(UnlockedOwner owner) =>
    [
        .. owner.AuditLines()
            .Select(line => JsonDocument.Parse(line).RootElement)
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
                _harness.AssertExit(CliApp.ExitSuccess, _harness.Run("set", "Work/github", "--username", "dan", "--vault", _harness.VaultPath));
            }

            // Piped stdin is still read once, unprompted, for a master password an older script pipes first.
            Assert.DoesNotContain(_harness.Prompt.PromptsSeen, prompt => prompt.Length > 0);
            Assert.Equal(1, owner.Channel.EditsAsked);
        }

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        var entry = vault.Find(new EntryName("Work", "github"))!;
        Assert.Equal(("dan", "gh-before"), (entry.Username, entry.Password));
        Assert.DoesNotContain("is a new item", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// A holder older than the lookup closes it unanswered, and such a holder can't make the change either, so details stop
    /// there: no value is asked for, nothing is sent, and the verb says to update it or make the change in the app.
    /// </summary>
    [Fact]
    public async Task A_holder_older_than_the_lookup_stops_details_before_any_value()
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        await using var older = new OlderOwner(_pipe);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.Prompt.Enqueue("older-routed-password");
            _harness.AssertExit(CliApp.ExitUsageError, _harness.Run("set", "Work/github", "--url", "https://new.example", "--vault", _harness.VaultPath));
        }

        Assert.Equal(0, older.EditsReceived);
        Assert.DoesNotContain(_harness.Prompt.PromptsSeen, prompt => prompt.Length > 0);
        var named = new VaultOwner(OwnerKind.DesktopApp, Environment.ProcessId, _harness.VaultPath).Describe();
        Assert.Contains(
            $"keypaste set: {named} closed the connection without saying whether the item exists, as a version older than this keypaste does, and such a version can't make this change. Update it, or make the change in the app; nothing was sent.",
            _harness.Err,
            StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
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
                CliApp.ExitInternalError,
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

    /// <summary>A lookup of a path two items answer to is refused and recorded, and the verb says so without asking for a value.</summary>
    [Fact]
    public async Task Details_for_a_path_two_items_answer_to_are_refused_before_any_value()
    {
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "github", Password = "gh-other" });
            vault.Save();
        }

        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.Prompt.Enqueue("duplicate-routed-password");
            _harness.AssertExit(CliApp.ExitInternalError, _harness.Run("set", "Work/github", "--username", "dan", "--vault", _harness.VaultPath));
        }

        Assert.Contains("keypaste set: 'github' in 'Work' names 2 items.", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("closed the connection", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_harness.Prompt.PromptsSeen, prompt => prompt.Length > 0);
        Assert.Equal(0, owner.Channel.EditsAsked);
        var row = Assert.Single(AuditRows(owner));
        Assert.Equal(("item_exists", "denied", "invalid-request"), (row.Item1, row.Item2, row.Item3));
        Assert.Contains("names 2 items", row.Item4, StringComparison.Ordinal);
    }

    /// <summary>A new item's title the vault would refuse is refused once the holder says the item is not there, before its password is asked for.</summary>
    [Fact]
    public async Task Details_for_a_new_item_with_a_refused_title_ask_for_no_value()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.Prompt.Enqueue("refused-routed-password");
            _harness.AssertExit(CliApp.ExitUsageError, _harness.Run("set", "Work/new ", "--username", "dan", "--vault", _harness.VaultPath));
        }

        Assert.Contains("keypaste set: The item title cannot begin or end with whitespace.", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_harness.Prompt.PromptsSeen, prompt => prompt.Length > 0);
        Assert.Equal(0, owner.Channel.EditsAsked);
    }

    /// <summary>
    /// A password for a new item whose title the vault would refuse is not asked for: the holder is asked whether the item
    /// is there first, as for details alone (D.1).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_password_for_a_new_item_with_a_refused_title_is_not_asked_for(bool withDetails)
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        string[] arguments = withDetails
            ? ["set", "Work/new ", "--username", "dan", "--password", "--vault", _harness.VaultPath]
            : ["set", "Work/new ", "--vault", _harness.VaultPath];

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.Prompt.Enqueue("refused-routed-password");
            _harness.Prompt.Enqueue("refused-routed-password");
            _harness.AssertExit(CliApp.ExitUsageError, _harness.Run(arguments));
        }

        Assert.Contains("keypaste set: The item title cannot begin or end with whitespace.", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_harness.Prompt.PromptsSeen, prompt => prompt.Length > 0);
        Assert.Equal(0, owner.Channel.EditsAsked);
    }

    [Fact]
    public async Task A_master_password_piped_before_the_value_sends_nothing()
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.Prompt.Enqueue(_master, "gh-after");
            _harness.AssertExit(CliApp.ExitUsageError, _harness.Run("set", "Work/github", "--vault", _harness.VaultPath));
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
            _harness.AssertExit(CliApp.ExitRefused, _harness.Run(args));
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
            _harness.AssertExit(CliApp.ExitSuccess, _harness.Run([.. args, "--json"]));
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
            _harness.AssertExit(CliApp.ExitNotFound, _harness.Run("rm", "Work/absent", "--field", "KEY", "--vault", _harness.VaultPath));
        }

        Assert.Contains("keypaste rm: no item 'Work/absent'", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, owner.Channel.EditsAsked);
    }

    [Fact]
    public async Task An_env_pull_too_large_for_one_request_sends_nothing()
    {
        var lines = string.Concat(Enumerable.Range(0, 3000).Select(i => $"KEY_{i}={new string('v', 24)}\n"));
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(
                CliApp.ExitInternalError,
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
            _harness.AssertExit(CliApp.ExitInternalError, _harness.Run(args));
        }

        Assert.Contains("this vault is already unlocked in", _harness.Err, StringComparison.Ordinal);
        Assert.Contains(
            verb == "access"
                ? "Change its master password or key file there, in Settings › This vault › Vault access › Change…, or run `keypaste lock` and try again."
                : "Import into it there, with File › Import…, or run `keypaste lock` and try again.",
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
            _harness.AssertExit(CliApp.ExitInternalError, _harness.Run("set", "Work/github", "--vault", _harness.VaultPath));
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
            _listener = new ApproverListener(pipe, this, new HashSet<ApproverMessageKind> { ApproverMessageKind.Attach, ApproverMessageKind.Edit }, "older-");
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

        public ValueTask<EnvReply> ReleaseEnvAsync(EnvRequest request, string connectionId, CancellationToken cancellationToken) => throw new NotSupportedException();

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
