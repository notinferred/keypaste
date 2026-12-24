using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The drawn states of Agents: the seeder puts each AI tool the list draws on a computer of the state's own, in the state its row
/// names (in session, recently seen, set up, not set up or unreadable), opens the row or Every agent the list marks, and the sheet the
/// drawing has open over it.
/// </summary>
internal static partial class ScreenDrawing
{
    // An agent row's state, in the list's words for it.
    private const string _inSession = "In session";

    private const string _recentlySeen = "Recently seen";

    private const string _notSetUp = "Not set up";

    private const string _cantTell = "Can’t tell";

    /// <summary>Whether a state's list is Agents'.</summary>
    private static bool IsAgents(DrawnSample? sample) => SelectedPlace(sample) == Keypaste.Desktop.Resources.Strings.Agents;

    // The place the sidebar marks, by its words.
    private static string? SelectedPlace(DrawnSample? sample) => sample?.Sidebar?.FirstOrDefault(place => place.Selected)?.Place;

    /// <summary>Why the seeder can't show an Agents state from its sample, or null when it can.</summary>
    private static string? AgentsUnseeded(DrawnSample sample)
    {
        if (sample.Menus is { Count: > 0 })
        {
            return "it draws an open menu, which the seeder doesn't open";
        }

        if (IsVaultChoice(sample))
        {
            if (sample.Sheet?.Radios is not [var all, var limited] || all.Name != Keypaste.Desktop.Resources.Strings.AllVaults ||
                limited.Name != Keypaste.Desktop.Resources.Strings.OnlyThese || all.Chosen == limited.Chosen)
            {
                return "the vault preview needs a choice between All vaults and Only these; a single-vault radio list is not offered";
            }

            if ((sample.Sheet.Note is not null || sample.Sheet.Lines is { Count: > 0 }) && EarlierArguments(sample) is null)
            {
                return "the preview of a wider command needs the tool's earlier exposure settings, which the sample does not give";
            }

            if (all.Chosen && sample.Sheet.Checks is { Count: > 0 } || limited.Chosen && sample.Sheet.Checks is not { Count: > 0 })
            {
                return "vault checkboxes are shown only when choosing Only these";
            }
        }

        if (sample.Sheet?.Tools?.FirstOrDefault(found => Tool(found.Name) is null) is { } stranger)
        {
            return $"its sheet's {stranger.Name} names no AI tool keypaste knows";
        }

        return sample.List?.Rows?.Where(row => row.Name != Keypaste.Desktop.Resources.Strings.EveryAgent).FirstOrDefault(row => Tool(row.Name) is null) is { } unknown
            ? $"its row {unknown.Name} names no AI tool keypaste knows"
            : null;
    }

    // An AI tool keypaste knows, by the name the list draws.
    private static McpClient? Tool(string name) => McpClientCatalog.All.FirstOrDefault(client => client.DisplayName == name);

    private sealed record DrawnAgentRequest(McpClient Tool, string Item, string Field);

    // A sidebar count alone gives no item or field to ask for.
    private static DrawnAgentRequest? PendingRequest(DrawnSample sample)
    {
        const string wants = " wants";
        return sample.Text.SkipWhile(run => !run.EndsWith(wants, StringComparison.Ordinal)).Take(4).ToArray() is [var who, var field, "from", var item]
            && Tool(who[..^wants.Length]) is { } tool ? new(tool, item, field) : null;
    }

    // The open tool's access row names the field it used, while a strip alone names no field.
    private static DrawnAgentRequest? GrantedRequest(DrawnSample sample) =>
        sample.Item is { } agent && Tool(agent.Title) is { } tool
        && sample.Text.SkipWhile(run => run != Keypaste.Desktop.Resources.Strings.AccessRightNow).Take(6).ToArray() is [_, "until lock", "End", var item, "used", var field]
            ? new(tool, item, field)
            : null;

    // What the tool's entry started keypaste with before, from the line the drawing takes out: - "args": ["mcp", "--expose", "tag:env:*"].
    private static string[]? EarlierArguments(DrawnSample sample) =>
        sample.Text.Select(run => Regex.Match(run, @"^- ""args"": (?<arguments>\[.+\])$")).FirstOrDefault(found => found.Success) is { } line
            ? System.Text.Json.JsonSerializer.Deserialize<string[]>(line.Groups["arguments"].Value)
            : null;

