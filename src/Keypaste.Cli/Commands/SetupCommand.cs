using System.CommandLine;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Ipc;
using Keypaste.Core.Settings;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// Finds the AI clients installed on this machine and points them at this vault.
/// </summary>
/// <remarks>
/// <para>
/// This exists because the alternative was a page of instructions. Wiring keypaste by hand means
/// finding an absolute path to a binary, choosing a scope, and getting a JSON or TOML block right
/// in a file that belongs to somebody else's program — once per client. It was the longest thing
/// between installing keypaste and using it, and none of it was interesting.
/// </para>
/// <para>
/// <b>Where a client ships its own command, keypaste calls it; otherwise it changes only its own entry in the
/// client's file</b>, keeping the first original beside it (<see cref="McpWiring"/>). Every step is printed
/// before anything runs, and one answer or <c>--yes</c> covers the whole run; without a terminal and without
/// <c>--yes</c>, nothing changes. A removal first reads each client's own configuration, and a client holding
/// no keypaste entry is not connected and is left alone.
/// </para>
/// <para>
/// Nothing here touches a vault or a secret. <c>setup</c> writes a path into a configuration file, with run offered
/// and every item in reach, each agent named after its tool, because what that path can release is decided by the rules
/// Every agent follows and each agent's exceptions, which the app with the vault open applies, and a
/// person's answer. A kind of value an agent should never see is Blocked there, which is why <c>--expose</c> is no longer offered.
/// </para>
/// </remarks>
internal static class SetupCommand
{
    private const string _verb = "keypaste setup";

    private static readonly RenamedFlag _tool = new(
        Syntax.Value("--tool", "a,b", "only these, from: " + KnownClientIds(McpClientMachine.CurrentPlatform)), "--client");
    private static readonly Option<bool> _dryRun = Syntax.Flag("--dry-run", "print every step and change nothing");
    private static readonly Option<bool> _remove = Syntax.Flag("--remove", "take keypaste out again, leaving everything else alone");
    private static readonly Option<bool> _askOnce = Syntax.Flag(
        "--ask-once", "also stop the AI tool's own question before it finds or asks through keypaste, where it can be limited to those two");
    private static readonly Option<bool> _link = Syntax.Flag("--link", "print links that have Cursor and VS Code add keypaste");

