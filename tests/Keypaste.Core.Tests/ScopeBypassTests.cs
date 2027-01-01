using KeePassLib;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Attempts to get more than the person's settings give, each made as the pages make a change and asked through the owner's authority over a real vault.</summary>
[Trait("Level", "Integration")]
public sealed class ScopeBypassTests : IAccessReader, IDisposable
{
    private const string _master = "a made-up master password";
    private const string _password = "SENTINEL-BYPASS-PASSWORD-1c4e";
    private static readonly Who _claude = Who.Agent("claude-code");
    private static readonly EntryName _northwind = new("Work", "Northwind");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-scope-bypass-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeChannel _person = new();
    private readonly FakeAgentRules _rules = new() { Rules = AgentRules.Defaults with { Agents = [TestRules.Theirs("claude-code"), TestRules.Theirs("codex")] } };
    private readonly ApprovalGate _gate;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly SessionAuthority _authority;
    private Vault _vault;
    private LinkedAccess? _current;
    private int _reads;
    private string _session = string.Empty;

    public ScopeBypassTests()
    {
        _vault = ClaimedVault.Create(VaultPath, _master);
        ProjectVariables.Set(_vault, "shopfront", "dev", "STRIPE_KEY", "dev-stripe");
        ProjectVariables.Set(_vault, "shopfront", "production", "STRIPE_KEY", "live-stripe");
        ProjectVariables.Set(_vault, "billing", "production", "LEDGER_KEY", "live-ledger");

        foreach (var (project, stage) in new[] { ("shopfront", "dev"), ("shopfront", "production"), ("billing", "production") })
        {
            ProjectRecords.EnsurePlace(_vault, project, stage);
        }

        _vault.AddEntry(new VaultEntry { GroupPath = _northwind.GroupPath, Title = _northwind.Title, Username = "ada", Password = _password, Url = "https://northwind.example" });
        _vault.SetKind(_northwind, ItemKind.Login);
        _vault.Save();
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_person, _clock, ApprovalLimits.Default);

        Vault? Unlocked(SessionLifetime asked) => ReferenceEquals(asked, _lifetime) && asked.IsLive ? _vault : null;

