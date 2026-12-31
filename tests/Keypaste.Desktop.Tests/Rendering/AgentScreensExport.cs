using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core.Agents;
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

    private readonly List<string> _failures = [];
    private string _output = string.Empty;

    [Fact]
    public Task The_request_cards_are_drawn_to_files() => Draws(() =>
    {
        Cards("AA4-cards-use", on => [("Development", on.Card(on.Migrate())), ("Then, after Always allow", Step(on.Card(on.Migrate()))), ("Production", on.Card(on.Deploy()))]);
        Cards(
            "AA4-cards-always-allow-use",
            on => [("Choosing what it covers", Step(on.Card(on.Migrate()))), ("This key only", Step(on.Card(on.Migrate()), 0)), ("Everything it can see", Step(on.Card(on.Migrate()), 4))],
            menuOf: 0);
        Cards("who-made-it", on => [("Signed by its maker", on.Card(on.Migrate() with { Maker = new AgentMaker(MakerCheck.Matches, "Anthropic") })), ("Another program using the name", on.Card(on.Migrate() with { Maker = new AgentMaker(MakerCheck.Differs, "Anthropic") })), ("Nobody can check it", on.Card(on.Migrate()))]);
        Cards("AA4-cards-first-time", on => [("Reading a value", on.Card(on.ReadSite())), ("A private key", on.Card(on.Sign()))]);
        Cards("AA4-cards-other", on => [("A key that isn’t saved", Typed(on.Card(on.AddWebhook()))), ("Something outside its projects", on.Card(on.Pick()))]);
        Cards("AA4-cards-after", on => [("A key the agent hands over", on.Card(on.Save())), ("Nobody answered yet", Waiting(on.Card(on.Seed())))]);
        Cards("AA4-cards-expiry", on => [("Expires soon", on.Card(on.SeedExpiring(5))), ("Has expired", on.Card(on.SeedExpiring(-3))), ("Not near its date", on.Card(on.SeedExpiring(60)))]);
        Cards("AA7-add-and-change-cards", on => [("A key a service issues", Typed(on.Card(on.AddStripe())))]);
        Cards("AA7-add-and-change-cards-saving", on => [("You type it", Typed(on.Card(on.AddCron()))), ("The agent sends it", on.Card(on.Save()))]);
        Cards("AA7-add-and-change-cards-more", on => [("A key that isn’t saved", on.Card(on.AddCronAlsoInDev(), () => "made up"))]);
        Cards("more", on => [("A key that has a value", on.Card(on.SaveOver())), ("Long names", Step(on.Card(on.LongNames()))), ("Long names, the whole project", Step(on.Card(on.LongNames()), 2))]);
        Cards("M9-M10-cards", on => [("Move to Trash", on.Card(on.Trash())), ("Replace", on.Card(on.SaveOver())), ("Delete forever", on.Card(on.DeleteForever()))]);
        Cards("M12-cards", on => [("Use a file", on.Card(on.UseFile())), ("Two projects", on.Card(on.Digest())), ("Mark as expired", on.Card(on.Expire()))]);
        Cards("M14-card-details", on => [("Changes how programs start", on.Card(on.Build())), ("Details", Detailed(on.Card(on.Build()))), ("One key found twice", on.Card(on.PickOne()))]);
        Cards("M16-more-cards-shown", on => [("Several values", on.Card(on.ReadThree())), ("A file", on.Card(on.ReadFile())), ("Expired on a date", on.Card(on.ExpireOn()))]);
        Cards("M16-more-cards-most", on => [("Four values", on.Card(on.ReadSeveral(4))), ("As many as can be allowed at once", on.Card(on.ReadSeveral(6)))]);
        Cards("long-values", on => [("40 characters", on.Card(on.ReadLong(6, 40))), ("50 characters", on.Card(on.ReadLong(6, 50))), ("60 characters", on.Card(on.ReadLong(6, 60)))]);
        InterfaceZoom.Set(200);
        Cards("long-values-200", on => [("Six ordinary names", on.Card(on.ReadSeveral(6)))], height: 1450);
        Cards("long-values-200-long", on => [("60 characters", on.Card(on.ReadLong(6, 60, 60)))], height: 1450);
        InterfaceZoom.Set(100);
        Cards("long-values-places", on => [("Alike in their first 80", on.Card(on.ReadLong(6, 81))), ("A 60-character project", on.Card(on.ReadLong(6, 20, 60))), ("Two values", on.Card(on.ReadLong(2, 40)))]);
        Cards("long-values-reason", on => [("A long reason", on.Card(on.ReadLong(6, 50) with { Reason = string.Join(' ', Enumerable.Repeat("Apply migration 0042 before the launch.", 9)) }))]);
        Cards("M16-more-cards-projects", on => [("Two environments", on.Card(on.DigestBoth())), ("Three projects", on.Card(on.Report())), ("Always allow for two", Step(on.Card(on.Digest())))]);
        Cards("M16-more-cards-long", on => [("Two long names", on.Card(on.DigestLong())), ("Always allow", Step(on.Card(on.DigestLong()))), ("One long name", Step(on.Card(on.LongNames())))], menuOf: 2);
        Cards("exact-uses", on => [("Another name", on.Card(on.BuildAs())), ("Always allow", Step(on.Card(on.BuildAs()), 0)), ("Outside a project", on.Card(on.Charge()))]);
        Cards("exact-places", on => [("Two places", on.Card(on.ReadApart())), ("In two environments", on.Card(on.TrashShared(2))), ("In four", on.Card(on.TrashShared(4)))]);
        Cards("exact-picks", on => [("Rows alike", on.Card(on.PickAlike())), ("Two values of one item", on.Card(on.PickFields()))]);
        Cards("exact-rows", on => [("Too long for the row", on.Card(on.PickLong("CUSTOMER_PAYMENTS_WEBHOOK_KEY", "Clients of the agency"))), ("One title, one folder", on.Card(on.PickSame()))]);
        Cards("details", on => [("Details", Detailed(on.Card(on.Deploy()))), ("Picked", Chosen(on.Card(on.Pick()))), ("Wide yes", Step(on.Card(on.Deploy()), 3))]);
    });

    /// <summary>The cards of a program whose yes can't be kept, and of one that is told no names and asks for an item it names itself.</summary>
    [Fact]
    public Task The_cards_of_a_program_the_settings_are_not_for_are_drawn_to_files() => Draws(() =>
    {
        Cards("no-always-allow", on => [("Another run holds its settings", on.Card(on.Migrate(), notKeptFor: AllowHolds.SeveralConnected)), ("Nothing says which program", on.Card(on.ReadSite(), notKeptFor: AllowHolds.NotConnected)), ("A long name", on.Card(on.Migrate() with { Agent = ToolQuestionSample.LongName.Name, Tool = null }, notKeptFor: AllowHolds.SeveralConnected))]);
        Cards("always-allow-until-quits", on => [("A tool nobody can check", UntilItQuits(on.Card(on.MigrateByHelper()))), ("A long name", UntilItQuits(on.Card(on.MigrateByHelper(ToolQuestionSample.LongName.Name)))), ("The ends to pick from", Step(on.Card(on.MigrateByHelper())))], menuOf: 2, menuRow: 2);
        Cards("long-name-head", on => [("A long name", on.Card(on.MigrateByHelper(ToolQuestionSample.LongName.Name))), ("In a line", InLine(on.Card(on.MigrateByHelper(ToolQuestionSample.LongName.Name)))), ("In a line, signed", InLine(on.Card(on.MigrateByHelper(ToolQuestionSample.LongName.Name) with { Maker = new AgentMaker(MakerCheck.Matches, "Anthropic") })))]);

        try
        {
            InterfaceZoom.Set(200);
            Cards("long-name-head-200", on => [("A long name", on.Card(on.MigrateByHelper(ToolQuestionSample.LongName.Name)))]);
            Cards("long-name-head-in-line-200", on => [("In a line", InLine(on.Card(on.MigrateByHelper(ToolQuestionSample.LongName.Name))))]);
            Cards("always-allow-until-quits-200", on => [("A long name", UntilItQuits(on.Card(on.MigrateByHelper(ToolQuestionSample.LongName.Name))))]);
        }
        finally
        {
            InterfaceZoom.Set(100);
        }

        Cards("name-in-details", on => [("Details", Detailed(on.Card(on.MigrateByHelper(ToolQuestionSample.LongName.Name)))), ("A name it gave itself", Detailed(on.Card(Unnamed(on.Trash(), ToolQuestionSample.LongName.Name))))]);
        Cards("told-no-names", on => [("No name", on.Card(Unnamed(on.ReadSite(), string.Empty))), ("A name it gave itself", on.Card(Unnamed(on.Trash(), "Claude Code"))), ("Not recognized", on.Card(on.ReadSite(), notKeptFor: AllowHolds.ForItsMaker))]);

        static AgentCardViewModel UntilItQuits(AgentCardViewModel card)
        {
            Step(card).Rows[^1].Choices[^1].Command.Execute(null);
            return card;
        }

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
            Page("unsigned-access", new AgentsSample().WithHelper(), on => on.OpenMenu("Development"));
            Page("unsigned-allowed", new AgentsSample().WithHelper().Keep(Who.AllAgents, "dev", AccessRule.Allow), on => on.OpenMenu("keypaste-services dev"));
            Page("unsigned-not-connected", new AgentsSample().WithHelper(AllowHolds.NotConnected), on => on.OpenMenu("Development"));
            Page("unsigned-several", new AgentsSample().WithHelper(AllowHolds.SeveralConnected), on => on.OpenMenu("Development"));
            Page("unsigned-not-asked", new AgentsSample().WithHelper(AllowHolds.NotConfirmed, AgentConfirmation.NotAsked).Keep(Who.AllAgents, "dev", AccessRule.Allow), on => on.OpenMenu("keypaste-services dev"));
            Page("any-program-menu", new AgentsSample().WithHelper(), on =>
            {
                on.ScrollTo(260);
                on.OpenMenu("Any program using this name");
            });
            Page("any-program", new AgentsSample().WithHelper(AllowHolds.ForAnyProgram).Keep(Who.AllAgents, "dev", AccessRule.Allow), _ => { });
            Page("not-theirs", new AgentsSample().WithHelper(AllowHolds.NotConfirmed, AgentConfirmation.No), on => on.OpenMenu("Development"));
            Page("not-theirs-connect", new AgentsSample().WithHelper(AllowHolds.NotConfirmed, AgentConfirmation.No), on => on.Screen.ConnectAgain(on.Screen.Page!.Agent!));
            Page("values-at-once", Unbound(), on =>
            {
                on.ScrollTo(260);
                on.OpenMenu("Values in one request");
            });
            var quits = new AgentsSample().WithHelper();
            Page("add-after-it-quit", quits, on =>
            {
                on.Screen.Page!.AddPlaceCommand.Execute(null);
                quits.WithHelper(AllowHolds.NotConnected);
            });
            Page("unproven-on-node", UnprovenOnNode(), _ => { });
            Page("signed", Signed(AgentConfirmation.Yes), on => on.OpenMenu("keypaste-services dev"));
            Page("unproven", Signed(AgentConfirmation.Yes, isProven: false), _ => { });
            Page("signed-not-asked", Signed(AgentConfirmation.NotAsked), _ => { });
            Page("long-name", new AgentsSample().WithHelper(name: longName).Keep(Who.AllAgents, "dev", AccessRule.Allow), on => on.OpenMenu("keypaste-services dev"));
            Page("beside-all", new AgentsSample().WithThree().WithHelper().Keep(Who.Agent("my-helper"), "dev", AccessRule.Allow), on => on.Screen.OpenAgent("my-helper"));
            Page("add-an-override", new AgentsSample().WithThree().WithHelper(AllowHolds.NotConnected), on =>
            {
                on.Screen.OpenAgent("my-helper");
                on.Screen.Page!.AddPlaceCommand.Execute(null);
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
            AgentAccessPage page = new(on.Access, Who.AllAgents, true, AgentsSample.Now, _ => null);
            on.Access.Keep(page.Answer(page.Doing(AccessActions.Read)[1], AccessRule.Ask, null)(on.Access.Current));
            on.Access.Keep(page.See(SeenChoice.Everything)(on.Access.Current));
            on.Access.Keep(page.AskTogether(6)(on.Access.Current));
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
        Screen("AA2-own-question-row", new AgentsSample { Question = AgentsSample.OwnQuestion }.WithClaude(), _ => { });
        Screen("AA2-own-question", new AgentsSample { Question = AgentsSample.OwnQuestion }.WithClaude(), on => on.Screen.Page!.Others[^1].PressCommand.Execute(null));
        Screen("AA2-own-question-stopped-row", new AgentsSample { Question = AgentsSample.StoppedQuestion }.WithClaude(), _ => { });
        Screen("AA2-own-question-stopped", new AgentsSample { Question = AgentsSample.StoppedQuestion }.WithClaude(), on => on.Screen.Page!.Others[^1].PressCommand.Execute(null));
        Screen(
            "AA2-own-question-several",
            new AgentsSample { Question = AgentsSample.OwnQuestion }.WithThree().Keep(Who.Agent(AgentsSample.Claude), "prod", AccessRule.Block),
            on => on.Screen.OpenAgent(AgentsSample.Claude));
    });

    [Fact]
    public Task The_agents_pages_are_drawn_to_files() => Draws(() =>
    {
        Screen("AA2-agent-page-one-agent", Claude(), _ => { });
        Screen("AA2-agent-page-all-agents", new AgentsSample().WithThree().Keep(Who.AllAgents, "dev", AccessRule.Allow).Keep(_cursor, "prod", AccessRule.Block), _ => { });
        Screen("AA2-agent-page-override", new AgentsSample().WithThree().Keep(_cursor, "prod", AccessRule.Block), on => on.Screen.Open(on.Screen.Agents[1]));
        Screen("AA2-agent-page-change", new AgentsSample().WithClaude().WithDeeds().Keep(Who.AllAgents, "dev", AccessRule.Allow), on => on.OpenMenu("keypaste-services dev"));
        Screen("AA2-agent-page-exceptions", Excepted(), _ => { });
        Screen("AA2-agent-page-private-keys-except", HeldBack(), _ => { });
        Screen("kept-blocks", KeptBlocks(), _ => { });
        Screen("kept-blocks-reading-open", KeptBlocks(), on =>
        {
            on.Row("Read values into the conversation").PressCommand.Execute(null);
            on.ScrollTo(200);
        });
        Screen("kept-blocks-after-upgrade", AfterUpgrade(), on => on.Notice(UseText.Upgraded(new UnlockUpgrade(new VaultUpgradeReport(3, 2, null), 2, KeepsBlocks: true))!));
        Screen("kept-blocks-wider-allow", KeptBlocks(withAllow: true), _ => { });
        Screen("AA2-agent-page-project-choices", Excepted(), on => on.OpenMenu("keypaste-services, all environments"));
        Screen("AA2-agent-page-reading-open", Marked(), on =>
        {
            on.Row("Read values into the conversation").PressCommand.Execute(null);
            on.ScrollTo(200);
        });
        Screen("M11-same-vault", MovedAway(), _ => { });
        Screen("M15-agents-refused-reach", Refused(new AgentsRefusal(IsLog: false, null)), _ => { });
        Screen("M15-agents-refused-log", Refused(new AgentsRefusal(IsLog: true, null)), _ => { });
        Screen("AA2-agent-page-not-loaded", Claude(AgentPresence.NotLoaded), _ => { });
        Screen("AA2-agent-page-can-see", Claude(), on => on.OpenMenu("Can see"));
        Screen("AA2-agent-page-values-in-one-request", Claude(), on => on.OpenMenu("Values in one request"));
        Screen("AA2-agent-page-can-see-all-items", Claude(), on =>
        {
            Kept(on, "Projects…", picker => picker.Tiles[0].IsTaken = true);
            on.Screen.See!.Picker.Tiles[0].IsTaken = true;
        });
        Screen("AA2-agent-page-can-see-some-projects", Claude(_others), on => Kept(on, "Projects…", picker => Leave(picker, "mobile-api")));
        Screen("AA2-agent-page-can-see-you-pick", Claude(), on => Kept(on, "You pick…", Pick));
        Screen("AA2-agent-page-narrow", Claude(), on => on.Screen.Open(on.Screen.Agents[0]), width: 640);
        Screen("AA1-connect-ask", Claude(), on => on.When(1));
        Screen("AA1-connect-ask-every-time", Claude(), on => on.When(0));
        Screen("AA1-connect-ask-you-pick", Claude(), on => on.When(2));
        Screen("AA1-connect-dont-ask", Claude(), on => on.When(3));
        Screen("AA7-add-and-change-agent-page", Made(), _ => { });
        Screen("AA7-add-and-change-agent-page-open", Made(), on =>
        {
            on.Row("Add and change items").PressCommand.Execute(null);
            on.ScrollTo(31);
        });
        Screen("add-a-project-or-item", Claude(), on =>
        {
            on.Screen.Page!.AddPlaceCommand.Execute(null);
            on.Screen.AddPlaces!.Rows[1].Toggle();
        });
    });

    // Answers that don't hold all over what their rows name.
    private static AgentsSample Excepted()
    {
        var on = new AgentsSample().WithClaude().WithDeeds();
        var place = on.Access.Place("keypaste-services", "dev");
        AccessPlace vault = new() { Vault = on.Access.Current.Vault };
        Say(AccessActions.Use, vault with { Stages = StageKind.Production }, null, AccessRule.Block);
        Say(AccessActions.Use, vault with { Project = place.ProjectId, Names = new ProjectNames(place.Project, null) }, null, AccessRule.Allow);
        Say(AccessActions.Read | AccessActions.Use, vault, new RuledType(FieldType.Certificate), AccessRule.Block);
        return on;

        void Say(AccessActions actions, AccessPlace at, RuledType? kind, AccessRule answer) =>
            on.Access.Keep(on.Access.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, actions, at, kind, answer)));
    }

    // An agent whose Blocks for passwords and card fields came from keypaste 1.0.2, as the conversion writes them.
    private static AgentsSample KeptBlocks(bool withAllow = false)
    {
        var on = new AgentsSample().WithClaude().WithDeeds();
        AccessPlace vault = new() { Vault = on.Access.Current.Vault };
        Say(AccessActions.Read | AccessActions.Use, vault with { Fields = FieldGroup.Passwords }, AccessRule.Block);
        Say(AccessActions.Read | AccessActions.Use, vault with { Fields = FieldGroup.CardFields }, AccessRule.Block);

        if (withAllow)
        {
            var place = on.Access.Place(AgentsSample.Services, "dev");
            Say(AccessActions.Use, vault with { Project = place.ProjectId, Names = new ProjectNames(place.Project, null) }, AccessRule.Allow);
        }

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

    // Private keys without asking, but for an item set to ask.
    private static AgentsSample HeldBack()
    {
        var on = new AgentsSample().WithClaude().WithDeeds();
        AccessPlace item = new() { Vault = on.Access.Current.Vault, Item = on.Northwind().Item };
        Keep(page => page.See(SeenChoice.Everything));
        Keep(page => page.Answer(page.CanUse()[^1], AccessRule.Allow, null));
        Keep(page => page.Add(item, AccessRule.Ask, null));
        return on;

        void Keep(Func<AgentAccessPage, Func<LinkedAccess, AccessSentences>> change) =>
            on.Access.Keep(change(new AgentAccessPage(on.Access, Who.Agent(AgentsSample.Claude), true, AgentsSample.Now, _ => null))(on.Access.Current));
    }

    // Reading, with keys the person marked not secret.
    private static AgentsSample Marked()
    {
        var on = Claude();
        on.KeysNotSecret = 2;
        return on;
    }

    private static AgentsSample Made() => new AgentsSample().WithClaude().WithDeeds(made: true).Keep(Who.AllAgents, "dev", AccessRule.Allow, AccessEnd.AtLock);

    private static AgentsSample Claude(AgentPresence presence, params string[] others) =>
        new AgentsSample(others).WithClaude(presence).WithDeeds().Keep(Who.AllAgents, "dev", AccessRule.Allow, AccessEnd.AtLock);

    private static AgentsSample Claude(params string[] others) => Claude(AgentPresence.InSession, others);

    private static SeenPickerViewModel Sees(DrawnScreen on, string choice)
    {
        on.Row("Can see").Choices.Single(each => each.Label == choice).Command!.Execute(null);
        return on.Screen.See!.Picker;
    }

    // The drawings show the sheet over a page that already holds what it chooses.
    private static void Kept(DrawnScreen on, string choice, Action<SeenPickerViewModel> choose)
    {
        choose(Sees(on, choice));
        on.Screen.See!.SaveCommand.Execute(null);
        Sees(on, choice);
    }

    private static void Leave(SeenPickerViewModel picker, string project)
    {
        picker.ProjectRows[0].Toggle();
        picker.ProjectRows.Single(row => row.Name == project).Toggle();
    }

    // The drawing's ticks: all projects, a folder of eight and one item, which come to twelve.
    private static void Pick(SeenPickerViewModel picker)
    {
        picker.Tiles[2].IsTaken = true;
        picker.Places.Single(row => row.Name == "Host").Toggle();
        picker.Items.Single(row => row.Name == "Postgres - Default").Toggle();
    }

    private static AgentCardViewModel Step(AgentCardViewModel card, int? size = null)
    {
        Assert.True(card.OffersChoosing, "the card has no second step to draw");
        card.IsInFront = true;
        card.ChooseCommand.Execute(null);

        if (size is { } chosen)
        {
            card.Rows[0].Choices[chosen].Command.Execute(null);
        }

        return card;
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
    private void Cards(string name, Func<AgentCardSample, (string Caption, AgentCardViewModel Card)[]> cards, int? menuOf = null, int height = 800, int menuRow = 0)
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
            menuOf,
            height,
            menuRow);
    }

    private void Windows(string name, IReadOnlyList<(string Caption, PromptWindow Window)> cards, int? menuOf = null, int height = 800, int menuRow = 0)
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

                if (menuOf == index)
                {
                    var button = window.GetVisualDescendants().OfType<Button>().Where(row => row.Classes.Contains("may-row") && row.IsEffectivelyVisible).ElementAt(menuRow);
                    var (_, menu) = Menus.Open(button);
                    Menus.WaitOutTheEntrance();

                    if (menu != window)
                    {
                        windows.Add(menu);
                    }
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

        internal ConnectAgentViewModel Connect()
        {
            Screen.StartConnectCommand.Execute(null);
            return Screen.Connect!;
        }

        internal void When(int tile)
        {
            Screen.Page!.ChangeWhenCommand.Execute(null);
            Screen.When!.Tiles[tile].IsTaken = true;
        }

        internal void Notice(string words)
        {
            ScreenDrawing.SetDrawnState(app.Shell, nameof(app.Shell.Notice), words);
            app.Shell.UpgradeBackup = "vault.kept.kdbx";
        }

        internal void ScrollTo(double top)
        {
            WindowInput.Drain();
            app.Window.GetVisualDescendants().OfType<AgentPageView>().Single().FindAncestorOfType<ScrollViewer>()!.Offset = new Vector(0, top);
        }

        internal void ScrollSheetToEnd(string tool)
        {
            Screen.OpenConnect(tool);
            WindowInput.Drain();
            app.Window.GetVisualDescendants().OfType<ConnectSheetView>().Single().GetVisualDescendants().OfType<ScrollViewer>().First().ScrollToEnd();
        }

        internal AgentSettingRow Row(string name) => Screen.Page!.Uses.Concat(Screen.Page.Others).Single(row => Word.Join(row.Name) == name);

        internal void OpenMenu(string name)
        {
            WindowInput.Drain();
            var row = Row(name);
            var button = app.Window.GetVisualDescendants().OfType<SettingRowView>().Single(view => view.DataContext == row).GetVisualDescendants().OfType<Button>().First();
            var (_, menu) = Menus.Open(button);

            if (menu != app.Window)
            {
                Popups.Add(menu);
            }
        }
    }
}