    internal static CliVerb Command { get; } = new(
        "setup",
        "connect AI tools by registering the bridge, `keypaste mcp`, for them\n\n"
            + "finds the AI tools on this computer and connects each by registering `keypaste mcp`, the bridge it starts to "
            + "reach your vault; you never run that yourself. one that ships its own command is "
            + "configured with it; for one that does not, keypaste changes only its own part of the tool's configuration "
            + "file and keeps the first original beside it.",
        Execute)
    {
        CliOptions.Vault, _tool.Now, _tool.Old, _dryRun, _remove, _askOnce, CliOptions.Yes, _link,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        var platform = McpClientMachine.CurrentPlatform;

        var named = _tool.Value(line, _verb, context.Stderr);

        if (!TrySelectClients(named, platform, out var clients, out var unknown))
        {
            context.Refuse($"keypaste: no AI tool called '{unknown}'.");
            context.Stderr.WriteLine("keypaste: known AI tools: " + KnownClientIds(platform));
            return ExitCode.UsageError;
        }

        if (line.GetValue(_link))
        {
            return WriteLinks(line, context, clients, platform, named);
        }

        var removing = line.GetValue(_remove);
        var dryRun = line.GetValue(_dryRun);
        var askOnce = line.GetValue(_askOnce);

        if (askOnce && removing)
        {
            context.Refuse("keypaste: --ask-once goes with connecting; --remove takes back what it wrote");
            return ExitCode.UsageError;
        }

        var assumeYes = line.GetValue(CliOptions.Yes);

        // A change to other programs' configuration is not something to have answered by whatever the next line of stdin is.
        if (!dryRun && !assumeYes && !context.Prompt.IsInteractive)
        {
            context.Refuse("keypaste setup: --yes is required when stdin is not a terminal; nothing was changed");
            return ExitCode.UsageError;
        }

        var machine = McpClientMachine.From(context.Environment.Get, platform);
        McpBridgeTarget? target = null;
        Dictionary<string, McpServerRegistration> registrations = new(StringComparer.Ordinal);

        if (!removing && !TryRegister(line, context, machine, clients, out target, registrations))
        {
            return ExitCode.UsageError;
        }

        var tools = clients.Select(client => Compose(client, machine, context, removing ? null : registrations[client.Id], askOnce)).ToList();

        if (!tools.Any(tool => tool.Installed))
        {
            WriteSteps(context, tools, link: null, dryRun, offersLinks: false);
            context.Refuse("keypaste: no AI tool keypaste connects is installed here. Nothing was changed.");
            return ExitCode.NotFound;
        }

        if (!removing)
        {
            WriteHeader(context, registrations[clients[0].Id], target!.Note, ChosenVault.Read(context.Environment.Get(KeypasteHome.EnvironmentVariable)));
        }

        var acting = tools.Where(tool => tool.Plan is { IsNotConnected: false }).ToList();
        var link = acting.Count > 0 ? target?.Link : null;
        WriteSteps(context, tools, link, dryRun, offersLinks: target is { Link: null });

        if (dryRun)
        {
            return ExitCode.Success;
        }

        if (acting.Count == 0)
        {
            return tools.Any(tool => tool.Plan is { IsNotConnected: true }) ? ExitCode.Success : ExitCode.ClientsRefused;
        }

        if (!assumeYes && !Confirmed(context, Question(removing, link, acting.Count)))
        {
            context.Refuse("Cancelled. Nothing was changed.");
            return ExitCode.Refused;
        }

        if (link is not null && McpClientSetup.Apply(link) is { Status: McpSetupStatus.LinkFailed } failed)
        {
            context.Refuse($"keypaste: could not {link.Verb} {link.Link.LinkPath}: {failed.Said}. Nothing else was changed.");
            return ExitCode.InternalError;
        }

        if (!removing && !askOnce && !assumeYes)
        {
            acting = OfferAskOnce(context, acting);
        }

        var succeeded = tools.Count(tool => tool.Plan is { IsNotConnected: true });

        foreach (var tool in acting)
        {
            var result = McpClientSetup.Apply(tool.Plan!, context.ProcessRunner);
            Report(context, tool.Client, result, removing);

            // Any link this run needed was made before the first tool step, so the tool's own link now starts this copy.
            if (result.Status == McpSetupStatus.Refused && tool.InstallLink is { } offered)
            {
                Offer(context, tool.Client, offered, alternative: true);
            }

            if (result.Status is McpSetupStatus.Done or McpSetupStatus.NotConnected)
            {
                succeeded++;
            }
        }

        if (succeeded == 0)
        {
            return ExitCode.ClientsRefused;
        }

        if (!removing)
        {
            WriteNextStep(context);
        }

        return ExitCode.Success;
    }

    private static bool TryRegister(
        ParseResult line,
        CliContext context,
        McpClientMachine machine,
        IReadOnlyList<McpClient> clients,
        out McpBridgeTarget? target,
        Dictionary<string, McpServerRegistration> registrations)
    {
        if (!McpServerLocator.TryForSetup(context.ProcessPath, context.AppImage(), out target, out var targetError))
        {
            context.Stderr.WriteLine($"keypaste: {targetError}");
            return false;
        }

        var home = context.Environment.Get(KeypasteHome.EnvironmentVariable);
        var named = VaultLocator.IsNamed(line, context.Environment) && VaultLocator.TryResolve(line, context.Environment, out var resolved, out _)
            ? resolved
            : null;

        // A client may start the bridge without KEYPASTE_HOME or KEYPASTE_APPROVER, and Gemini CLI strips both.
        if (!McpServerLocator.TryPin(machine, home, context.Environment.Get(ApproverEndpoint.EnvironmentVariable), named, ChosenVault.Read(home), out var pins))
        {
            context.Stderr.WriteLine(
                $"keypaste: {KeypasteHome.EnvironmentVariable} is {home}, which a tool started without it does not see; "
                + "choose a vault with keypaste use <path>, or name one with --vault. Nothing was changed.");
            return false;
        }

        // Each agent is named after its tool, which its rules are kept under; a single run wires several, and the audit log tells them apart.
        foreach (var client in clients)
        {
            if (!McpServerRegistration.TryCreate(target.Server, pins, client.Id, [], out var registration, out var invalid))
            {
                context.Stderr.WriteLine($"keypaste: {invalid}");
                return false;
            }

            registrations[client.Id] = registration;
        }

        return true;
    }