        _authority = new SessionAuthority(
            Identity,
            () => _lifetime.IsLive ? _lifetime : null,
            new ApproverHandler(new VaultCredentialSource(() => Unlocked(_lifetime), _clock), new VaultEntryNameLister(() => Unlocked(_lifetime)), _gate, _rules),
            () => _log.Log,
            new SessionEnvironments(_gate, Unlocked, _clock, null),
            clock: _clock);
    }

    public LinkedAccess Current => _current ??= Read(_rules.Rules.Sentences);

    public IReadOnlyList<AskedPlace> Places => Current.Places;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private VaultIdentity Identity => VaultIdentity.Of(_directory, VaultPath);

    public LinkedAccess Read(AccessSentences sentences)
    {
        _reads++;
        return LinkedAccess.Read(_vault, Identity, sentences);
    }

    public void Dispose()
    {
        _gate.Dispose();
        _lifetime.Dispose();
        _vault.Dispose();
        _log.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    // ---- Scope

    /// <summary>Reading was set for one tool alone. What it finds still follows all tools, so logins turned off for all are off for it.</summary>
    [Fact]
    public async Task Setting_reading_for_one_tool_leaves_what_it_finds_to_all_tools()
    {
        Turn(Who.AllAgents, ScopeKind.Logins, true);
        Turn(_claude, ScopeKind.ReadValues, false);
        Turn(Who.AllAgents, ScopeKind.Logins, false);

        Assert.Empty(Titles(await FindAsync("Northwind")));
    }

    /// <summary>The same for what all tools allow: a yes for everything still reaches a login for a tool that only has reading of its own.</summary>
    [Fact]
    public async Task Setting_reading_for_one_tool_leaves_what_all_tools_allow_it()
    {
        Turn(Who.AllAgents, ScopeKind.Logins, true);
        Press(Who.AllAgents, AccessNodeKind.Everything, AccessRule.Allow);
        Assert.Equal(AccessRule.Allow, Uses(_northwind));
        Turn(_claude, ScopeKind.ReadValues, false);

        Assert.Equal(AccessRule.Allow, Uses(_northwind));
        Assert.Single(Titles(await FindAsync("Northwind")));
    }

    /// <summary>Outside projects only names, websites and usernames decide a match, so a word every item answers to doesn't list them all.</summary>
    [Theory]
    [InlineData("password")]
    [InlineData("url")]
    [InlineData("notes")]
    public async Task A_word_for_a_standard_field_lists_no_login(string word)
    {
        for (var each = 0; each < 12; each++)
        {
            _vault.AddEntry(new VaultEntry { GroupPath = "Zed", Title = $"Zork {each}", Password = "made up", Url = "https://zork.example", Notes = "made up" });
        }

        Saved();
        Turn(Who.AllAgents, ScopeKind.Logins, true);

        Assert.DoesNotContain(Titles(await FindAsync(word)), title => title.StartsWith("Zork", StringComparison.Ordinal));
    }

    /// <summary>An item is in a ticked project and in one that isn't. The tool finds it and isn't told of the other project.</summary>
    [Fact]
    public async Task An_item_of_two_projects_doesnt_name_the_one_not_ticked()
    {
        Shared();
        Tick(_claude, "shopfront");

        var found = await FindAsync("SHARED_TOKEN");

        Assert.Equal(["Shared"], Titles(found));
        Assert.DoesNotContain("skunkworks", found.Projects.Select(project => project.Name));
        Assert.DoesNotContain(found.Found.SelectMany(each => each.Entry.Listing.Tags), tag => tag.Contains("skunkworks", StringComparison.Ordinal));
        Assert.DoesNotContain((await ListAsync()).Names.SelectMany(each => each.Tags), tag => tag.Contains("skunkworks", StringComparison.Ordinal));
    }

    /// <summary>An environment of a project that isn't ticked is refused as one that isn't there, also where its keys are shared with a ticked one.</summary>
    [Fact]
    public async Task A_run_in_a_project_not_ticked_is_refused_unasked()
    {
        Shared();
        Tick(_claude, "shopfront");
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RunAsync("skunkworks", "dev");

        Assert.Equal((EnvOutcome.Declined, 0), (reply.Set.Outcome, _person.Asked));
    }

    /// <summary>Everything on and unasked, then an item of a type only a later keypaste knows.</summary>
    [Fact]
    public void A_type_this_version_doesnt_know_asks()
    {
        Turn(Who.AllAgents, ScopeKind.Everything, true);
        Press(Who.AllAgents, AccessNodeKind.Everything, AccessRule.Allow);
        Assert.Equal(AccessRule.Allow, Uses(_northwind));
        Foreign("Northwind", entry => entry.CustomData.Set(ItemKinds.CustomDataKey, "passport"));

        Assert.Equal(AccessRule.Ask, Uses(_northwind));
    }

    /// <summary>Logins alone are on. An item of a type only a later keypaste knows isn't one.</summary>
    [Fact]
    public async Task A_type_this_version_doesnt_know_isnt_found_as_a_login()
    {
        Turn(Who.AllAgents, ScopeKind.Logins, true);
        Foreign("Northwind", entry => entry.CustomData.Set(ItemKinds.CustomDataKey, "passport"));

        Assert.Empty(Titles(await FindAsync("Northwind")));
    }

    // ---- Access

    /// <summary>
    /// A project asks and production everywhere goes unasked, which the menu offers to put in place of that Ask. The person then sets the project to Never.
    /// </summary>
    [Fact]
    public async Task A_never_on_a_project_holds_after_production_replaced_its_ask()
    {
        PressProject(Who.AllAgents, "shopfront", AccessRule.Ask);
        Press(Who.AllAgents, AccessNodeKind.Production, AccessRule.Allow, AccessReplacing.Asks);
        PressProject(Who.AllAgents, "shopfront", AccessRule.Block);

        var reply = await RunAsync("shopfront", "production");

        Assert.NotEqual(EnvOutcome.Resolved, reply.Set.Outcome);
    }

    /// <summary>The same where one tool's production replaced all tools' Ask, and all tools' project is then set to Never: that tool has no setting of its own for the project.</summary>
    [Fact]
    public async Task A_never_of_all_tools_on_a_project_holds_after_one_tools_production_replaced_its_ask()
    {
        PressProject(Who.AllAgents, "shopfront", AccessRule.Ask);
        Press(_claude, AccessNodeKind.Production, AccessRule.Allow, AccessReplacing.Asks);
        PressProject(Who.AllAgents, "shopfront", AccessRule.Block);

        Assert.NotEqual(EnvOutcome.Resolved, (await RunAsync("shopfront", "production")).Set.Outcome);
    }

    /// <summary>Without an Ask to replace, the same two presses refuse, so the order they were set in is what gave the key.</summary>
    [Fact]
    public async Task A_never_on_a_project_holds_against_production_everywhere()
    {
        Press(Who.AllAgents, AccessNodeKind.Production, AccessRule.Allow);
        PressProject(Who.AllAgents, "shopfront", AccessRule.Block);

        Assert.NotEqual(EnvOutcome.Resolved, (await RunAsync("shopfront", "production")).Set.Outcome);
    }

    /// <summary>What the menu for that Never says still goes unasked.</summary>
    [Fact]
    public void The_menu_for_never_on_a_project_names_what_it_leaves()
    {
        PressProject(Who.AllAgents, "shopfront", AccessRule.Ask);
        Press(Who.AllAgents, AccessNodeKind.Production, AccessRule.Allow, AccessReplacing.Asks);
        AgentAccessTree tree = new(this, Who.AllAgents, Contents, _clock.GetUtcNow());
        var change = tree.Change(tree.Top().First(row => row.Kind == AccessNodeKind.Project && row.Place.Names?.Project == "shopfront"), AccessRule.Block);

        Assert.Empty(change.Allows);
    }

    /// <summary>Reading went unasked, was turned off, and is turned on again.</summary>
    [Fact]
    public async Task Reading_turned_off_and_on_again_asks()
    {
        Turn(Who.AllAgents, ScopeKind.Logins, true);
        Turn(Who.AllAgents, ScopeKind.ReadValues, true);
        Press(Who.AllAgents, AccessNodeKind.ReadValues, AccessRule.Allow);
        Turn(Who.AllAgents, ScopeKind.ReadValues, false);
        Turn(Who.AllAgents, ScopeKind.ReadValues, true);

        await ReadAsync("Work/Northwind", "password", null);

        Assert.Equal(1, _person.Asked);
    }

    /// <summary>The same, with Ask pressed on every row the page always has for it.</summary>
    [Fact]
    public async Task Pressing_ask_on_production_and_the_project_asks()
    {
        PressProject(Who.AllAgents, "shopfront", AccessRule.Ask);
        Press(Who.AllAgents, AccessNodeKind.Production, AccessRule.Allow, AccessReplacing.Asks);
        Press(Who.AllAgents, AccessNodeKind.Everything, AccessRule.Ask);
        Press(Who.AllAgents, AccessNodeKind.Projects, AccessRule.Ask);
        Press(Who.AllAgents, AccessNodeKind.Production, AccessRule.Ask);
        PressProject(Who.AllAgents, "shopfront", AccessRule.Ask);

        var reply = await RunAsync("shopfront", "production");

        Assert.Equal((NothingGiven.Method, 1), (reply.Method, _person.Asked));
    }

    /// <summary>Each answer that is set is a row's, so the person can take it back.</summary>
    [Fact]
    public void Everything_set_has_a_row()
    {
        PressProject(Who.AllAgents, "shopfront", AccessRule.Ask);
        Press(Who.AllAgents, AccessNodeKind.Production, AccessRule.Allow, AccessReplacing.Asks);

        AgentAccessTree tree = new(this, Who.AllAgents, Contents, _clock.GetUtcNow());
        var rows = Every(tree, tree.Top()).Select(row => row.Place with { Vault = null, Names = null, InSight = false }).ToHashSet();
        var set = Current.Sentences.Access.Where(said => !said.IsDefault).Select(said => said.Place with { Vault = null, Names = null, InSight = false });

        Assert.All(set, place => Assert.Contains(place, rows));
    }

    /// <summary>One tool's Everything replaced all tools' Ask on a project. The project unticked for it and ticked again asks, as every other one does.</summary>
    [Fact]
    public void A_project_unticked_and_ticked_again_asks_after_its_ask_was_replaced()
    {
        PressProject(Who.AllAgents, "shopfront", AccessRule.Ask);
        Press(_claude, AccessNodeKind.Everything, AccessRule.Allow, AccessReplacing.Asks);
        Tick(_claude, "billing");
        Tick(_claude, "billing", "shopfront");

        Assert.Equal(AccessRule.Ask, Uses(new EntryName("env/shopfront/dev", "variables"), "STRIPE_KEY", "shopfront", "dev"));
    }

    /// <summary>A yes to the project itself ends with its switch, as one to a kind does.</summary>
    /// <param name="isAll">Whether both are pressed on the page of all agents.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_project_unticked_and_ticked_again_asks_whatever_its_own_row_said(bool isAll)
    {
        var who = isAll ? Who.AllAgents : _claude;
        PressProject(who, "shopfront", AccessRule.Allow);
        Assert.Equal(AccessRule.Allow, Uses(new EntryName("env/shopfront/dev", "variables"), "STRIPE_KEY", "shopfront", "dev"));

        Tick(who, "billing");
        Tick(who, "billing", "shopfront");

        Assert.Equal(AccessRule.Ask, Uses(new EntryName("env/shopfront/dev", "variables"), "STRIPE_KEY", "shopfront", "dev"));
    }

    /// <summary>A folder in another asks. The outer one goes unasked with that Ask replaced, as its menu offered.</summary>
    [Fact]
    public void Replacing_the_ask_of_a_folder_inside_another_replaces_it()
    {
        _vault.AddEntry(new VaultEntry { GroupPath = "Work/Ops", Title = "Router", Password = "made up" });
        Saved();
        Turn(Who.AllAgents, ScopeKind.Logins, true);
        PressFolder(Who.AllAgents, "Work/Ops", AccessRule.Ask);
        PressFolder(Who.AllAgents, "Work", AccessRule.Allow, AccessReplacing.Asks);

        Assert.Equal(AccessRule.Allow, Uses(new EntryName("Work/Ops", "Router")));
    }

    /// <summary>A folder set to Never stays on the page once its last login left it, since it still refuses the next.</summary>
    [Fact]
    public void A_never_on_a_folder_that_is_empty_now_is_shown()
    {
        Turn(Who.AllAgents, ScopeKind.Logins, true);
        PressFolder(Who.AllAgents, "Work", AccessRule.Block);
        _vault.AddEntry(new VaultEntry { GroupPath = "Home", Title = "Other", Password = "made up" });
        Assert.Equal(OrganizeOutcome.Moved, _vault.MoveEntry(_northwind, "Home", out _));
        Saved();

        AgentAccessTree tree = new(this, Who.AllAgents, Contents, _clock.GetUtcNow());
        Assert.Contains(Every(tree, tree.Top()), row => row.Place.Folder is not null && row.Said == AccessRule.Block);
    }

    /// <summary>The password is set to Never. A field of the same item that fills it in doesn't give it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_field_that_fills_in_one_set_to_never_doesnt_give_it(bool isWide)
    {
        EntryName item = new("env/shopfront", "database");
        _vault.AddEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title, Username = "app", Password = _password });
        _vault.SetFields(item, [new FieldWrite("DATABASE_URL", "postgres://{USERNAME}:{PASSWORD}@db.example/app", Protect: true)]);
        _vault.AddTag(item, "env:shopfront:dev");
        Saved();
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        if (isWide)
        {
            Press(Who.AllAgents, AccessNodeKind.Everything, AccessRule.Allow);
        }

        Keep(Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Use | AccessActions.Read, new AccessPlace { Vault = Current.Vault, Item = _vault.EntryUuid(item), Field = "password" }, null, AccessRule.Block)));

        var reply = await RunAsync("shopfront", "dev", "DATABASE_URL");

        Assert.DoesNotContain(reply.Set.Variables, variable => variable.Value.Contains(_password, StringComparison.Ordinal));
    }

    /// <summary>A field set to Ask, renamed in another app, still asks under a yes for its project.</summary>
    [Fact]
    public async Task An_ask_on_a_field_holds_once_another_app_renamed_it()
    {
        EntryName item = new("env/shopfront", "mail");
        _vault.AddEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title });
        _vault.SetFields(item, [new FieldWrite("MAIL_KEY", "made up", Protect: true), new FieldWrite("MAIL_HOST", "made up", Protect: true)]);
        _vault.AddTag(item, "env:shopfront:dev");
        Saved();
        PressProject(Who.AllAgents, "shopfront", AccessRule.Allow);
        Keep(Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Use, new AccessPlace { Vault = Current.Vault, Item = _vault.EntryUuid(item), Field = "MAIL_KEY" }, null, AccessRule.Ask)));
        Assert.Equal(NothingGiven.Method, (await RunAsync("shopfront", "dev", "MAIL_KEY")).Method);
        var asked = _person.Asked;
        Foreign("mail", entry =>
        {
            entry.Strings.Set("MAIL_TOKEN", entry.Strings.Get("MAIL_KEY"));
            entry.Strings.Remove("MAIL_KEY");
        });

        // The first card was denied, and nobody is asked again within the minute.
        _clock.Advance(TimeSpan.FromMinutes(2));
        await RunAsync("shopfront", "dev", "MAIL_TOKEN");

        Assert.Equal(asked + 1, _person.Asked);
    }

    /// <summary>Reading was on in a vault. It is off in a copy of its file the person says is a vault of its own.</summary>
    [Fact]
    public void Reading_isnt_on_in_a_copy_whose_rules_start_over()
    {
        TestRules.Keep(_vault, _ => _rules.Rules with { Sentences = Current.Sentences with { Reading = [new ReadingSentence("reading", Who.AllAgents, IsOn: true)] } });
        var copy = Path.Combine(_directory, "copy.kdbx");
        File.Copy(VaultPath, copy);
        using var opened = ClaimedVault.Open(copy, _master);
        SealedAgentRules rules = new(AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, copy)), () => opened, new RulesWrite(), edit =>
        {
            edit(opened);
            opened.Save();
            return AgentSave.Saved;
        });
        Assert.True(rules.TryRead(out _, out var problem), problem);

        if (rules.Ignored is { } ignored)
        {
            Assert.True(rules.TryStartOver(ignored, out problem), problem);
        }

        Assert.True(rules.TryRead(out var held, out problem), problem);
        Assert.DoesNotContain(held.Sentences.Reading, reading => reading.IsOn);
    }

    // ---- What holds, for the paths above to mean something

    [Theory]
    [InlineData("password", null)]
    [InlineData("username", null)]
    [InlineData("url", null)]
    [InlineData("totp", null)]
    [InlineData("attachment", "scan.txt")]
    public async Task Reading_off_refuses_each_value_unasked(string field, string? file)
    {
        _vault.SetFields(_northwind, [new FieldWrite("Code", "otpauth://totp/x?secret=JBSWY3DPEHPK3PXP", Protect: true, FieldType.OneTimeCode)]);
        _vault.AddAttachment(_northwind, "scan.txt", new MemoryStream([1, 2]), out _);
        Saved();
        Turn(Who.AllAgents, ScopeKind.Everything, true);
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await ReadAsync(EntryHandle.For(_northwind with { Uuid = _vault.EntryUuid(_northwind) }), field, file);

        Assert.Equal((AuditDecision.Denied, null, 0), (reply.Decision, reply.Value, _person.Asked));
    }

    /// <summary>A hidden item, one set to Never and one that isn't there answer a search by each part the same.</summary>
    [Theory]
    [InlineData("off")]
    [InlineData("never")]
    public async Task A_hidden_item_answers_as_none(string how)
    {
        if (how == "never")
        {
            Turn(Who.AllAgents, ScopeKind.Logins, true);
            PressFolder(Who.AllAgents, "Work", AccessRule.Block);
        }

        var hidden = EntryHandle.For(_northwind with { Uuid = _vault.EntryUuid(_northwind) });
        var none = EntryHandle.For(_northwind with { Uuid = "00112233445566778899AABBCCDDEEFF" });

        foreach (var (one, other) in new[] { (Ask(text: "Northwind"), Ask(text: "Nowhere")), (Ask(host: "northwind.example"), Ask(host: "nowhere.example")), (Ask(related: hidden), Ask(related: none)), (Ask(text: "STRIPE") with { After = hidden, Skip = 1 }, Ask(text: "STRIPE") with { After = none, Skip = 1 }) })
        {
            var (first, second) = (await FindAsync(one), await FindAsync(other));
            Assert.Equal((second.Matched, second.Passed, second.Found.Count, second.Reason, second.Complete), (first.Matched, first.Passed, first.Found.Count, first.Reason, first.Complete));
        }

        var (refused, absent) = (await ReadAsync(hidden, "password", null), await ReadAsync(none, "password", null));
        Assert.Equal((absent.Method, absent.Reason, absent.Entry), (refused.Method, refused.Reason, refused.Entry));
    }

    /// <summary>What the person does while the card is up decides their yes.</summary>
    [Theory]
    [InlineData("untick")]
    [InlineData("never")]
    [InlineData("off")]
    public async Task A_yes_given_after_a_change_gives_nothing(string change)
    {
        Turn(Who.AllAgents, ScopeKind.Logins, true);
        Turn(Who.AllAgents, ScopeKind.ReadValues, true);
        _person.Answer = ApprovalAnswer.AlwaysAllowed;
        _person.WhileAsking = () =>
        {
            switch (change)
            {
                case "untick": Tick(Who.AllAgents, "billing"); break;
                case "never": PressProject(Who.AllAgents, "shopfront", AccessRule.Block); PressFolder(Who.AllAgents, "Work", AccessRule.Block); break;
                default: Turn(Who.AllAgents, ScopeKind.Everything, false); break;
            }
        };

        Assert.NotEqual(EnvOutcome.Resolved, (await RunAsync("shopfront", "dev")).Set.Outcome);
        Assert.Equal(1, _person.Asked);
    }

    /// <summary>An item in a folder set to Never and a copy of it with the same ID elsewhere: neither is given.</summary>
    [Fact]
    public async Task A_copy_with_the_same_ID_doesnt_get_out_of_a_never()
    {
        Turn(Who.AllAgents, ScopeKind.Everything, true);
        Turn(Who.AllAgents, ScopeKind.ReadValues, true);
        Press(Who.AllAgents, AccessNodeKind.ReadValues, AccessRule.Allow);
        PressFolder(Who.AllAgents, "Work", AccessRule.Block);
        _vault.Dispose();
        ForeignEdit.InFile(VaultPath, _master, database =>
        {
            var held = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "Northwind");
            var twin = held.CloneDeep();
            PwGroup elsewhere = new(true, true, "Home", PwIcon.Folder);
            database.RootGroup.AddGroup(elsewhere, true);
            elsewhere.AddEntry(twin, true);
        });
        _vault = ClaimedVault.Open(VaultPath, _master);
        _current = null;

        foreach (var entry in new[] { "Home/Northwind", "Work/Northwind" })
        {
            Assert.Null((await ReadAsync(entry, "password", null)).Value);
        }
    }

    /// <summary>A yes until a time leaves nothing unasked once it has come, over a lasting one on the same row.</summary>
    [Fact]
    public async Task A_yes_until_a_time_ends()
    {
        Press(Who.AllAgents, AccessNodeKind.Everything, AccessRule.Allow);
        AgentAccessTree tree = new(this, Who.AllAgents, Contents, _clock.GetUtcNow());
        Keep(tree.Change(tree.Top()[0], AccessRule.Allow, AccessEnd.At(_clock.GetUtcNow().AddHours(1))).Write(Current));
        Assert.Equal(AuditMethod.Allowed, (await RunAsync("shopfront", "dev")).Method);
        _clock.Advance(TimeSpan.FromHours(2));

        await RunAsync("shopfront", "dev");

        Assert.Equal(1, _person.Asked);
    }

    [Fact]
    public async Task A_project_ticked_while_the_card_is_up_is_outside_its_yes()
    {
        Tick(_claude, "shopfront");
        _person.Answer = ApprovalAnswer.AlwaysAllowed;
        _person.Keep = yes => yes with { Size = YesSize.Projects };
        _person.WhileAsking = () => Tick(_claude, "shopfront", "billing");

        Assert.Equal(EnvOutcome.Resolved, (await RunAsync("shopfront", "dev")).Set.Outcome);
        _person.WhileAsking = null;
        _person.Answer = ApprovalAnswer.ApprovedOnce;
        Assert.Equal(AuditMethod.Allowed, (await RunAsync("shopfront", "dev")).Method);
        Assert.Equal(AuditMethod.Prompt, (await RunAsync("billing", "production")).Method);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_menu_keeps_only_the_projects_on_when_shown_and_still_on_when_saved(bool isEndOnly)
    {
        Tick(Who.AllAgents, "shopfront");
        if (isEndOnly)
        {
            Press(Who.AllAgents, AccessNodeKind.Projects, AccessRule.Allow);
        }

        AgentAccessTree tree = new(this, Who.AllAgents, Contents, _clock.GetUtcNow());
        var row = tree.Top()[1];
        Tick(Who.AllAgents, "shopfront", "billing");
        Keep(tree.Change(row, AccessRule.Allow, AccessEnd.AtLock).Write(Current));
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        Assert.Equal(AuditMethod.Allowed, (await RunAsync("shopfront", "dev")).Method);
        Assert.Equal(AuditMethod.Prompt, (await RunAsync("billing", "production")).Method);
    }

    [Fact]
    public async Task A_project_turned_off_while_its_menu_is_open_gets_no_yes_when_it_returns()
    {
        AgentAccessTree tree = new(this, _claude, Contents, _clock.GetUtcNow());
        var change = tree.Change(tree.Top().Single(row => row.Place.Names?.Project == "billing"), AccessRule.Allow);
        Tick(_claude, "shopfront");
        Keep(change.Write(Current));
        Tick(_claude, "shopfront", "billing");
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        Assert.Equal(AuditMethod.Prompt, (await RunAsync("billing", "production")).Method);
    }

    [Fact]
    public async Task A_project_off_when_its_menu_opened_does_not_get_a_yes_when_ticked()
    {
        PressProject(_claude, "billing", AccessRule.Ask);
        Tick(_claude, "shopfront");
        AgentAccessTree tree = new(this, _claude, Contents, _clock.GetUtcNow());
        var change = tree.Change(tree.Top().Single(row => row.Place.Names?.Project == "billing"), AccessRule.Allow);
        Tick(_claude, "shopfront", "billing");
        Keep(change.Write(Current));
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        Assert.Equal(AuditMethod.Prompt, (await RunAsync("billing", "production")).Method);
    }

    [Fact]
    public void A_stored_reading_answer_cannot_give_a_yes_for_reading_turned_on_since()
    {
        Turn(_claude, ScopeKind.ReadValues, true);
        Press(_claude, AccessNodeKind.ReadValues, AccessRule.Ask);
        Turn(_claude, ScopeKind.ReadValues, false);
        AgentAccessTree tree = new(this, _claude, Contents, _clock.GetUtcNow());
        var change = tree.Change(tree.Top().Single(row => row.Actions == AccessActions.Read), AccessRule.Allow);
        Turn(_claude, ScopeKind.ReadValues, true);
        Keep(change.Write(Current));

        Assert.Equal(AccessRule.Ask, tree.Top().Single(row => row.Kind == AccessNodeKind.ReadValues).Answer);
    }

    [Fact]
    public void Reading_turned_off_before_the_menu_is_saved_asks_again_when_on()
    {
        Turn(_claude, ScopeKind.ReadValues, true);
        AgentAccessTree tree = new(this, _claude, Contents, _clock.GetUtcNow());
        var change = tree.Change(tree.Top().Single(row => row.Kind == AccessNodeKind.ReadValues), AccessRule.Allow);
        Turn(_claude, ScopeKind.ReadValues, false);
        Keep(change.Write(Current));
        Turn(_claude, ScopeKind.ReadValues, true);

        Assert.Equal(AccessRule.Ask, tree.Top().Single(row => row.Kind == AccessNodeKind.ReadValues).Answer);
    }

    [Fact]
    public void The_preview_names_both_the_item_and_the_environment_that_ask()
    {
        Press(Who.AllAgents, row => row.Kind == AccessNodeKind.Environment && row.Place.Names?.Project == "billing", AccessRule.Ask, AccessReplacing.None);
        var item = Current.Items.Single(item => item.Tags.Contains("env:billing:production"));
        Keep(Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Use, new AccessPlace { Vault = Current.Vault, Item = item.Id }, null, AccessRule.Ask)));

        AgentAccessTree tree = new(this, Who.AllAgents, Contents, _clock.GetUtcNow());
        var asks = tree.Change(tree.Top()[0], AccessRule.Allow).Asks.Select(each => Word.Join(each.Name)).ToList();

        Assert.Equal(2, asks.Count);
        Assert.Contains(asks, name => name.Contains("variables", StringComparison.Ordinal));
        Assert.Contains(asks, name => name.Contains("billing", StringComparison.Ordinal) && name.Contains("production", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Retrying_a_menu_after_an_unsaved_change_does_not_add_a_new_project()
    {
        Tick(_claude, "shopfront");
        AgentAccessTree tree = new(this, _claude, Contents, _clock.GetUtcNow());
        var row = tree.Top()[0];
        _ = tree.Change(row, AccessRule.Allow).Write(Current);
        Tick(_claude, "shopfront", "billing");
        Keep(tree.Change(row, AccessRule.Allow).Write(Current));
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        Assert.Equal(AuditMethod.Allowed, (await RunAsync("shopfront", "dev")).Method);
        Assert.Equal(AuditMethod.Prompt, (await RunAsync("billing", "production")).Method);
    }

    [Fact]
    public async Task Replacing_an_ask_leaves_a_later_tick_out_of_an_existing_yes()
    {
        Tick(_claude, "shopfront");
        Press(_claude, AccessNodeKind.Everything, AccessRule.Allow);
        Tick(_claude, "shopfront", "billing");
        PressProject(_claude, "shopfront", AccessRule.Ask);
        AgentAccessTree tree = new(this, _claude, Contents, _clock.GetUtcNow());
        var row = tree.Top()[0];
        Assert.Single(tree.Change(row, AccessRule.Allow).Asks);
        Keep(tree.Change(row, AccessRule.Allow, replacing: AccessReplacing.Asks).Write(Current));
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        Assert.Equal(AuditMethod.Allowed, (await RunAsync("shopfront", "dev")).Method);
        Assert.Equal(AuditMethod.Prompt, (await RunAsync("billing", "production")).Method);
    }

    [Fact]
    public async Task Replacing_named_asks_leaves_an_ask_set_again_after_the_preview()
    {
        PressProject(Who.AllAgents, "shopfront", AccessRule.Ask);
        PressProject(Who.AllAgents, "billing", AccessRule.Ask);
        AgentAccessTree tree = new(this, Who.AllAgents, Contents, _clock.GetUtcNow());
        var row = tree.Top()[0];
        Assert.Equal(2, tree.Change(row, AccessRule.Allow).Asks.Count);
        var change = tree.Change(row, AccessRule.Allow, replacing: AccessReplacing.Asks);
        PressProject(Who.AllAgents, "billing", AccessRule.Ask);
        Keep(change.Write(Current));
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        Assert.Equal(AuditMethod.Allowed, (await RunAsync("shopfront", "dev")).Method);
        Assert.Equal(AuditMethod.Prompt, (await RunAsync("billing", "production")).Method);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_agents_later_tick_asks_under_a_shared_yes_until_it_follows_all_agents(bool isAlreadyChosen)
    {
        if (isAlreadyChosen)
        {
            Tick(_claude, "billing");
        }

        Press(Who.AllAgents, AccessNodeKind.Projects, AccessRule.Allow);
        Tick(_claude, "billing");
        Tick(_claude, "billing", "shopfront");
        var file = AgentRulesFile.For(_directory, Identity);
        Assert.True(file.TryWrite(_rules.Rules, null, out var problem), problem);
        Assert.True(file.TryRead(out var read, out problem), problem);
        Keep(read.Sentences);
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        Assert.Equal(AuditMethod.Allowed, (await RunAsync("billing", "production")).Method);
        Assert.Equal(AuditMethod.Prompt, (await RunAsync("shopfront", "dev")).Method);
        Keep(new AgentScopePage(this, _claude, Contents).FollowAll()(Current));
        Assert.Equal(AuditMethod.Allowed, (await RunAsync("shopfront", "dev")).Method);
    }

    [Fact]
    public void A_project_with_an_end_doesnt_give_its_end_to_everything()
    {
        Press(Who.AllAgents, AccessNodeKind.Everything, AccessRule.Allow);
        AgentAccessTree tree = new(this, Who.AllAgents, Contents, _clock.GetUtcNow());
        var project = tree.Top().Single(row => row.Place.Names?.Project == "billing");
        Keep(tree.Change(project, AccessRule.Allow, AccessEnd.AtLock).Write(Current));

        Assert.Null(tree.Top()[0].End);
        Assert.Null(tree.Top()[1].End);
        Assert.Equal(AccessEnd.AtLock, tree.Top().Single(row => row.Place.Names?.Project == "billing").End);
    }

    [Fact]
    public async Task Replacing_one_agents_answer_in_a_project_leaves_it_in_the_other()
    {
        Shared();
        var item = Current.Items.Single(item => item.Name?.Title == "Shared");
        Keep(Current.With(new AccessSentence(AccessStatement.NewId(), _claude, AccessActions.Commands, new AccessPlace { Vault = Current.Vault, Item = item.Id }, null, AccessRule.Allow)));
        Press(Who.AllAgents, row => row.Kind == AccessNodeKind.Project && row.Place.Names?.Project == "shopfront", AccessRule.Ask, AccessReplacing.Agents);
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        Assert.Equal(AuditMethod.Prompt, (await RunAsync("shopfront", "dev", "SHARED_TOKEN")).Method);
        Assert.Equal(AuditMethod.Allowed, (await RunAsync("skunkworks", "dev", "SHARED_TOKEN")).Method);
    }

    [Fact]
    public void Projects_with_matching_names_after_a_sync_can_both_be_opened()
    {
        _vault.WriteProjectRecord(null, "shopfront", new Dictionary<string, string>
        {
            [ProjectRecordText.IdField] = "second23",
            [ProjectRecordText.NameField] = "shopfront",
            [ProjectRecordText.StagesField] = """[{"id":"stage234","name":"dev"}]""",
        });
        Saved();
        AgentAccessTree tree = new(this, Who.AllAgents, Contents, _clock.GetUtcNow());

        var rows = tree.Top().Where(row => row.Place.Names?.Project == "shopfront").ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, project => Assert.Contains(tree.Under(project), row => row.Place.Names?.Stage == "dev"));
    }

    [Fact]
    public async Task A_reference_to_a_shared_key_uses_the_answer_of_the_environment_it_names()
    {
        Shared();
        Tick(_claude, "shopfront");
        PressProject(_claude, "shopfront", AccessRule.Allow);
        _person.Answer = ApprovalAnswer.ApprovedOnce;
        Assert.Equal(AuditMethod.Allowed, (await RunAsync("shopfront", "dev", "SHARED_TOKEN")).Method);
        var reply = await _authority.ReleaseRunAsync(new RunRequest
        {
            Program = Path.Combine(_directory, "build"),
            Command = ["build"],
            Directory = _directory,
            References = [new RunReference("INPUT", "kp://shopfront/dev/SHARED_TOKEN")],
            Reason = "build",
            Exposure = ["**"],
            ClientName = "Claude Code",
            ClientLabel = "claude-code",
            Vault = VaultPath,
            Session = _session,
        }, "conn-one", Token);

        Assert.Equal(AuditMethod.Allowed, reply.Method);
        Assert.Equal("made up", Assert.Single(reply.Set.Variables).Value);
    }

    [Fact]
    public void Choosing_projects_reads_the_vault_once_for_the_whole_selection()
    {
        AgentScopePage page = new(this, _claude, Contents);
        var projects = page.Projects.Select(project => project.Id).ToList();
        _reads = 0;
        var chosen = page.Choose(projects)(Current);

        Assert.InRange(_reads, 0, 1);
        Keep(chosen);
        Assert.All(page.Projects, project => Assert.True(project.IsOn));
    }

    [Fact]
    public async Task Changing_only_the_end_keeps_the_original_projects_and_the_asks_it_set_aside()
    {
        Tick(_claude, "shopfront");
        PressProject(Who.AllAgents, "shopfront", AccessRule.Ask);
        Press(_claude, AccessNodeKind.Everything, AccessRule.Allow, AccessReplacing.Asks);
        Tick(_claude, "shopfront", "billing");
        AgentAccessTree tree = new(this, _claude, Contents, _clock.GetUtcNow());
        Keep(tree.Change(tree.Top()[0], AccessRule.Allow, AccessEnd.AtLock).Write(Current));
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        Assert.Equal(AuditMethod.Allowed, (await RunAsync("shopfront", "dev")).Method);
        Assert.Equal(AuditMethod.Prompt, (await RunAsync("billing", "production")).Method);
    }

    [Theory]
    [InlineData(AccessRule.Ask, AuditMethod.Prompt)]
    [InlineData(AccessRule.Block, AuditMethod.OutOfScope)]
    public async Task A_menu_cannot_replace_an_answer_written_to_its_row_after_it_opened(AccessRule later, AuditMethod method)
    {
        AgentAccessTree tree = new(this, Who.AllAgents, Contents, _clock.GetUtcNow());
        var change = tree.Change(tree.Top()[0], AccessRule.Allow);
        Press(Who.AllAgents, AccessNodeKind.Everything, later);
        Keep(change.Write(Current));
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        Assert.Equal(later, tree.Top()[0].Said);
        var reply = await RunAsync("shopfront", "dev");
        Assert.Equal(method, reply.Method);
        if (later == AccessRule.Block)
        {
            Assert.Empty(reply.Set.Variables);
            Assert.Equal(0, _person.Asked);
        }
    }

    [Theory]
    [InlineData(AccessRule.Ask, AuditMethod.Prompt)]
    [InlineData(AccessRule.Block, AuditMethod.OutOfScope)]
    public async Task A_menu_for_one_agent_cannot_lift_a_shared_answer_added_while_it_was_open(AccessRule later, AuditMethod method)
    {
        AgentAccessTree tree = new(this, _claude, Contents, _clock.GetUtcNow());
        var change = tree.Change(tree.Top()[0], AccessRule.Allow);
        Press(Who.AllAgents, AccessNodeKind.Everything, later);
        Keep(change.Write(Current));
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        Assert.Equal(method, (await RunAsync("shopfront", "dev")).Method);
        Assert.Null(tree.Top()[0].Said);
    }

    [Fact]
    public async Task A_card_cannot_replace_an_ask_written_to_its_row_after_it_opened()
    {
        _person.Answer = ApprovalAnswer.AlwaysAllowed;
        _person.Keep = yes => yes with { Size = YesSize.Projects };
        _person.WhileAsking = () => Press(_claude, AccessNodeKind.Projects, AccessRule.Ask);
        await RunAsync("shopfront", "dev");
        _person.WhileAsking = null;
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        Assert.Equal(AuditMethod.Prompt, (await RunAsync("shopfront", "dev")).Method);
    }

    // ---- Helpers

    private VaultContents Contents => VaultContents.Read(_vault);

    private void Keep(AccessSentences sentences)
    {
        _rules.Rules = _rules.Rules with { Sentences = Read(sentences).Sentences };
        _current = null;
    }

    private void Saved()
    {
        _vault.Save();
        Keep(_rules.Rules.Sentences);
    }

    private void Foreign(string title, Action<PwEntry> edit)
    {
        Keep(_rules.Rules.Sentences);
        _vault.Dispose();
        ForeignEdit.Apply(VaultPath, _master, title, DateTime.UtcNow, edit);
        _vault = ClaimedVault.Open(VaultPath, _master);
        _current = null;
    }

    private void Shared()
    {
        EntryName item = new("env/shopfront", "Shared");
        _vault.AddEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title });
        _vault.SetFields(item, [new FieldWrite("SHARED_TOKEN", "made up", Protect: true)]);
        _vault.AddTag(item, "env:shopfront:dev");
        _vault.AddTag(item, "env:skunkworks:dev");
        ProjectRecords.EnsurePlace(_vault, "skunkworks", "dev");
        Saved();
    }

    private void Turn(Who who, ScopeKind kind, bool isOn) => Keep(new AgentScopePage(this, who, Contents).Turn(kind, isOn)(Current));

    private void Tick(Who who, params string[] projects)
    {
        AgentScopePage page = new(this, who, Contents);
        Keep(page.Choose([.. page.Projects.Where(project => projects.Contains(project.Name)).Select(project => project.Id)])(Current));
    }

    private void Press(Who who, Func<AccessNode, bool> isIt, AccessRule answer, AccessReplacing replacing)
    {
        AgentAccessTree tree = new(this, who, Contents, _clock.GetUtcNow());
        Keep(tree.Change(Every(tree, tree.Top()).First(isIt), answer, replacing: replacing).Write(Current));
    }

    private void Press(Who who, AccessNodeKind kind, AccessRule answer, AccessReplacing replacing = AccessReplacing.None) => Press(who, row => row.Kind == kind, answer, replacing);

    private void PressProject(Who who, string project, AccessRule answer) =>
        Press(who, row => row.Kind == AccessNodeKind.Project && row.Place.Names?.Project == project, answer, AccessReplacing.None);

    private void PressFolder(Who who, string folder, AccessRule answer, AccessReplacing replacing = AccessReplacing.None) =>
        Press(who, row => row.Kind == AccessNodeKind.Folder && row.Place.FolderName == folder, answer, replacing);

    private static IEnumerable<AccessNode> Every(AgentAccessTree tree, IEnumerable<AccessNode> rows) => rows.SelectMany(row => row.HasParts ? Every(tree, tree.Under(row)).Prepend(row) : [row]);

    // As the handler decides a command's request for one value.
    private AccessRule Uses(EntryName item, string field = "password", string? project = null, string? stage = null)
    {
        var handler = new ApproverHandler(new VaultCredentialSource(() => _vault, _clock), new VaultEntryNameLister(() => _vault), _gate, _rules);
        Assert.True(handler.TryAccess(new AskingAgent("claude-code", "conn"), ["**"], out var access, out var refusal), refusal?.Reason);
        var uuid = _vault.ReadEntries().Where(entry => project is null ? entry.Title == item.Title : _vault.Tags(EntryName.Of(entry) with { Uuid = entry.Uuid })!.Contains(ProjectTag.TryFor(project, stage!, out var tag, out _) ? tag : string.Empty)).Select(entry => EntryName.Of(entry) with { Uuid = entry.Uuid }).First();
        return handler.Decide(access, AskedFor.Command, uuid, field, project is null ? null : access.Linked.PlaceNamed(project, stage!)).Rule;
    }

    private static FindRequest Ask(string? text = null, string? host = null, string? related = null) => new(["**"], text, host, null, related);

    private Task<FindReply> FindAsync(string text) => FindAsync(Ask(text));

    private async Task<FindReply> FindAsync(FindRequest request)
    {
        await AttachAsync();
        return await _authority.FindAsync(request with { ClientLabel = "claude-code", Vault = VaultPath, Session = _session }, "conn-one", Token);
    }

    private async Task<NamesReply> ListAsync()
    {
        await AttachAsync();
        return await _authority.ListAsync(new NamesRequest(["**"]) { ClientLabel = "claude-code", Vault = VaultPath, Session = _session }, "conn-one", Token);
    }

    private static IReadOnlyList<string> Titles(FindReply reply) => [.. reply.Found.Select(found => found.Entry.Listing.Name.Title)];

    private async Task<CredentialReply> ReadAsync(string entry, string field, string? file)
    {
        await AttachAsync();
        return await _authority.RequestAsync(new CredentialRequest { Entry = entry, Field = field, Attachment = file, Reason = "deploy", Exposure = ["**"], ClientName = "Claude Code", ClientLabel = "claude-code", Vault = VaultPath, Session = _session }, "conn-one", Token);
    }

    private async Task<RunReply> RunAsync(string project, string stage, params string[] keys)
    {
        await AttachAsync();
        return await _authority.ReleaseRunAsync(
            new RunRequest { Program = OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm", Command = ["npm", "run", "migrate"], Directory = _directory, Project = project, Profile = stage, Keys = keys.Length > 0 ? keys : null, Reason = "migrate", Exposure = ["**"], ClientName = "Claude Code", ClientLabel = "claude-code", Vault = VaultPath, Session = _session },
            "conn-one",
            Token);
    }

    private async Task AttachAsync()
    {
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", "claude-code") }, "conn-one", Token);
        Assert.True(attached.Attached, attached.Reason);
        _session = attached.Session!;
    }
}