    private static bool IsVaultChoice(DrawnSample sample) =>
        sample.Item is { } agent && sample.Sheet?.Title == Keypaste.Desktop.Resources.UseText.VaultsCanReach(agent.Title);

    private static void DrawAgentsSeeded(string id, DrawnSample sample, string output, int width, double scaling, Action<Window, string>? check)
    {
        var temporary = Directory.CreateTempSubdirectory("keypaste-drawn-state-").FullName;
        // The pages write the home folder as ~, read from HOME, so a tool's ~/.claude.json is this computer's own.
        var userProfile = Environment.GetEnvironmentVariable("HOME");
        var tools = new FakeTools(Path.Combine(temporary, "computer"));
        // All vaults requires the default home of this isolated computer and an ordinary pipe.
        var directory = IsVaultChoice(sample) ? Path.Combine(tools.Home, KeypasteHome.DirectoryName) : temporary;
        Environment.SetEnvironmentVariable("HOME", tools.Home);

        try
        {
            var documents = Directory.CreateDirectory(Path.Combine(tools.Home, "Documents")).FullName;
            var path = Path.Combine(documents, (sample.Vault ?? "Personal") + ".kdbx");
            if (IsVaultChoice(sample))
            {
                foreach (var choice in sample.Sheet!.Checks ?? [])
                {
                    if (string.IsNullOrWhiteSpace(choice.Name) || Path.GetFileName(choice.Name) != choice.Name ||
                        !Keypaste.Core.Settings.LocalAccount.Hold(directory, Path.Combine(documents, choice.Name + ".kdbx")))
                    {
                        throw new UnseededException("the isolated account cannot hold the vault named by this checkbox");
                    }
                }
            }

            var pending = PendingRequest(sample);
            var granted = GrantedRequest(sample);
            FillFromSample(path, sample, pending, granted);

            var clock = new ManualClock(_sampleNow);
            // An endpoint no system can name leaves agents unable to reach the vault, as the drawing's note says.
            var unreachable = sample.Text.Any(run => run.StartsWith("Agents can\u2019t reach this vault", StringComparison.Ordinal)) ? "not/a/pipe" : null;
#pragma warning disable CA2000 // The authority owns the session it serves and disposes it.
            using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: directory), unreachable, () => new AllowsOneUntilLock(granted));
#pragma warning restore CA2000
            var session = authority.Session;

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
            }

            var rows = sample.List?.Rows?.Where(row => row.Name != Keypaste.Desktop.Resources.Strings.EveryAgent).ToList() ?? [];

            foreach (var row in rows)
            {
                Install(tools, Tool(row.Name)!, row.Sub, row.Selected ? EarlierArguments(sample) : null);
            }

            // The tools a Connect sheet found that the list doesn't name, each found and not set up; one not installed isn't put here.
            foreach (var found in sample.Sheet?.Tools ?? [])
            {
                if (found.Sub == Keypaste.Desktop.Resources.Strings.Found && Tool(found.Name) is { } tool && rows.All(row => row.Name != found.Name))
                {
                    Install(tools, tool, _notSetUp);
                }
            }

            // A rule saved for the open agent in a project, as its row "In keypaste-services | Always allow saved rule" draws it; saved first, since a change of rules ends what is allowed until the vault locks.
            if (sample.List?.Rows?.FirstOrDefault(row => row.Selected) is { } open && Tool(open.Name) is { } owner)
            {
                SaveProjectRules(authority, owner.Id, sample.Tables ?? []);
            }

            // A tool recently seen asked an hour ago; one in session holds its connection while the state is drawn.
            foreach (var row in rows.Where(row => row.Sub == _recentlySeen))
            {
                Seen(directory, session, Tool(row.Name)!, clock.GetUtcNow().AddHours(-1));
            }

            using var held = new CancellationTokenSource();
            var serving = authority.Status as AuthorityStatus.Serving;
            Assert.Equal(unreachable is null, serving is not null);

            // The folder an agent in session says it runs in, as its Running in row draws it before the words that say it's the agent's.
            var folder = sample.Table(Keypaste.Desktop.Resources.Strings.RunningIn)?.Replace(Keypaste.Desktop.Resources.Strings.SaidByTheAgentNotVerified, string.Empty, StringComparison.Ordinal);

            foreach (var row in rows.Where(row => row.Sub == _inSession))
            {
                Attach(serving!, path, Tool(row.Name)!, folder, held.Token);
            }

            if (granted is not null)
            {
                AllowUntilLock(serving!, path, granted);
            }

            // The vault a registration naming none reaches: the one keypaste chose, the vault in view.
            Keypaste.Core.Settings.ChosenVault.Choose(directory, path, onlyIfNone: false);

            var clipboard = new FakeClipboard();
            using var shell = new ShellViewModel(session, directory, authority, clipboard: clipboard, clock: clock, post: UiThread.Post, web: new DrawnWebLauncher())
            {
                Tools = () => tools.Connector(),
            };
            using var waiting = pending is null ? null : RequestsWaiting(authority, path, 1, [], pending.Item, pending.Tool.Id, pending.Field);

            clock.Advance(TimeSpan.FromSeconds(1));
            var window = new MainWindow { Width = width, Height = _height };
            window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
            window.Show();

            if (scaling != 1)
            {
                window.SetRenderScaling(scaling);
            }

            try
            {
                shell.Current = Destinations.Of(DestinationKind.AgentActivity);
                var agents = Assert.IsType<AgentActivityViewModel>(shell.Content);
                Settle(agents.Looking);
                agents.Refresh();
                WindowInput.Drain();
                ShowAgent(agents, sample);
                ShowStrip(shell, sample);
                _steps.GetValueOrDefault(id)?.Show?.Invoke(new Drawing(sample, window, shell, session, clipboard, clock, directory));
                WindowInput.Drain();

                ShowSampleCounts(window, shell, sample);
                Save(window, output, id);
                check?.Invoke(window, id);
            }
            finally
            {
                window.Close();
                waiting?.Cancel();
                held.Cancel();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", userProfile);
            Directory.Delete(temporary, recursive: true);
        }
    }

    // Each table row "In <project> | <answer> saved rule", saved for the agent as the rules file keeps it.
    private static void SaveProjectRules(AppAuthority authority, string agent, IReadOnlyList<string> tables)
    {
        foreach (var row in tables)
        {
            if (Regex.Match(row, $@"^{Keypaste.Desktop.Resources.Strings.In} (?<project>\S+) \| (?<answer>.+?) ?{Keypaste.Desktop.Resources.Strings.SavedRule}$") is not { Success: true } saved)
            {
                continue;
            }

            var answer = saved.Groups["answer"].Value.Trim() switch
            {
                var words when words == Keypaste.Desktop.Resources.Strings.AlwaysAllow => AccessRule.Allow,
                var words when words == Keypaste.Desktop.Resources.Strings.Block => AccessRule.Block,
                _ => AccessRule.Ask,
            };
            var scope = new TypeRule(null, agent, ThisVault: false, saved.Groups["project"].Value, answer);
            Assert.True(authority.ChangeRules(agent, rules => rules.Setting(scope, answer, confirmed: true)).Changed, $"the rule for {agent} in {scope.Project} was not saved");
        }

        // Per type's Emails, the one row drawn with an answer of its own.
        if (tables.Contains($"Emails | {Keypaste.Desktop.Resources.Strings.AskEveryTime}"))
        {
            var emails = new TypeRule(new RuledType(Core.FieldType.Email), agent, ThisVault: false, null, AccessRule.Ask);
            Assert.True(authority.ChangeRules(agent, rules => rules.Setting(emails, AccessRule.Ask, confirmed: true)).Changed);
        }
    }

    // An actual release populates both the access row and the activity log.
    private static void AllowUntilLock(AuthorityStatus.Serving serving, string vault, DrawnAgentRequest request)
    {
        var (tool, entry, field) = request;
        var reply = Task.Run(async () =>
        {
            await using var client = await ApproverClient.TryConnectAsync(serving.Endpoint, TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
            Assert.NotNull(client);
            Assert.True((await client.AttachAsync(new AttachRequest(vault) { Client = new AttachClient(tool.Id, "1", tool.Id) }, CancellationToken.None).ConfigureAwait(false))!.Attached);
            return await client.RequestAsync(
                new CredentialRequest
                {
                    Entry = entry,
                    Field = field,
                    Reason = "run the newsletter migration",
                    Exposure = ["**"],
                    ClientName = tool.Id,
                    ClientLabel = tool.Id,
                    Vault = vault,
                    Session = serving.Session,
                },
                CancellationToken.None).ConfigureAwait(false);
        });

        while (!reply.IsCompleted)
        {
            WindowInput.Drain();
            Thread.Sleep(10);
        }

        Assert.True(reply.Result?.Value is not null, $"{tool.DisplayName} was not allowed {entry}: {reply.Result?.Reason}");
    }

    /// <summary>Allows only the field the drawing shows granted and holds any other request open.</summary>
    private sealed class AllowsOneUntilLock(DrawnAgentRequest? granted) : IApprovalChannel
    {
        public async ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
        {
            if (granted is not null && prompt.Label == granted.Tool.Id && prompt.Entry == granted.Item && prompt.Field == granted.Field && prompt.OffersAlways)
            {
                return ApprovalAnswer.AlwaysAllowed;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return ApprovalAnswer.Denied;
        }
    }

    /// <summary>Puts a tool on the computer: found and connected, found only, or with a settings file keypaste can't read.</summary>
    private static void Install(FakeTools tools, McpClient tool, string? state, string[]? arguments = null)
    {
        var connected = state is not (_notSetUp or _cantTell);

        // A connected tool's entry names it by its label, as Connect writes it, so its requests and its registration are one row.
        string[] entry = [.. arguments ?? ["mcp"], "--client-label", tool.Id];

        switch (tool.Id)
        {
            case McpClient.ClaudeCodeId:
                tools.ClaudeCode(connected, entry);
                break;
            case "gemini-cli" when state == _cantTell:
                tools.GeminiUnreadable();
                break;
            case "cursor":
                tools.Cursor(connected, entry);
                break;
            default:
                tools.Plant(tool.Executable ?? tool.Id);
                break;
        }
    }

    // A tool's last request, granted that long ago, as the log a recently seen tool leaves.
    private static void Seen(string home, AppVaultSession session, McpClient tool, DateTimeOffset at)
    {
        Assert.True(Keypaste.Core.Audit.AuditLog.TryOpen(KeypasteHome.AuditPath(home), new ManualClock(at), out var log, out var error), error);

        using (log)
        {
            Assert.True(log.TryAppend(
                new Keypaste.Core.Audit.AuditRecord
                {
                    Tool = "list_entry_names",
                    Client = new Keypaste.Core.Audit.AuditClient(Keypaste.Core.Audit.AuditActor.Agent, tool.Id, null, tool.Id),
                    Decision = Keypaste.Core.Audit.AuditDecision.Granted,
                    Method = Keypaste.Core.Audit.AuditMethod.Automatic,
                    Reason = "names only",
                    Exposure = ["**"],
                    Vault = session.Identity!.Key,
                },
                out var failure), failure);
        }
    }

    // A tool's bridge attached to the vault's session, in the folder it names, held until the state is drawn.
    private static void Attach(AuthorityStatus.Serving serving, string vault, McpClient tool, string? folder, CancellationToken held)
    {
        var client = Task.Run(async () =>
        {
            var connected = await ApproverClient.TryConnectAsync(serving.Endpoint, TimeSpan.FromSeconds(10), held).ConfigureAwait(false);
            Assert.NotNull(connected);
            Assert.True((await connected.AttachAsync(new AttachRequest(vault) { Client = new AttachClient(tool.Id, "1", tool.Id) { Folder = folder } }, held).ConfigureAwait(false))!.Attached);
            return connected;
        }).GetAwaiter().GetResult();
        held.Register(() => client.DisposeAsync().AsTask().GetAwaiter().GetResult());
    }

    /// <summary>Opens the row the list marks, or Every agent, and the sheet the drawing has open over it.</summary>
    private static void ShowAgent(AgentActivityViewModel agents, DrawnSample sample)
    {
        var chosen = sample.List?.Rows?.FirstOrDefault(row => row.Selected);

        if (chosen?.Name == Keypaste.Desktop.Resources.Strings.EveryAgent)
        {
            agents.OpenEveryAgentCommand.Execute(null);
        }
        else if (chosen is not null)
        {
            agents.Open(agents.Rows.Single(row => row.Title == chosen.Name));
        }

        WindowInput.Drain();

        if (sample.Sheet?.Title is not { } title)
        {
            return;
        }

        var row = agents.Selected;

        if (title == Keypaste.Desktop.Resources.Strings.ConnectAnAITool)
        {
            agents.StartConnectCommand.Execute(null);

            foreach (var drawn in sample.Sheet.Tools?.Where(tool => tool.Chosen) ?? [])
            {
                agents.Sheet!.TickCommand.Execute(agents.Sheet.Choices.Single(choice => choice.Title == drawn.Name).Row);
                Settle(agents.Opening);
            }

            // Done alone under tools none of which is ticked: Set it up by hand is open, with the name drawn.
            if (!agents.Sheet!.IsChosen && sample.Sheet.Actions is [var only] && only == Keypaste.Desktop.Resources.Strings.Done)
            {
                agents.Sheet.SetsUpByHand = true;
                agents.Sheet.Name = sample.Text.SkipWhile(run => run != Keypaste.Desktop.Resources.Strings.Name).Skip(1).FirstOrDefault() ?? string.Empty;
            }
        }
        else if (row is not null && title == Keypaste.Desktop.Resources.UseText.VaultsCanReach(row.Title))
        {
            agents.ChangeReachCommand.Execute(row);
            Settle(agents.Opening);
        }
        else if (row is not null)
        {
            agents.ConnectCommand.Execute(row);
            Settle(agents.Opening);
        }

        WindowInput.Drain();

        if (agents.Connection is { } pane)
        {
            if (pane.ChangesReach)
            {
                PreviewVaults(pane, sample.Sheet);
            }
            else
            {
                ShowConnecting(pane, sample.Sheet);
            }
        }
        else if (IsVaultChoice(sample))
        {
            throw new UnseededException("the tool cannot open a vault preview");
        }
    }

    private static void PreviewVaults(ConnectClientViewModel pane, DrawnSheet sheet)
    {
        if (!pane.OffersAllVaults || sheet.Radios is not [var all, _])
        {
            throw new UnseededException("the tool cannot choose All vaults on this computer");
        }

        pane.ReachesAll = all.Chosen;
        Settle(pane.Choosing);
        if (pane.ReachesOnlyThese)
        {
            var checks = sheet.Checks ?? [];
            if (!pane.Vaults.Select(vault => vault.Name).SequenceEqual(checks.Select(choice => choice.Name)))
            {
                throw new UnseededException("the tool's vaults do not match the checkboxes");
            }

            foreach (var (vault, choice) in pane.Vaults.Zip(checks))
            {
                vault.IsChosen = choice.Chosen;
                Settle(pane.Choosing);
            }
        }
    }

    /// <summary>
    /// A tool's part of the Connect sheet as the drawing has it: Set it up by hand open where the drawing heads its lines with them; the
    /// connection under way, which can't be held still, drawn from the state its button reads; or, where a note says what came of it, the
    /// connection run on this computer of the state's own and its check's sentence, since no tool's bridge answers here.
    /// </summary>
    private static void ShowConnecting(ConnectClientViewModel pane, DrawnSheet sheet)
    {
        if (sheet.Lines?.Any(heading => heading == Keypaste.Desktop.Resources.UseText.AddTheseLinesTo(pane.Client.DisplayName)) == true)
        {
            pane.SetsUpByHand = true;
        }

        if (sheet.Busy)
        {
            SetDrawnState(pane, nameof(pane.IsRunning), true);
        }

        if (sheet.Note is { } note)
        {
            pane.ConfirmCommand.Execute(null);
            Settle(pane.ConfirmCommand.ExecutionTask ?? Task.CompletedTask);
            Settle(pane.Checking);

            // "Cursor can reach keypaste.": the sentence the check ends with when the tool's bridge lists what it may see.
            if (note == $"{pane.Client.DisplayName} can reach keypaste.")
            {
                SetDrawnState(pane, nameof(pane.Reaches), true);
                SetDrawnState(pane, nameof(pane.CheckMessage), note);
            }
        }

        WindowInput.Drain();
    }

    // Waits for work the window's thread finishes, running that thread meanwhile.
    private static void Settle(Task work)
    {
        var until = DateTime.UtcNow.AddSeconds(10);

        while (!work.IsCompleted && DateTime.UtcNow < until)
        {
            WindowInput.Drain();
            Thread.Sleep(10);
        }

        Assert.True(work.IsCompletedSuccessfully, work.Exception?.InnerException?.Message ?? "the work never finished");
    }

    // The access strip's sentence, as the drawing words it.
    private static void ShowStrip(ShellViewModel shell, DrawnSample sample)
    {
        if (sample.Strip is { } sentence)
        {
            SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.Sentence), sentence);
            SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.OffersEnd), true);
            SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.IsShown), true);
        }
    }
}