    private static Tool Compose(McpClient client, McpClientMachine machine, CliContext context, McpServerRegistration? registration, bool askOnce)
    {
        var detection = McpClientSetup.Detect(client, machine, context.ProcessRunner);

        if (!detection.Found)
        {
            return new Tool(client, Installed: false, Plan: null, Skipped: null);
        }

        if (registration is null)
        {
            return detection.Problem is { } removalProblem
                ? new Tool(client, Installed: true, Plan: null, removalProblem)
                : new Tool(client, Installed: true, McpClientSetup.Remove(client, detection, McpClientConfig.Read(client, machine)), Skipped: null);
        }

        var offered = McpInstallLink.TryCreate(client, machine.Platform, registration, out var installLink, out _) ? installLink : null;

        if (detection.Problem is { } problem)
        {
            return new Tool(client, Installed: true, Plan: null, problem, offered);
        }

        return McpClientSetup.TryConnect(client, detection, registration, link: null, out var plan, out var refusal)
            ? new Tool(client, Installed: true, askOnce && detection.OwnQuestion is { IsStopped: false } question ? plan.Stopping(question) : plan, Skipped: null, offered) { OwnQuestion = detection.OwnQuestion, HasExtension = detection.HasExtension, Narrower = McpClientSetup.NarrowerExposure(McpClientConfig.Read(client, machine).Launch) }
            : new Tool(client, Installed: true, Plan: null, refusal, offered);
    }

    /// <summary>Prints each selected tool's install link, composed from the registration a run would write, and changes nothing.</summary>
    private static int WriteLinks(ParseResult line, CliContext context, IReadOnlyList<McpClient> clients, McpClientPlatform platform, string? named)
    {
        if (line.GetValue(_remove))
        {
            context.Refuse("keypaste: --link prints links that add keypaste; it does not go with --remove");
            return ExitCode.UsageError;
        }

        if (named is { Length: > 0 } && clients.FirstOrDefault(client => !TakesLink(client)) is { } unlinked)
        {
            context.Refuse($"keypaste: {unlinked.Id} takes no install link; {LinkedClientIds(platform)} do");
            return ExitCode.UsageError;
        }

        var linked = clients.Where(TakesLink).ToList();
        var machine = McpClientMachine.From(context.Environment.Get, platform);
        Dictionary<string, McpServerRegistration> registrations = new(StringComparer.Ordinal);

        if (!TryRegister(line, context, machine, linked, out var target, registrations))
        {
            return ExitCode.UsageError;
        }

        // Inside an AppImage the registration starts a link that only a run of setup makes.
        if (target!.Link is { } bridge)
        {
            context.Refuse($"keypaste: {bridge.Link.LinkPath} does not start this copy yet, so a link would start nothing.");
            context.Stderr.WriteLine("keypaste: run keypaste setup, which makes it. Nothing was changed.");
            return ExitCode.UsageError;
        }

        WriteHeader(context, registrations[linked[0].Id], target.Note, ChosenVault.Read(context.Environment.Get(KeypasteHome.EnvironmentVariable)));

        var offered = 0;

        foreach (var client in linked)
        {
            if (McpInstallLink.TryCreate(client, platform, registrations[client.Id], out var link, out var error))
            {
                Offer(context, client, link, alternative: false);
                offered++;
            }
            else
            {
                Line(context, client.Id, "no link");
                context.Stderr.WriteLine($"keypaste: {error}");
            }
        }

        if (offered == 0)
        {
            return ExitCode.ClientsRefused;
        }

        WriteNextStep(context);
        return ExitCode.Success;
    }

    /// <summary>Prints the link that has the tool add keypaste itself, alone on its line so it is copied whole.</summary>
    private static void Offer(CliContext context, McpClient client, string link, bool alternative)
    {
        Line(context, client.Id, (alternative ? "or open" : "open") + $" this link to have {client.DisplayName} add keypaste:");
        context.Stdout.WriteLine(link);
    }

    private static bool TakesLink(McpClient client) => client.InstallLink != McpInstallLinkFormat.None;

    private static string LinkedClientIds(McpClientPlatform platform) =>
        string.Join(" and ", McpClientCatalog.For(platform).Where(TakesLink).Select(client => client.Id));

