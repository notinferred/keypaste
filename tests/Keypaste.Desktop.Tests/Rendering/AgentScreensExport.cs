using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Clients;
using Keypaste.Core.Upgrades;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.Tests.Views.Cards;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Agents;
using Keypaste.Desktop.Views.Cards;
using Xunit;
using ToolQuestion = Keypaste.Core.Approval.ToolQuestion;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Draws the screens for AI agents to files, a picture for each state of the drawings and with the drawing's sample, when
/// <c>KEYPASTE_AGENT_SCREENS_OUT</c> names a folder. A state that can't be drawn doesn't stop the rest.
/// </summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class AgentScreensExport
{
    private const string _variable = "KEYPASTE_AGENT_SCREENS_OUT";
    private const double _scale = 2;

    private static readonly double[] _columns = [40, 450, 860];

    private static readonly string[] _others = ["shopfront", "mobile-api"];
    private static readonly Who _cursor = Who.Agent("cursor");
    private static readonly Who _claude = Who.Agent(AgentsSample.Claude);

    private readonly List<string> _failures = [];
    private string _output = string.Empty;

    [Fact]
    public Task The_request_cards_are_drawn_to_files() => Draws(() =>
    {
        Cards("request", on => [("It uses a key", on.Card(on.MigrateNews())), ("Details", Detailed(on.Card(on.MigrateNews()))), ("An older keypaste", Detailed(on.Card(on.MigrateNews() with { TimeLimit = null })))]);
        Cards("request-not-recognized", on => [("Not connected", on.Card(on.MigrateByGemini())), ("No name", on.Card(on.MigrateByNobody())), ("Not signed by its maker", on.Card(on.MigrateNews() with { Maker = new AgentMaker(MakerCheck.Differs, "Anthropic") }))]);
        Cards("request-never", on => [("When it asks", Detailed(on.Card(on.MigrateByGemini()))), ("Never", Detailed(on.Card(on.MigrateByGemini())))], opens: [1]);
        Cards("request-never-no-name", on => [("Never, for no name", Detailed(on.Card(on.MigrateByNobody())))], opens: [0]);
        Cards("request-gives-away", on => [("Shows a secret", on.Card(on.Shows())), ("Sends a secret", on.Card(on.Sends())), ("Can’t tell", on.Card(on.CantTell()))]);
        Cards("request-long", on => [("As it opens", on.Card(on.LongAll())), ("Never cut where it shows a secret", on.Card(on.Shows(isLong: true)))]);
        Cards("request-save", on => [("It saves a key", on.Card(on.SaveNews())), ("It replaces a key", on.Card(on.SaveOverNews())), ("It can’t see the key", on.Card(on.SaveOverHidden()))]);
        Cards("request-switched-off", on => [("Logins are off", on.Card(on.SwitchedOff(ScopeKind.Logins))), ("Read values is off", on.Card(on.SwitchedOff(ScopeKind.ReadValues))), ("Everything outside projects is off", on.Card(on.SwitchedOff(ScopeKind.Logins, ScopeKind.Notes, ScopeKind.Cards, ScopeKind.Others, ScopeKind.PrivateKeys)))]);
        Cards("request-two-projects-card", on => [("Two projects", on.Card(on.CopyOrders()))]);
        Cards("AA4-cards-use", on => [("Development", on.Card(on.Migrate())), ("Production", on.Card(on.Deploy()))]);
        Cards("who-made-it", on => [("Signed by its maker", on.Card(on.Migrate() with { Maker = new AgentMaker(MakerCheck.Matches, "Anthropic") })), ("Another program using the name", on.Card(on.Migrate() with { Maker = new AgentMaker(MakerCheck.Differs, "Anthropic") })), ("Nobody can check it", on.Card(on.Migrate()))]);
        Cards("AA4-cards-first-time", on => [("Reading a value", on.Card(on.ReadSite())), ("A private key", on.Card(on.Sign()))]);
        Cards("AA4-cards-other", on => [("A key that isn’t saved", Typed(on.Card(on.AddWebhook()))), ("Something outside its projects", on.Card(on.Pick()))]);
        Cards("AA4-cards-after", on => [("A key the agent hands over", on.Card(on.Save())), ("Nobody answered yet", Waiting(on.Card(on.Seed())))]);
        Cards("AA4-cards-expiry", on => [("Expires soon", on.Card(on.SeedExpiring(5))), ("Has expired", on.Card(on.SeedExpiring(-3))), ("Not near its date", on.Card(on.SeedExpiring(60)))]);
        Cards("AA7-add-and-change-cards", on => [("A key a service issues", Typed(on.Card(on.AddStripe())))]);
        Cards("AA7-add-and-change-cards-saving", on => [("You type it", Typed(on.Card(on.AddCron()))), ("The agent sends it", on.Card(on.Save()))]);
        Cards("AA7-add-and-change-cards-more", on => [("A key that isn’t saved", on.Card(on.AddCronAlsoInDev(), () => "made up"))]);
        Cards("more", on => [("A key that has a value", on.Card(on.SaveOver())), ("Long names", on.Card(on.LongNames()))]);
        Cards("M9-M10-cards", on => [("Move to Trash", on.Card(on.Trash())), ("Replace", on.Card(on.SaveOver())), ("Delete forever", on.Card(on.DeleteForever()))]);
        Cards("M12-cards", on => [("Use a file", on.Card(on.UseFile())), ("Two projects", on.Card(on.Digest())), ("Mark as expired", on.Card(on.Expire()))]);
        Cards("M14-card-details", on => [("Changes how programs start", on.Card(on.Build())), ("Details", Detailed(on.Card(on.Build()))), ("One key found twice", on.Card(on.PickOne()))]);
        Cards("M16-more-cards-shown", on => [("Several values", on.Card(on.ReadThree())), ("A file", on.Card(on.ReadFile())), ("Expired on a date", on.Card(on.ExpireOn()))]);
        Cards("M16-more-cards-most", on => [("Four values", on.Card(on.ReadSeveral(4))), ("As many as can be allowed at once", on.Card(on.ReadSeveral(6)))]);
        Cards("long-values", on => [("40 characters", on.Card(on.ReadLong(6, 40))), ("50 characters", on.Card(on.ReadLong(6, 50))), ("60 characters", on.Card(on.ReadLong(6, 60)))]);
        InterfaceZoom.Set(200);
        Cards("request-200", on => [("It uses a key", on.Card(on.MigrateNews()))]);
        Cards("request-gives-away-200", on => [("Shows a secret", on.Card(on.Shows()))]);
        Cards("long-values-200", on => [("Six ordinary names", on.Card(on.ReadSeveral(6)))], height: 1450);
        Cards("long-values-200-long", on => [("60 characters", on.Card(on.ReadLong(6, 60, 60)))], height: 1450);
        InterfaceZoom.Set(100);
        Cards("long-values-places", on => [("Alike in their first 80", on.Card(on.ReadLong(6, 81))), ("A 60-character project", on.Card(on.ReadLong(6, 20, 60))), ("Two values", on.Card(on.ReadLong(2, 40)))]);
        Cards("long-values-reason", on => [("A long reason", on.Card(on.ReadLong(6, 50) with { Reason = string.Join(' ', Enumerable.Repeat("Apply migration 0042 before the launch.", 9)) }))]);
        Cards("M16-more-cards-projects", on => [("Two environments", on.Card(on.DigestBoth())), ("Three projects", on.Card(on.Report()))]);
        Cards("M16-more-cards-long", on => [("Two long names", on.Card(on.DigestLong())), ("One long name", on.Card(on.LongNames()))]);
        Cards("exact-uses", on => [("Another name", on.Card(on.BuildAs())), ("Outside a project", on.Card(on.Charge()))]);
        Cards("exact-places", on => [("Two places", on.Card(on.ReadApart())), ("In two environments", on.Card(on.TrashShared(2))), ("In four", on.Card(on.TrashShared(4)))]);
        Cards("exact-picks", on => [("Rows alike", on.Card(on.PickAlike())), ("Two values of one item", on.Card(on.PickFields()))]);
        Cards("exact-rows", on => [("Too long for the row", on.Card(on.PickLong("CUSTOMER_PAYMENTS_WEBHOOK_KEY", "Clients of the agency"))), ("One title, one folder", on.Card(on.PickSame()))]);
        Cards("details", on => [("Details", Detailed(on.Card(on.Deploy()))), ("Picked", Chosen(on.Card(on.Pick())))]);
    });

    /// <summary>The cards of a program with a long name, and of one that is told no names and asks for an item it names itself.</summary>
    [Fact]
    public Task The_cards_of_a_program_by_its_name_are_drawn_to_files() => Draws(() =>
    {
        Cards("long-name-head", on => [("A long name", on.Card(on.MigrateByHelper(ToolQuestionSample.LongName.Name))), ("In a line", InLine(on.Card(on.MigrateByHelper(ToolQuestionSample.LongName.Name)))), ("In a line, signed", InLine(on.Card(on.MigrateByHelper(ToolQuestionSample.LongName.Name) with { Maker = new AgentMaker(MakerCheck.Matches, "Anthropic") })))]);

        try
        {
            InterfaceZoom.Set(200);
            Cards("long-name-head-200", on => [("A long name", on.Card(on.MigrateByHelper(ToolQuestionSample.LongName.Name)))]);
            Cards("long-name-head-in-line-200", on => [("In a line", InLine(on.Card(on.MigrateByHelper(ToolQuestionSample.LongName.Name))))]);
        }
        finally
        {
            InterfaceZoom.Set(100);
        }

        Cards("name-in-details", on => [("Details", Detailed(on.Card(on.MigrateByHelper(ToolQuestionSample.LongName.Name)))), ("A name it gave itself", Detailed(on.Card(Unnamed(on.Trash(), ToolQuestionSample.LongName.Name))))]);
        Cards("told-no-names", on => [("No name", on.Card(Unnamed(on.ReadSite(), string.Empty))), ("A name it gave itself", on.Card(Unnamed(on.Trash(), "Claude Code"))), ("Not recognized", on.Card(on.ReadSite()))]);

        static AgentCardViewModel InLine(AgentCardViewModel card)
        {
            card.InLine(2, 3);
            return card;
        }

        static AgentAsk Unnamed(AgentAsk ask, string name) => ask with { Who = Who.AllAgents, Agent = name, Tool = null };
    });

    /// <summary>The question whether a tool is still the person's, for each thing a yes can tie it to, closed and with Details.</summary>
    [Fact]
    public Task The_question_whether_a_tool_is_still_the_persons_is_drawn_to_files() => Draws(() =>
    {
        try
        {
            Questions("still-the-same", ("Signed by its maker", ToolQuestionSample.Signed), ("A tool nobody can check", ToolQuestionSample.Unchecked), ("Nothing says which program", ToolQuestionSample.Untied));
            Questions("still-the-same-details", ("Signed, Details open", ToolQuestionSample.Signed), ("Nobody can check it, Details open", ToolQuestionSample.Unchecked), ("Nothing says which, Details open", ToolQuestionSample.Untied));
            Questions("still-the-same-several", ("Two runs open", ToolQuestionSample.Several), ("Two runs open, Details open", ToolQuestionSample.Several), ("Another vault", ToolQuestionSample.Signed));
            Questions("still-the-same-long", ("A long name", ToolQuestionSample.LongName), ("In a line, a long name and folder", LongFolder), ("In a line", ToolQuestionSample.Signed));
            InterfaceZoom.Set(200);
            Questions("still-the-same-200", ("Signed by its maker", ToolQuestionSample.Signed));
            Questions("still-the-same-details-200", ("Nobody can check it, Details open", ToolQuestionSample.Unchecked));
            Questions("still-the-same-long-200", ("In a line, a long name and folder", LongFolder));
        }
        finally
        {
            InterfaceZoom.Set(100);
        }

        void Questions(string name, params (string Caption, ToolQuestion Question)[] cards) => Windows(
            name,
            [
                .. cards.Select(each =>
                {
                    ToolQuestionViewModel card = new(each.Question) { Vault = each.Caption == "Another vault" ? "customer-notifications-gateway-credentials-for-everyone" : "Personal" };
                    card.DetailsOpen |= each.Caption.Contains("Details", StringComparison.Ordinal);

                    if (each.Caption.StartsWith("In a line", StringComparison.Ordinal))
                    {
                        card.InLine(2, 3);
                    }

                    card.IsInFront = true;
                    return (each.Caption, (PromptWindow)new ToolQuestionWindow(card));
                }),
            ],
            height: 720 * InterfaceZoom.Percent / 100);
    });

    private static ToolQuestion LongFolder => ToolQuestionSample.LongName with { Folder = string.Join('/', Enumerable.Repeat("~/code/customer-notifications-gateway", 4)) };

    /// <summary>A tool's page by which program its settings are for, at the drawings' size and in the smallest window, and with a long name.</summary>
    [Fact]
    public Task Which_program_a_tools_settings_are_for_is_drawn_to_files() => Draws(() =>
    {
        const string longName = "customer-notifications-gateway-integration-testing-helper-number";

        foreach (var (size, width, height) in new[] { ("1280", 1280, 800), ("smallest", 720, 520) })
        {
            Page("unsigned", new AgentsSample().WithHelper(), _ => { });
            Page("unsigned-access", new AgentsSample().WithHelper(), on => on.OpenMenu("All projects"));
            Page("unsigned-allowed", new AgentsSample().WithHelper().Keep(Who.AllAgents, "dev", AccessRule.Allow), on => on.OpenMenu("keypaste-services dev", "keypaste-services"));
            Page("unsigned-not-connected", new AgentsSample().WithHelper(AllowHolds.NotConnected), on => on.OpenMenu("All projects"));
            Page("unsigned-several", new AgentsSample().WithHelper(AllowHolds.SeveralConnected), on => on.OpenMenu("All projects"));
            Page("unsigned-not-asked", new AgentsSample().WithHelper(AllowHolds.NotConfirmed, AgentConfirmation.NotAsked).Keep(Who.AllAgents, "dev", AccessRule.Allow), on => on.OpenMenu("keypaste-services dev", "keypaste-services"));
            Page("any-program-menu", new AgentsSample().WithHelper(), on =>
            {
                on.ScrollTo(260);
                on.OpenMenu("Any program using this name");
            });
            Page("any-program", new AgentsSample().WithHelper(AllowHolds.ForAnyProgram).Keep(Who.AllAgents, "dev", AccessRule.Allow), _ => { });
            Page("not-theirs", new AgentsSample().WithHelper(AllowHolds.NotConfirmed, AgentConfirmation.No), on => on.OpenMenu("All projects"));
            Page("not-theirs-connect", new AgentsSample().WithHelper(AllowHolds.NotConfirmed, AgentConfirmation.No), on => on.Screen.ConnectAgain(on.Screen.Page!.Agent!));
            Page("values-at-once", Unbound(), on =>
            {
                on.ScrollTo(260);
                on.OpenMenu("Values in one request");
            });
            var quits = new AgentsSample().WithHelper();
            Page("add-after-it-quit", quits, on =>
            {
                on.Screen.Page!.Access.AddItemCommand.Execute(null);
                quits.WithHelper(AllowHolds.NotConnected);
            });
            Page("unproven-on-node", UnprovenOnNode(), _ => { });
            Page("signed", Signed(AgentConfirmation.Yes), on => on.OpenMenu("keypaste-services dev", "keypaste-services"));
            Page("unproven", Signed(AgentConfirmation.Yes, isProven: false), _ => { });
            Page("signed-not-asked", Signed(AgentConfirmation.NotAsked), _ => { });
            Page("long-name", new AgentsSample().WithHelper(name: longName).Keep(Who.AllAgents, "dev", AccessRule.Allow), on => on.OpenMenu("keypaste-services dev", "keypaste-services"));
            Page("beside-all", new AgentsSample().WithThree().WithHelper().Keep(Who.Agent("my-helper"), "dev", AccessRule.Allow), on => on.Screen.OpenAgent("my-helper"));
            Page("add-an-override", new AgentsSample().WithThree().WithHelper(AllowHolds.NotConnected), on =>
            {
                on.Screen.OpenAgent("my-helper");
                on.Screen.Page!.Access.OverrideChoices[0].Command!.Execute(null);
            });
            Page("connect-unchecked", new AgentsSample { NotConnectedHere = ["gemini-cli"] }, on => on.Connect().Tiles.Single(tile => tile.Name == "Gemini CLI").IsTaken = true);
            Page("connect-unchecked-command", new AgentsSample(), on =>
            {
                on.Connect().Tiles.Single(tile => tile.Name == "Gemini CLI").IsTaken = true;
                on.Screen.Connect!.ContinueCommand.Execute(null);
            });
            Page("connect-another", new AgentsSample(), on =>
            {
                on.Connect().Tiles[^1].IsTaken = true;
                on.Screen.Connect!.ContinueCommand.Execute(null);
                on.Screen.Connect.Name = "my-helper";
            });

            void Page(string name, AgentsSample sample, Action<DrawnScreen> arrange) => Screen(
                $"which-program-{name}-{size}",
                sample,
                on =>
                {
                    on.Screen.ShowsDetail = on.Screen.HasPage;
                    arrange(on);
                },
                width,
                height);
        }

        // Connected, and allowed nothing yet.
        static AgentsSample Unbound()
        {
            var on = new AgentsSample().WithHelper();
            on.Set(on.Agents[0] with { Standing = on.Agents[0].Standing! with { Run = null } });
            return on;
        }

        static AgentsSample UnprovenOnNode()
        {
            AgentsSample on = new();
            on.Set(new ConnectedAgent("cursor", "cursor", AgentPresence.InSession)
            {
                Folder = "~/code/keypaste-services",
                Maker = AgentMaker.Unknown,
                Standing = new AgentStanding("cursor", AgentConfirmation.Yes, AllowHolds.ForItsMaker) { Maker = "Anysphere", IsChecked = true, CanBeAnyProgram = true, Connected = 1 },
            });
            return on;
        }

        static AgentsSample Signed(AgentConfirmation confirmed, bool isProven = true)
        {
            AgentsSample on = new();
            on.Set(new ConnectedAgent(AgentsSample.Claude, AgentsSample.Claude, AgentPresence.InSession)
            {
                Folder = "~/code/keypaste-services",
                Maker = isProven ? new AgentMaker(MakerCheck.Matches, "Anthropic") : AgentMaker.Unknown,
                Standing = new AgentStanding(AgentsSample.Claude, confirmed, confirmed == AgentConfirmation.Yes ? AllowHolds.ForItsMaker : AllowHolds.NotConfirmed) { Maker = confirmed == AgentConfirmation.Yes ? "Anthropic" : null, IsChecked = true, Connected = 1 },
            });
            return on.Keep(Who.AllAgents, "dev", AccessRule.Allow, AccessEnd.AtLock);
        }
    });

    [Fact]
    public Task Connecting_a_tool_is_drawn_to_files() => Draws(() =>
    {
        Screen("AA1-connect-tools", new AgentsSample(), on => on.Connect());
        Screen("AA1-connect-command", new AgentsSample(), on => on.Connect().ContinueCommand.Execute(null));
        Screen("AA1-connect-into-a-file", new AgentsSample(), on =>
        {
            on.Connect().Tiles.Single(tile => tile.Name == "Cursor").IsTaken = true;
            on.Screen.Connect!.ContinueCommand.Execute(null);
        });
        Screen("AA1-connect-no-prompt", new AgentsSample(), on =>
        {
            on.Connect().Tiles.Single(tile => tile.Name == "Claude Desktop").IsTaken = true;
            on.Screen.Connect!.ContinueCommand.Execute(null);
        });
        Screen("AA1-connect-another", new AgentsSample(), on =>
        {
            on.Connect().Tiles[^1].IsTaken = true;
            on.Screen.Connect!.ContinueCommand.Execute(null);
            on.Screen.Connect.Name = "my-helper";
        });
    });

    [Fact]
    public Task What_a_second_tool_gets_is_drawn_to_files() => Draws(() =>
    {
        try
        {
            foreach (var (size, width, zoom) in new[] { ("1280", 1280, 100), ("720", 720, 100), ("200", 1280, 200) })
            {
                InterfaceZoom.Set(zoom);
                Screen($"second-tool-one-{size}", One(), on => on.Screen.OpenConnect("cursor"), width);
                Screen($"second-tool-several-{size}", Several(), on => on.Screen.OpenConnect("cursor"), width);
                Screen($"second-tool-set-up-{size}", One(["claude-code"]), on => on.Screen.OpenConnect("cursor"), width);
                Screen($"second-tool-one-{size}-scrolled", One(), on => on.ScrollSheetToEnd("cursor"), width);
                Screen($"second-tool-several-{size}-scrolled", Several(), on => on.ScrollSheetToEnd("cursor"), width);
                Screen($"second-tool-nothing-{size}", new AgentsSample { NotConnectedHere = ["cursor"] }.WithClaude(), on => on.Screen.OpenConnect("cursor"), width);
            }
        }
        finally
        {
            InterfaceZoom.Set(100);
        }

        static AgentsSample One(IReadOnlyList<string>? here = null)
        {
            var on = new AgentsSample { NotConnectedHere = here ?? ["cursor"] }.WithClaude();
            on.Access.Keep(on.Access.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Read, new AccessPlace { Vault = on.Access.Current.Vault, InSight = true }, null, AccessRule.Allow)));
            return on;
        }

        static AgentsSample Several()
        {
            var on = One();
            on.Keep(Who.AllAgents, "dev", AccessRule.Allow, AccessEnd.AtLock).KeysNotSecret = 2;
            on.Scope(Who.AllAgents, Everything).Scope(Who.AllAgents, page => page.Turn(ScopeKind.ReadValues, isOn: true));
            on.Access.Keep(new AgentAccessTree(on, Who.AllAgents, on.Contents, AgentsSample.Now).AskTogether(6)(on.Current));
            return on;
        }
    });

    [Fact]
    public Task Repairing_and_disconnecting_a_tool_are_drawn_to_files() => Draws(() =>
    {
        Screen("AA1-connect-in-this-vault", new AgentsSample { NotConnectedHere = [AgentsSample.Claude] }, on => on.Connect());
        Screen("AA1-connect-with-a-link", new AgentsSample { Link = AgentsSample.LinkToMake }, on => on.Connect().ContinueCommand.Execute(null));
        Screen("AA2-repair", new AgentsSample().WithClaude(), on => on.Screen.Page!.RepairCommand.Execute(null));
        Screen("AA2-disconnect", new AgentsSample().WithClaude(), on => on.Screen.Page!.DisconnectCommand.Execute(null));
        Screen("AA2-disconnect-question-stopped", new AgentsSample { IsQuestionStopped = true }.WithClaude(), on => on.Screen.Page!.DisconnectCommand.Execute(null));
        AgentsSample cursor = new();
        cursor.Set(new ConnectedAgent("cursor", "cursor", AgentPresence.Seen));
        Screen("AA2-disconnect-in-a-file", cursor, on => on.Screen.Page!.DisconnectCommand.Execute(null));
        Screen("AA2-own-question", new AgentsSample { Question = AgentsSample.OwnQuestion }.WithClaude(), on => on.Screen.Page!.Access.Also[^1].PressCommand.Execute(null));
        Screen("AA2-own-question-stopped", new AgentsSample { Question = AgentsSample.StoppedQuestion }.WithClaude(), on => on.Screen.Page!.Access.Also[^1].PressCommand.Execute(null));
        Screen(
            "AA2-own-question-several",
            new AgentsSample { Question = AgentsSample.OwnQuestion }.WithThree().Keep(Who.Agent(AgentsSample.Claude), "prod", AccessRule.Block),
            on => on.Screen.OpenAgent(AgentsSample.Claude));
    });

    /// <summary>An agent's two pages in each state, at the drawings' size, in the smallest window and with long names.</summary>
    [Theory]
    [InlineData("1280", 1280, 800)]
    [InlineData("smallest", 720, 520)]
    public Task The_agents_pages_are_drawn_to_files(string size, int width, int height) => Draws(() =>
    {
        Scope("scope", Claude(), _ => { });
        Scope("scope-projects", Claude(), on => on.Screen.Page!.Scope.Kinds[0].OpenCommand.Execute(null));
        Scope("scope-projects-some", Claude().Scope(_claude, page => page.Choose([.. page.Projects.Take(2).Select(project => project.Id)])), on => on.Screen.Page!.Scope.Kinds[0].OpenCommand.Execute(null));
        Scope("scope-all-on", Claude().Scope(_claude, Everything).Scope(_claude, page => page.Turn(ScopeKind.ReadValues, isOn: true)), _ => { });
        Scope("scope-picked", Picked(), on => on.ScrollTo(260));
        Scope("scope-long", Long(), on =>
        {
            on.Screen.Page!.Scope.Kinds[0].OpenCommand.Execute(null);
            on.ScrollTo(260);
        });
        Scope("scope-add", Claude(), on => on.Screen.Page!.Scope.AddPickCommand.Execute(null));
        Scope("scope-follows", Three(), on => on.Screen.OpenAgent("cursor"));
        Scope("scope-override", Three().Scope(_cursor, page => page.Turn(ScopeKind.Logins, isOn: true)), on => on.Screen.OpenAgent("cursor"));

        Access("access", Claude(), on => on.Open("keypaste-services"));
        Access("scope-turned-on-later", Claude().Answer(_claude, AccessNodeKind.Everything, AccessRule.Allow).Scope(_claude, page => page.Turn(ScopeKind.Logins, isOn: true)).Scope(_claude, page => page.Turn(ScopeKind.ReadValues, isOn: true)), _ => { });
        Access("one-project", Claude().Answer(_claude, AccessNodeKind.Project, AccessRule.Allow), on => on.Open("keypaste-services"));
        Access("all-projects", Claude().WithDeeds().Scope(_claude, page => page.Turn(ScopeKind.Logins, isOn: true)).Answer(_claude, AccessNodeKind.Projects, AccessRule.Allow), _ => { });
        Access("everything", Claude(), on => on.OpenMenu("Everything"));
        Access("without-asking", Claude().Keep(_claude, "dev", AccessRule.Allow), on =>
        {
            on.Open("keypaste-services");
            on.OpenMenu("keypaste-services dev");
        });
        Access("everything-set", Set(), on => on.Open("keypaste-services"));
        Access("everything-set-menu", Claude().Answer(_claude, AccessNodeKind.Everything, AccessRule.Allow), on => on.OpenMenu("Everything"));
        Access("still-asks", Claude().Keep(_claude, "prod", AccessRule.Ask).Answer(_claude, AccessNodeKind.Everything, AccessRule.Allow), on =>
        {
            on.Open("keypaste-services");
            on.OpenMenu("Everything");
        });
        Access("private-keys", Claude().Scope(_claude, Everything), on => on.OpenMenu("Private keys and passkeys"));
        Access("read-values", Signed(Claude()).Scope(_claude, page => page.Turn(ScopeKind.ReadValues, isOn: true)), on => on.OpenMenu("Read values into the conversation"));
        Access("read-values-open", Marked(), on =>
        {
            on.Open("Read values into the conversation");
            on.ScrollTo(200);
        });
        Access("logins-open", Logins(), on =>
        {
            on.Open("Logins");
            on.Open("Logins Host");
            on.ScrollTo(120);
        });
        Access("add-and-change", Claude(), on =>
        {
            on.Row("Add and change items").PressCommand.Execute(null);
            on.ScrollTo(200);
        });
        Access("add-an-item", Claude(), on =>
        {
            on.Screen.Page!.Access.AddItemCommand.Execute(null);
            on.Screen.AddPlaces!.Rows[1].Toggle();
        });
        Access("all-agents", Three().Keep(Who.AllAgents, "dev", AccessRule.Allow), on => on.Open("keypaste-services"));
        Access("all-agents-menu", Three().Keep(_cursor, "dev", AccessRule.Ask).Answer(Who.AllAgents, AccessNodeKind.Everything, AccessRule.Allow), on => on.OpenMenu("Everything"));
        Access("override", Three().Keep(_cursor, "prod", AccessRule.Block), on => on.Screen.OpenAgent("cursor"));
        Access("override-menu", Three().Keep(_cursor, "prod", AccessRule.Block), on =>
        {
            on.Screen.OpenAgent("cursor");
            on.OpenMenu("keypaste-services prod");
        });
        Access("override-add", Three(), on =>
        {
            on.Screen.OpenAgent("cursor");
            on.Screen.Page!.Access.OverrideChoices[0].Command!.Execute(null);
        });
        Access("access-long", Long(), on =>
        {
            on.Open(_longProject);
            on.OpenMenu(_longProject + " integration-testing-europe-west");
        });
        Access("access-long-end", Long(), on =>
        {
            on.Open("Logins");
            on.Screen.Page!.Access.Outside.Single(row => row.Turns && row.FullName.Contains("Quarterly", StringComparison.Ordinal)).TurnCommand.Execute(null);
            on.ScrollTo(400);
        });
        Access("connect-with-shared", Three().Keep(Who.AllAgents, "dev", AccessRule.Allow), on =>
        {
            on.Connect().Tiles.Single(tile => tile.Name == "Gemini CLI").IsTaken = true;
            on.Screen.Connect!.ContinueCommand.Execute(null);
        });

        void Scope(string name, AgentsSample sample, Action<DrawnScreen> arrange) => Page(name, AgentTab.Scope, sample, arrange);

        void Access(string name, AgentsSample sample, Action<DrawnScreen> arrange) => Page(name, AgentTab.Access, sample, arrange);

        void Page(string name, AgentTab tab, AgentsSample sample, Action<DrawnScreen> arrange) => Screen(
            $"{name}-{size}",
            sample,
            on =>
            {
                on.Screen.Tabs.Chosen = tab;
                on.Screen.ShowsDetail = true;
                arrange(on);
            },
            width,
            height);
    });

    /// <summary>An agent's page with what stands over its two pages, and in a narrow window.</summary>
    [Fact]
    public Task What_stands_over_an_agents_pages_is_drawn_to_files() => Draws(() =>
    {
        Screen("narrow-agent", Claude(), on => on.Screen.Open(on.Screen.Agents[0]), width: 640);
        Screen("kept-blocks", KeptBlocks(), _ => { });
        Screen("kept-blocks-after-upgrade", AfterUpgrade(), on => on.Notice(UseText.Upgraded(new UnlockUpgrade(new VaultUpgradeReport(3, 2, null), 2, KeepsBlocks: true))!));
        Screen("same-vault", MovedAway(), _ => { });
        Screen("refused-reach", Refused(new AgentsRefusal(IsLog: false, null)), _ => { });
        Screen("refused-log", Refused(new AgentsRefusal(IsLog: true, null)), _ => { });
        Screen("set-to-never", Nevers(), on => on.OpenRefused("Gemini CLI"));
        Screen("set-to-never-menu", Nevers(), on =>
        {
            on.OpenRefused("Gemini CLI");
            on.OpenMenuOf(on.Screen.Refused!.WhenItAsks[0]);
        });
        Screen("set-to-never-menu-stays", Nevers().Answer(Who.AllAgents, AccessNodeKind.Projects, AccessRule.Block), on =>
        {
            on.OpenRefused("Gemini CLI");
            on.OpenMenuOf(on.Screen.Refused!.WhenItAsks[0]);
        });
        Screen("set-to-never-long", Nevers(), on => on.OpenRefused("customer-notifications-gateway-helper"));
        Screen("set-to-never-no-name", Nevers(), on => on.OpenRefused("Tools with no name"));
        Screen("set-to-never-smallest", Nevers(), _ => { }, width: 720, height: 520);
        Screen("set-to-never-smallest-page", Nevers(), on => on.OpenRefused("customer-notifications-gateway-helper"), width: 720, height: 520);
        Screen("set-to-never-no-agent", Nevers(new AgentsSample(_others)), _ => { });
        Screen("set-to-never-no-agent-page", Nevers(new AgentsSample(_others)), on => on.OpenRefused("Gemini CLI"));

        try
        {
            InterfaceZoom.Set(200);
            Screen("set-to-never-200", Nevers(), _ => { });
            Screen("set-to-never-200-page", Nevers(), on => on.OpenRefused("Gemini CLI"));
            Screen("set-to-never-200-smallest", Nevers(), on => on.OpenRefused("customer-notifications-gateway-helper"), width: 720, height: 520);
        }
        finally
        {
            InterfaceZoom.Set(100);
        }

        Screen("not-loaded", new AgentsSample(_others).WithClaude(AgentPresence.NotLoaded), _ => { });
    });

    /// <summary>An agent's page with the request that waits over it, then each way it can end.</summary>
    [Fact]
    public Task A_request_over_an_agents_page_is_drawn_to_files() => Draws(() =>
    {
        try
        {
            Request("configure-access", on => on.OpenMenu("keypaste-services dev"));
            Request("request-went-through", _ => { }, AccessRule.Allow, RequestEnd.WentThrough);
            Request("request-goes-through-later", _ => { }, AccessRule.Allow, RequestEnd.GoesThroughWhenAskedAgain);
            Request("request-refused", _ => { }, AccessRule.Block, RequestEnd.Refused);
            Request("request-ran-out", _ => { }, end: RequestEnd.RanOut);
            Request("request-two-projects", _ => { }, isForTwo: true);
            Request("request-switched-off-page", _ => { }, off: ScopeKind.ReadValues);
            Request("request-switched-off-page-many", _ => { }, off: [ScopeKind.Logins, ScopeKind.Notes, ScopeKind.Cards, ScopeKind.Others, ScopeKind.PrivateKeys]);
            Request("configure-access-smallest", on => on.OpenMenu("keypaste-services dev"), width: 720, height: 520);
            InterfaceZoom.Set(200);
            Request("configure-access-200", _ => { });
        }
        finally
        {
            InterfaceZoom.Set(100);
        }

        void Request(string name, Action<DrawnScreen> arrange, AccessRule? picked = null, RequestEnd? end = null, bool isForTwo = false, int width = 1280, int height = 800, params ScopeKind[] off)
        {
            AgentsSample sample = Signed(new AgentsSample("shopfront").WithClaude());
            Screen(
                name,
                sample,
                on =>
                {
                    AgentQuestion question = new(Asked(sample, isForTwo, off)) { IsRecognized = true };
                    RequestNoticeViewModel notice = new(question, AgentsSample.Now.AddMinutes(58), sample.Clock, () => { }, run => run());
                    on.Screen.OpenSettings(question, notice);

                    if (picked is { } answer)
                    {
                        sample.Keep(_claude, "dev", answer);
                    }

                    if (end is { } how)
                    {
                        notice.End(how);
                        on.CloseMenus();
                    }

                    WindowInput.Drain();
                    arrange(on);
                },
                width,
                height);
        }

        static AgentAsk Asked(AgentsSample on, bool isForTwo, ScopeKind[] off)
        {
            if (off.Length > 0)
            {
                return new(_claude, "Claude Code", AskedFor.SwitchOn, []) { Tool = AgentsSample.Claude, SwitchesOff = off, At = AgentsSample.Now };
            }

            var place = on.Access.Place(AgentsSample.Services, "dev");
            AskedKey[] keys = isForTwo ? [on.Database with { In = place }, on.Access.Key("shopfront", "dev", "MAIL_TOKEN") with { In = on.Access.Place("shopfront", "dev") }] : [on.Database];
            return new(_claude, "Claude Code", AskedFor.Command, keys) { Tool = AgentsSample.Claude, What = "npm run migrate", In = isForTwo ? null : place, At = AgentsSample.Now };
        }
    });

    private const string _longProject = "customer-notifications-gateway-integration-europe-west";
    private const string _longFolderName = "Quarterly partner reconciliation for the northern warehouses";

    private static Func<LinkedAccess, AccessSentences> Everything(AgentScopePage page) => page.Turn(ScopeKind.Everything, isOn: true);

    // An agent whose maker is known, as the drawings show it, in their vault of 341 items.
    private static AgentsSample Claude()
    {
        AgentsSample on = new(_others);
        return Signed(on.Filled().WithClaude());
    }

    private static AgentsSample Signed(AgentsSample on)
    {
        on.Set(on.Agents[0] with { Maker = new AgentMaker(MakerCheck.Matches, "Anthropic") });
        return on;
    }

    private static AgentsSample Three()
    {
        AgentsSample on = new(_others);
        return on.Filled().WithThree();
    }

    private static AgentsSample Picked()
    {
        var on = Claude();
        return on.Scope(_claude, page => page.Pick([on.Contents.Folders.Single(folder => folder.Name == "Host").Id], [on.Contents.Items.Single(item => item.Name.Title == "Travel card").Id]));
    }

    private static AgentsSample Logins()
    {
        var on = Claude().Scope(_claude, page => page.Turn(ScopeKind.Logins, isOn: true));
        AgentAccessTree tree = new(on, _claude, on.Contents, AgentsSample.Now);
        on.Access.Keep(tree.Change(tree.At(new AccessPlace { Vault = on.Current.Vault, Item = on.Contents.Items.Single(item => item.Name.Title == "northwind.dev").Id }), AccessRule.Allow).Write(on.Current));
        return on;
    }

    // Everything without asking, and one environment never.
    private static AgentsSample Set() => Claude().Scope(_claude, Everything).Scope(_claude, page => page.Turn(ScopeKind.ReadValues, isOn: true)).Keep(_claude, "prod", AccessRule.Block).Answer(_claude, AccessNodeKind.Everything, AccessRule.Allow);

    private static AgentsSample Long()
    {
        var on = Claude();
        on.Access.Key(_longProject, "integration-testing-europe-west", "PORT");
        on.Holding(ItemKind.Login, _longFolderName, "A login with a name that goes on for longer than any row has room for it");
        return on.Scope(_claude, page => page.Turn(ScopeKind.Logins, isOn: true)).Scope(_claude, page => page.Pick([on.Contents.Folders.Single(folder => folder.Name == _longFolderName).Id], [on.Contents.Items.Single(item => item.Name.Title.StartsWith("A login", StringComparison.Ordinal)).Id]))
            .Keep(_claude, "integration-testing-europe-west", AccessRule.Allow, AccessEnd.AtLock, _longProject);
    }

    // An agent whose Blocks for passwords and card fields came from keypaste 1.0.2, as the conversion writes them.
    private static AgentsSample KeptBlocks()
    {
        var on = new AgentsSample().WithClaude().WithDeeds();
        AccessPlace vault = new() { Vault = on.Access.Current.Vault };
        Say(AccessActions.Read | AccessActions.Use, vault with { Fields = FieldGroup.Passwords }, AccessRule.Block);
        Say(AccessActions.Read | AccessActions.Use, vault with { Fields = FieldGroup.CardFields }, AccessRule.Block);

        return on;

        void Say(AccessActions actions, AccessPlace at, AccessRule answer) =>
            on.Access.Keep(on.Access.Current.With(new AccessSentence(AccessStatement.NewId(), Who.Agent(AgentsSample.Claude), actions, at, null, answer)));
    }

    // What a person who blocked passwords and project variables for every agent in keypaste 1.0.2 finds at the first unlock, as the conversion writes them.
    private static AgentsSample AfterUpgrade()
    {
        var on = new AgentsSample().WithThree();
        AccessPlace vault = new() { Vault = on.Access.Current.Vault };

        foreach (var fields in new[] { FieldGroup.Passwords, FieldGroup.ProjectKeys })
        {
            on.Access.Keep(on.Access.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Read | AccessActions.Use | AccessActions.Make, vault with { Fields = fields }, null, AccessRule.Block)));
        }

        return on;
    }

    // A vault at another path than its rules were made for.
    private static AgentsSample MovedAway()
    {
        var on = Claude();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        on.Moved = new MovedVault("Personal", Path.Combine(home, "Vaults", "Personal.kdbx"), Path.Combine(home, "Documents", "Personal.kdbx"));
        return on;
    }

    private static AgentsSample Refused(AgentsRefusal refusal)
    {
        var on = Claude();
        on.Refusal = refusal;
        return on;
    }

    private static AgentsSample Nevers(AgentsSample? to = null) =>
        (to ?? Claude()).Refusing(Who.Agent("gemini-cli"), Who.Agent("customer-notifications-gateway-helper"), Who.Unnamed);

    // Reading, with keys the person marked not secret.
    private static AgentsSample Marked()
    {
        var on = Claude().Scope(_claude, page => page.Turn(ScopeKind.ReadValues, isOn: true));
        on.KeysNotSecret = 2;
        return on;
    }

    private static AgentCardViewModel Typed(AgentCardViewModel card)
    {
        card.Value!.Replace("made up it");
        return card;
    }

    private static AgentCardViewModel Waiting(AgentCardViewModel card)
    {
        card.InLine(1, 2);
        card.NobodyWaits("Asked 12 minutes ago", "Runs when Claude Code asks again");
        return card;
    }

    private static AgentCardViewModel Detailed(AgentCardViewModel card)
    {
        card.DetailsOpen = true;
        return card;
    }

    private static AgentCardViewModel Chosen(AgentCardViewModel card)
    {
        card.Picked = card.Options[0];
        return card;
    }

    private Task Draws(Action draw) => HeadlessSession.On(() =>
    {
        var output = Environment.GetEnvironmentVariable(_variable);
        Assert.SkipWhen(string.IsNullOrEmpty(output), $"{_variable} is not set");
        _output = Directory.CreateDirectory(output!).FullName;
        InterfaceZoom.Set(100);
        PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Dark);
        draw();
        Assert.True(_failures.Count == 0, string.Join("\n\n", _failures));
    });

    private void Screen(string name, AgentsSample sample, Action<DrawnScreen> arrange, int width = 1280, int height = 800)
    {
        try
        {
            using var _ = sample;
            using RenderedShell app = new();
            app.Clock.AdvanceWallOnly(AgentsSample.Now - app.Clock.GetUtcNow());
            app.Clock.Zone = TimeZoneInfo.Utc;
            app.Window.Width = width;
            app.Window.Height = height;
            app.Window.SetRenderScaling(_scale);
            app.Shell.AgentsOf = _ => (sample, sample);
            DrawnScreen on = new(app, app.Show<AgentsViewModel>(DestinationKind.AgentActivity));
            on.Screen.Tabs.Chosen = AgentTab.Access;
            arrange(on);
            WindowInput.Drain();
            Menus.WaitOutTheEntrance();
            ScreenDrawing.Save(app.Window, _output, name, sheet: true, over: on.Popups);
            File.WriteAllLines(Path.Combine(_output, name + ".text"), ShownText.Lines(app.Window, on.Popups));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _failures.Add($"{name}: {exception}");
        }
    }

    // Each card's own window stands where the drawing places the card, over a frame of the drawing's size.
    private void Cards(string name, Func<AgentCardSample, (string Caption, AgentCardViewModel Card)[]> cards, int height = 800, int[]? opens = null)
    {
        using AgentCardSample on = new();
        Windows(
            name,
            [
                .. cards(on).Select(each =>
                {
                    each.Card.Tick(AgentCardSample.Time * 0.7);
                    return (each.Caption, (PromptWindow)new AgentCardWindow(each.Card));
                }),
            ],
            height,
            opens);
    }

    // With the menus of the cards that are to show one over their windows.
    private void Windows(string name, IReadOnlyList<(string Caption, PromptWindow Window)> cards, int height = 800, int[]? opens = null)
    {
        Canvas captions = new();
        Window desk = new() { Width = 1280, Height = height, Background = new SolidColorBrush(Color.Parse("#0e0e12")), Content = captions, WindowDecorations = WindowDecorations.None };
        List<TopLevel> windows = [];
        desk.Show();
        desk.SetRenderScaling(_scale);

        try
        {
            foreach (var (index, (caption, window)) in cards.Index())
            {
                TextBlock heading = new() { Text = caption, FontSize = 13, FontWeight = FontWeight.SemiBold };
                Canvas.SetLeft(heading, _columns[index] + 2);
                Canvas.SetTop(heading, 52);
                captions.Children.Add(heading);
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Background = desk.Background;
                windows.Add(window);
                window.Show();
                window.SetRenderScaling(_scale);
                window.Position = new PixelPoint((int)((_columns[index] - window.ShadowBand.Left) * _scale), (int)((79 - window.ShadowBand.Top) * _scale));
                WindowInput.Drain();

                if (opens?.Contains(index) == true)
                {
                    AgentCardTests.LeaveRoomForMenus(window);
                    windows.Add(Menus.Open(window.GetVisualDescendants().OfType<SettingRowView>().Single().GetVisualDescendants().OfType<Button>().Single(each => each.Name == "Setting")).Drawn);
                    Menus.WaitOutTheEntrance();
                }
            }

            ScreenDrawing.Save(desk, _output, name, over: windows);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _failures.Add($"{name}: {exception}");
        }
        finally
        {
            foreach (var window in windows.OfType<Window>())
            {
                window.Close();
            }

            desk.Close();
        }
    }

    /// <summary>One state of the Agents screen being drawn, and what is open over the window.</summary>
    private sealed class DrawnScreen(RenderedShell app, AgentsViewModel screen)
    {
        internal AgentsViewModel Screen { get; } = screen;

        internal List<TopLevel> Popups { get; } = [];

        internal void OpenRefused(string name) => Screen.Open(Screen.Rows.OfType<RefusedTool>().Single(row => row.Name == name));

        internal ConnectAgentViewModel Connect()
        {
            Screen.StartConnectCommand.Execute(null);
            return Screen.Connect!;
        }

        internal void Notice(string words)
        {
            ScreenDrawing.SetDrawnState(app.Shell, nameof(app.Shell.Notice), words);
            app.Shell.UpgradeBackup = "vault.kept.kdbx";
        }

        internal void ScrollTo(double top)
        {
            WindowInput.Drain();
            app.Window.GetVisualDescendants().OfType<AgentPageView>().Single().GetVisualDescendants().OfType<ScrollViewer>().First().Offset = new Vector(0, top);
        }

        internal void ScrollSheetToEnd(string tool)
        {
            Screen.OpenConnect(tool);
            WindowInput.Drain();
            app.Window.GetVisualDescendants().OfType<ConnectSheetView>().Single().GetVisualDescendants().OfType<ScrollViewer>().First().ScrollToEnd();
        }

        internal AgentSettingRow Row(string name)
        {
            var access = Screen.Page!.Access;
            return access.Everything.Concat(access.Projects).Concat(access.Outside).Concat(access.Also).Concat(access.Own).Single(row => row.FullName == name);
        }

        internal void CloseMenus()
        {
            WindowInput.Drain();

            foreach (var button in app.Window.GetVisualDescendants().OfType<Button>().Where(each => each.Flyout is MenuFlyout { IsOpen: true }))
            {
                button.Flyout!.Hide();
                Menus.WaitOutTheExit((MenuFlyout)button.Flyout);
            }
        }

        internal void Open(string name) => Row(name).TurnCommand.Execute(null);

        internal void OpenMenu(string name, params string[] open)
        {
            foreach (var over in open)
            {
                Open(over);
            }

            WindowInput.Drain();
            var row = Row(name);

            // A row far from the view isn't made until the page is scrolled near it.
            for (var top = 0; app.Window.GetVisualDescendants().OfType<SettingRowView>().All(view => view.DataContext != row) && top < 2000; top += 200)
            {
                ScrollTo(top);
                WindowInput.Drain();
            }

            OpenMenuOf(row);
        }

        internal void OpenMenuOf(AgentSettingRow row)
        {
            WindowInput.Drain();
            app.Window.GetVisualDescendants().OfType<SettingRowView>().Single(view => view.DataContext == row).BringIntoView();
            WindowInput.Drain();
            var button = app.Window.GetVisualDescendants().OfType<SettingRowView>().Single(view => view.DataContext == row).GetVisualDescendants().OfType<Button>().Single(each => each.Name == "Setting");
            var (_, menu) = Menus.Open(button);

            if (menu != app.Window)
            {
                Popups.Add(menu);
            }
        }
    }
}