    private static void WriteSteps(CliContext context, IReadOnlyList<Tool> tools, McpBridgeLink? link, bool dryRun, bool offersLinks)
    {
        if (link is not null)
        {
            Line(context, CliProgram.FileName, link.Display);
        }

        foreach (var tool in tools)
        {
            if (!tool.Installed)
            {
                Line(context, tool.Client.Id, "not installed on this machine");
                continue;
            }

            if (tool.Skipped is { } why)
            {
                Line(context, tool.Client.Id, "skipped");
                context.Stderr.WriteLine($"keypaste: {why}");

                if (offersLinks && tool.InstallLink is { } offered)
                {
                    Offer(context, tool.Client, offered, alternative: true);
                }

                continue;
            }

            context.Stdout.WriteLine(string.Join('\n', tool.Plan!.Display.Split('\n').Select(step => Formatted(tool.Client.Id, step))));

            if (tool.HasExtension)
            {
                Line(context, tool.Client.Id, McpExtension.Twice);
            }

            if (tool.Narrower is { } narrower)
            {
                Line(context, tool.Client.Id, McpClientSetup.ExposureReplaced(narrower));
            }

            if (dryRun)
            {
                foreach (var command in tool.Plan.Steps.OfType<McpClientCommand>())
                {
                    Line(context, tool.Client.Id, "starts: " + command.StartedDisplay);
                }
            }
        }
    }

    /// <summary>Offers to stop each tool's own question before finding and asking, showing what it writes, and adds that to the plans when the person agrees.</summary>
    private static List<Tool> OfferAskOnce(CliContext context, List<Tool> acting)
    {
        var offered = acting.Where(tool => tool.OwnQuestion is { IsStopped: false }).ToList();

        if (offered.Count == 0)
        {
            return acting;
        }

        context.Stdout.WriteLine();
        context.Stdout.WriteLine(McpOwnQuestion.Offer([.. offered.Select(tool => tool.Client.DisplayName)]));

        foreach (var tool in offered)
        {
            Line(context, tool.Client.Id, tool.OwnQuestion!.Edit(stops: true).Display);
        }

        return Confirmed(context, "Write this? [y/N] ")
            ? [.. acting.Select(tool => tool.OwnQuestion is { IsStopped: false } question ? tool with { Plan = tool.Plan!.Stopping(question) } : tool)]
            : acting;
    }

    private static string Question(bool removing, McpBridgeLink? link, int count)
    {
        var these = count == 1 ? "this tool" : $"these {count} tools";

        return removing ? $"Remove keypaste from {these}? [y/N] "
            : link is { Change: McpLinkChange.Replace } ? $"Replace {link.Link.LinkPath} and connect keypaste to {these}? [y/N] "
            : $"Connect keypaste to {these}? [y/N] ";
    }

    private static bool Confirmed(CliContext context, string question) =>
        context.Prompt.ReadLine(question)?.Trim() is { Length: > 0 } answer && answer[0] is 'y' or 'Y';

    private static void Report(CliContext context, McpClient client, McpSetupResult result, bool removing)
    {
        switch (result.Status)
        {
            case McpSetupStatus.Done:
                Line(context, client.Id, (removing ? "removed" : "configured") + Notes(client, result, removing));

                if (result.OwnQuestionProblem is { } problem)
                {
                    context.Stderr.WriteLine($"keypaste: {client.DisplayName}'s own question was left as it was: {problem}");
                }

                return;

            case McpSetupStatus.NotConnected:
                Line(context, client.Id, McpSetupPlan.NothingToRemove);
                return;

            case McpSetupStatus.NotInstalled:
                Line(context, client.Id, $"{client.DisplayName} could not be started");
                return;
        }

        // The client ran and refused, or keypaste left its file alone. The client's own message is the useful one:
        // keypaste does not know what that client's scopes or config are, and paraphrasing would only lose detail.
        Line(context, client.Id, $"{client.DisplayName} refused");

        if (result.Said is { } said)
        {
            context.Stderr.WriteLine(client.Wiring == McpWiring.ConfigFile
                ? $"keypaste: {said}"
                : $"keypaste: {client.DisplayName} said: {said}");
        }
    }

    private static string Notes(McpClient client, McpSetupResult result, bool removing)
    {
        var notes = string.Empty;

        if (result.Backup is { } backup)
        {
            notes += $"; the original is kept as {backup}";
        }

        if (!removing && client.StartsOnlyInTrustedFolders)
        {
            notes += $"; {client.DisplayName} starts keypaste only in folders you have trusted";
        }

        if (client.LoadStep is { } step)
        {
            notes += $"; {step} to {(removing ? "finish" : "load it")}";
        }

        return notes;
    }

    private static bool TrySelectClients(
        string? requested,
        McpClientPlatform platform,
        out IReadOnlyList<McpClient> clients,
        out string unknown)
    {
        unknown = string.Empty;
        var known = McpClientCatalog.For(platform);

        if (requested is not { Length: > 0 })
        {
            clients = known;
            return true;
        }

        List<McpClient> chosen = [];
        foreach (var id in requested.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var client = known.FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));
            if (client is null)
            {
                unknown = id;
                clients = [];
                return false;
            }

            chosen.Add(client);
        }

        if (chosen.Count == 0)
        {
            unknown = requested;
            clients = [];
            return false;
        }

        clients = chosen;
        return true;
    }

    private static void WriteHeader(CliContext context, McpServerRegistration registration, string? note, string? chosen)
    {
        context.Stdout.WriteLine($"keypaste mcp   {registration.Server.Path}");
        context.Stdout.WriteLine(registration.VaultPaths is [var pinned]
            ? $"vault          {pinned}"
            : $"vault          {chosen ?? "none chosen yet"} (the chosen vault; the tool's configuration names none)");

        if (registration.AuditLogPath is { } auditLog)
        {
            context.Stdout.WriteLine($"audit log      {auditLog}");
        }

        if (registration.ApproverName is { } approver)
        {
            context.Stdout.WriteLine($"approver       {approver}");
        }

        context.Stdout.WriteLine("can see        what Every agent's rules and its own page allow, in the keypaste app's Agents or `keypaste agents`");
        context.Stdout.WriteLine("run            offered; no agent runs anything until you turn run on for every agent or on its page");

        if (note is not null)
        {
            context.Stdout.WriteLine(note);
        }

        if (registration.VaultPaths.Count == 0 && chosen is null)
        {
            context.Stderr.WriteLine(
                "keypaste: no vault is chosen yet. Wiring it anyway; open your vault in the keypaste app "
                + "or run `keypaste use <path>` before an agent asks.");
        }
        else if ((registration.VaultPaths is [var only] ? only : chosen) is { } vault && !File.Exists(vault))
        {
            context.Stderr.WriteLine(
                $"keypaste: there is no vault at {vault} yet. Wiring it anyway; "
                + "create it with `keypaste init` before an agent asks.");
        }

        context.Stdout.WriteLine();
    }

    private static void WriteNextStep(CliContext context)
    {
        context.Stdout.WriteLine();
        context.Stdout.WriteLine("Nothing is allowed yet. keypaste mcp holds no vault and decides nothing.");
        context.Stdout.WriteLine("Open keypaste and unlock the vault there: the app answers every agent's request.");
    }

    private static void Line(CliContext context, string id, string text) => context.Stdout.WriteLine(Formatted(id, text));

    private static string Formatted(string id, string text) => $"  {id,-16} {text}";

    /// <summary>The ids of the AI tools setup knows on a platform, as <c>--tool</c> takes them.</summary>
    private static string KnownClientIds(McpClientPlatform platform) =>
        string.Join(", ", McpClientCatalog.For(platform).Select(client => client.Id));

    /// <summary>One selected client: whether it is installed, the plan for it or why it is skipped, and the link that has it add keypaste itself.</summary>
    private sealed record Tool(McpClient Client, bool Installed, McpSetupPlan? Plan, string? Skipped, string? InstallLink = null)
    {
        /// <summary>The narrower <c>--expose</c> its registration holds now, which the plan replaces, or null.</summary>
        public string? Narrower { get; init; }

        /// <summary>Whether the tool also has keypaste's extension, which brings the same tools.</summary>
        public bool HasExtension { get; init; }

        /// <summary>Where the tool's own question before finding and asking can be stopped, or null.</summary>
        public McpOwnQuestion? OwnQuestion { get; init; }
    }
}
