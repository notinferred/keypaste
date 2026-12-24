using System.CommandLine;
using System.Text;
using Keypaste.Cli.Styling;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Ownership;
using Keypaste.Core.Removal;

namespace Keypaste.Cli.Commands;

/// <summary>
/// <c>keypaste uninstall</c>: shows the rows of the app's Help › Uninstall keypaste…, then removes keypaste on the person's word with what it
/// added and its folder, but for the parts they keep; where it can't remove itself, its last line says how.
/// </summary>
/// <remarks>
/// With <c>--yes</c> it lists each thing keypaste added outside its folder and removes only those: the MSI, Scoop and Homebrew's zap run it
/// so while they remove keypaste themselves.
/// </remarks>
internal static class UninstallCommand
{
    private const string _verb = "keypaste uninstall";

    // The longest row whose end the others' ends line up with.
    private const int _rowWidth = 40;

    private static readonly Option<bool> _keepSettings = new("--keep-settings") { Description = "keep your settings and agent rules in ~/.keypaste" };
    private static readonly Option<bool> _keepLog = new("--keep-log") { Description = "keep the activity log in ~/.keypaste" };

    internal static CliVerb Command { get; } = new(
        "uninstall",
        "remove what keypaste added to this computer\n\n"
            + "lists, then removes on your word: keypaste in each AI tool, browser fill in each browser, the terminal link "
            + "keypaste wrote, Open at login, on Windows keypaste's Windows Hello key, on a Mac the Touch ID keys keypaste left if it quit unexpectedly, and on Linux the handler for keypaste: links and an AppImage's entry in the applications menu. anything at those places that "
            + "keypaste did not write stays. browser fill is removed rather than turned off, so installing keypaste again "
            + "sets it up again. then it removes keypaste itself and moves ~/.keypaste, with your settings, agent rules and activity log, to the Trash; where it can't, "
            + "~/.keypaste stays and the last line says how to remove keypaste. --keep-settings and --keep-log leave that part in ~/.keypaste, where it works again if you install keypaste later. "
            + "your vaults and their backups stay. quit the keypaste app first. with --yes it "
            + "asks nothing, and keypaste itself and ~/.keypaste stay. an AI tool keypaste can't be taken out of holds nothing back: "
            + "it is named last, with its settings file and what to delete there.\n\n"
            + $"exits {ExitCode.Success} when nothing is left, {ExitCode.ToolsLeft} when only such AI tools are, and {ExitCode.InternalError} when anything else is.",
        Execute)
    {
        CliOptions.Yes,
        _keepSettings,
        _keepLog,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        var assumeYes = line.GetValue(CliOptions.Yes);

        if (!assumeYes && !context.Prompt.IsInteractive)
        {
            context.Refuse($"{_verb}: --yes is required when stdin is not a terminal; nothing was changed");
            return ExitCode.UsageError;
        }

        // The running app sets each browser up again within seconds, so removing beneath it would not hold.
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));

        if (!AppClaim.TryAcquire(home, out var claim))
        {
            context.Refuse($"{_verb}: the keypaste app is running; quit it, or use Help › Uninstall keypaste… there. Nothing was changed.");
            return ExitCode.UsageError;
        }

        using (claim)
        {
            if (!claim.HoldsHome)
            {
                context.Refuse($"{_verb}: can't tell whether the keypaste app is running, since {DoctorCommand.Shown(Path.Combine(home, VaultClaim.DirectoryName))} can't be written. Give yourself write access to it, then run this again. Nothing was changed.");
                return ExitCode.InternalError;
            }

            return Remove(context, assumeYes, new Kept(line.GetValue(_keepSettings), line.GetValue(_keepLog)));
        }
    }

    /// <summary>The parts of keypaste's folder the person keeps.</summary>
    private sealed record Kept(bool Settings, bool Log);

    private static int Remove(CliContext context, bool assumeYes, Kept kept)
    {
        var removal = Removal(context);
        var plan = removal.Plan();
        var route = context.InstallRoute();
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        var app = assumeYes ? null : context.AppRemoval(route);

        if (assumeYes)
        {
            Each(context, plan, home);
        }
        else
        {
            Rows(context, plan, route, app, HomeContents.Read(home), kept);
        }

        List<ToolLeft> toolsLeft = [.. plan.ToolsLeft];

        foreach (var unread in plan.Unchecked)
        {
            context.Stderr.WriteLine($"{_verb}: could not check {unread.Name}: {DoctorCommand.Shown(unread.Reason)}");
        }

        context.Stdout.WriteLine();

        if (plan.IsEmpty && app is null)
        {
            return Finished(context, route, plan, failed: 0, nothingAdded: true);
        }

        if (!assumeYes && !Confirmed(context, "Remove keypaste from this computer? [y/N] "))
        {
            context.Refuse("Cancelled. Nothing was changed.");
            return ExitCode.Refused;
        }

        var failed = 0;

        foreach (var result in removal.Remove(plan))
        {
            if (result.Removed)
            {
                Done(context, result.Restored ? $"removed {result.Step.Name} and put back what was there before, from {result.Step.Restores}" : $"removed {Described(result.Step)}");
                continue;
            }

            if (result.ToolLeft is { } tool)
            {
                toolsLeft.Add(tool);
                continue;
            }

            context.Stderr.WriteLine($"{_verb}: {Described(result.Step)}: {DoctorCommand.Shown(result.Reason!)}; remove it by hand as keypaste's docs say, or run {_verb} again");
            failed++;
        }

        context.Stdout.WriteLine();

        if (!assumeYes && app is null && failed == 0 && plan.Unchecked.Count == 0)
        {
            AccountCommand.SignOutToUninstall(context, AccountCommand.SignedIn(context));
        }

        var code = app is null || failed > 0 || plan.Unchecked.Count > 0
            ? Finished(context, route, plan, failed, nothingAdded: false)
            : RemoveItself(context, route, app, home, kept);

        foreach (var tool in toolsLeft)
        {
            ByHand(context, tool);
        }

        return code == ExitCode.Success && toolsLeft.Count > 0 ? ExitCode.ToolsLeft : code;
    }

    private static void ByHand(CliContext context, ToolLeft tool)
    {
        // Why a file didn't read names it already.
        var file = tool switch
        {
            { Path: null } => "its settings file",
            { Holds: false } => "that file",
            { Path: var path } => DoctorCommand.Shown(path),
        };
        var reason = DoctorCommand.Shown(tool.Reason).TrimEnd('.');
        context.Stderr.WriteLine(tool.Holds
            ? $"{_verb}: {tool.Tool} still holds keypaste: {reason}. Delete {tool.Entry} in {file}."
            : $"{_verb}: could not check {tool.Tool}: {reason}. If keypaste is there, delete {tool.Entry} in {file}.");
    }

    private static string Becomes(ToolLeft tool) => tool.Holds ? "still connected" : "couldn't be checked";

    // Everything keypaste added, a line each, for the installer whose log this is.
    private static void Each(CliContext context, RemovalPlan plan, string home)
    {
        foreach (var step in plan.Steps)
        {
            Line(context, Label(step.Kind), Described(step));
        }

        foreach (var tool in plan.ToolsLeft)
        {
            Line(context, Label(RemovalKind.AiTool), $"{tool.Tool}: {Becomes(tool)}");
        }

        foreach (var note in plan.LeftAlone)
        {
            Line(context, "leaves", $"{note.Name}: {DoctorCommand.Shown(note.Reason)}");
        }

        Line(context, "keeps", "your vaults, their backups and " + home);
    }

    // The app's rows, then a line for each thing that applies on this computer alone.
    private static void Rows(CliContext context, RemovalPlan plan, InstallRoute route, AppRemoval? app, HomeContents contents, Kept kept)
    {
        var (goes, trash) = (app is not null && contents.StaysBecause is null, OperatingSystem.IsWindows() ? "moved to the Recycle Bin" : "moved to the Trash");
        List<(string Row, string Value)> rows = app is null
            ? [("the app", $"you {LastStep(route)}")]
            : [(app.RemovesTheCommand || plan.Own.Any(step => step.Kind == RemovalKind.TerminalLink) ? "the app and its command" : "the app", "removed")];

        if (app is null && plan.Own.Count > 0)
        {
            rows.Add((Listed([.. plan.Own.Select(Described)]), "removed"));
        }

        if (plan.Connected.Count > 0)
        {
            rows.Add((Listed(plan.Connected), "disconnected"));
        }

        rows.AddRange(plan.ToolsLeft.Select(tool => (tool.Tool, Becomes(tool))));

        if (contents.HasSettings)
        {
            rows.Add(("settings and agent rules", goes && !kept.Settings ? trash : "stays"));
        }

        if (contents.HasLog)
        {
            rows.Add(("activity log", goes && !kept.Log ? trash : "stays"));
        }

        // A long row's end stands after it, so one never pushes every other row's across the terminal.
        var width = rows.Select(row => row.Row.Length).Where(length => length <= _rowWidth).DefaultIfEmpty(_rowWidth).Max();

        foreach (var (row, value) in rows)
        {
            context.Stdout.WriteLine($"  {row.PadRight(width)}  {value}");
        }

        context.Stdout.WriteLine();
        context.Stdout.WriteLine("Your vaults and their backups stay where they are.");

        if (app is { AsksForAdministrator: true })
        {
            context.Stdout.WriteLine("Your computer asks for an administrator's password.");
        }

        if (app is { ForEveryone: true })
        {
            context.Stdout.WriteLine("This removes keypaste for everyone who uses this computer.");
        }

        if (app is not null && contents.StaysBecause is { } why)
        {
            context.Stdout.WriteLine($"{contents.Home} stays: {why}.");
        }

        foreach (var other in app is null ? [] : contents.Others)
        {
            context.Stdout.WriteLine($"{DoctorCommand.Shown(Path.Combine(contents.Home, other))} stays: keypaste didn't put it there.");
        }

        foreach (var original in plan.Originals)
        {
            context.Stdout.WriteLine($"{DoctorCommand.Shown(original.Path)} stays: {original.Tool}'s settings, copied before keypaste's first change.");
        }

        foreach (var note in plan.LeftAlone)
        {
            context.Stdout.WriteLine($"{note.Name} stays: {DoctorCommand.Shown(note.Reason)}.");
        }
    }

    private static string Listed(IReadOnlyList<string> names) => names.Count == 1 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";

    // On Windows a running program's file can't be removed, so there the removal waits for this command to end.
    private static int RemoveItself(CliContext context, InstallRoute route, AppRemoval app, string home, Kept kept)
    {
        var stays = $"{char.ToUpperInvariant(LastStep(route)[0])}{LastStep(route)[1..]}.";
        UninstalledMark.Leave(home, context.Clock.GetUtcNow());

        if (!UninstalledMark.IsLeft(home))
        {
            // Without it the removal would take keypaste for opened again and stop.
            context.Stdout.WriteLine($"Not finished: keypaste could not write in {home}, so keypaste stays. {stays}");
            return ExitCode.InternalError;
        }

        var signedIn = AccountCommand.SignedIn(context);
        var taken = HomeContents.Read(home).Keeping(kept.Settings, kept.Log);
        int? ended;

        if (app.WaitsForTheProgram)
        {
            ended = Started(() => app.Start(Environment.ProcessId, taken, context.Clock.GetUtcNow())) ? 0 : null;
        }
        else
        {
            var helper = app.Helper(processId: 0, taken, context.Clock.GetUtcNow());

            // No time limit: the person may still be typing the administrator's password, and a package manager stopped halfway is left broken.
            var run = context.ProcessRunner.Run(helper.FileName, helper.Arguments, null, new UTF8Encoding(false), Timeout.InfiniteTimeSpan);
            ended = run.ToolFound ? run.ExitCode : null;
        }

        if (ended is 0 or AppRemoval.HomeStayed)
        {
            // Only now, so a removal that was cancelled or could not start leaves the person signed in.
            AccountCommand.SignOutToUninstall(context, signedIn);
        }

        switch (ended)
        {
            case null:
                UninstalledMark.Clear(home);
                context.Stdout.WriteLine($"Not finished: the system could not start the removal, so keypaste and {home} stay. {stays}");
                return ExitCode.InternalError;
            case 0:
                context.Stdout.WriteLine(app.WaitsForTheProgram ? "keypaste removes itself as soon as this command ends." : "keypaste is removed from this computer.");
                return ExitCode.Success;
            case AppRemoval.HomeStayed:
                context.Stdout.WriteLine("Not finished: keypaste is removed, but these are still there. Delete them by hand:");

                foreach (var left in taken.TakenNow)
                {
                    context.Stdout.WriteLine($"  {DoctorCommand.Shown(left)}");
                }

                return ExitCode.InternalError;
            case AppRemoval.OpenedAgain:
                context.Stdout.WriteLine($"Not finished: keypaste was opened again meanwhile, so {home} stays. If keypaste is still here, {LastStep(route)}.");
                return ExitCode.InternalError;
            default:
                context.Stdout.WriteLine($"Not finished: keypaste could not remove itself, so {home} stays too. {stays}");
                return ExitCode.InternalError;
        }
    }

    private static bool Started(Action start)
    {
        try
        {
            start();
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static ComputerRemoval Removal(CliContext context)
    {
        BrowserHosts? browsers = null;
        string? unreadable = null;

        try
        {
            browsers = BrowserCommand.ForRemoval(context);
        }
        catch (ArgumentException ex)
        {
            unreadable = ex.Message;
        }

        return new ComputerRemoval(McpClientMachine.From(context.Environment.Get, McpClientMachine.CurrentPlatform).ForARemoval(), context.ProcessRunner)
        {
            Browsers = browsers,
            BrowsersUnreadable = unreadable,
            TerminalLink = context.TerminalLink(),
            Login = context.LoginItem(),
            LinkHandler = context.LinkHandler(),
            MenuEntry = context.MenuEntry(),
            WindowsHelloKey = context.WindowsHelloKey(),
            TouchIdKeys = context.TouchIdKeys(),
        };
    }

    // Anything keypaste could not check may still hold keypaste, so the removal is unfinished until the person looks.
    private static int Finished(CliContext context, InstallRoute route, RemovalPlan plan, int failed, bool nothingAdded)
    {
        var last = LastStep(route);

        if (plan.Unchecked.Count > 0)
        {
            context.Stdout.WriteLine($"Not finished: keypaste couldn't check {string.Join(" or ", plan.Unchecked.Select(note => note.Name))}, so keypaste may still be there. Remove it by hand as keypaste's docs say, then {last}.");
            return ExitCode.InternalError;
        }

        if (failed > 0)
        {
            context.Stdout.WriteLine($"Not finished: remove what's left by hand as keypaste's docs say, then {last}.");
            return ExitCode.InternalError;
        }

        // Until the person opens keypaste again, no request starts it while the way it was installed removes its files.
        UninstalledMark.Leave(KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable)), context.Clock.GetUtcNow());

        var finish = $"{char.ToUpperInvariant(last[0])}{last[1..]} to finish.";
        context.Stdout.WriteLine(nothingAdded ? $"keypaste added nothing here that needs removing. {finish}" : finish);
        return ExitCode.Success;
    }

    internal static string LastStep(InstallRoute route) => route.LastRemovalStep switch
    {
        LastRemovalStep.RunRemoveCommand => $"run `{route.RemoveCommand}`",
        LastRemovalStep.WindowsSettingsApps => "remove keypaste in Settings › Apps",
        LastRemovalStep.MacTrash => "drag keypaste from Applications to the Trash",
        LastRemovalStep.DeleteAppImage => "delete the keypaste AppImage",
        LastRemovalStep.DeleteArchiveFiles => "delete the files you unpacked from keypaste's archive",
        _ => "delete the keypaste app",
    };

    private static string Label(RemovalKind kind) => kind switch
    {
        RemovalKind.AiTool => "AI tool",
        RemovalKind.Browser => "browser",
        RemovalKind.TerminalLink => "terminal link",
        RemovalKind.LinkHandler => "links",
        RemovalKind.MenuEntry => "menu",
        RemovalKind.WindowsHelloKey => "windows hello",
        RemovalKind.TouchIdKeys => "touch id",
        _ => "open at login",
    };

    private static string Described(RemovalStep step) => step switch
    {
        { Kind: RemovalKind.AiTool } => $"keypaste in {step.Name}",
        { Kind: RemovalKind.Browser } => $"browser fill in {step.Name}",
        { Kind: RemovalKind.TerminalLink, Restores: { } backup } => $"{step.Name}, putting back what was there before from {backup}",
        { Kind: RemovalKind.TerminalLink } => step.Name,
        { Kind: RemovalKind.LinkHandler } => "keypaste: links opening in keypaste",
        { Kind: RemovalKind.MenuEntry } => "keypaste in the applications menu",
        { Kind: RemovalKind.WindowsHelloKey } => "keypaste's Windows Hello key",
        { Kind: RemovalKind.TouchIdKeys } => "keypaste's Touch ID keys",
        _ => "Open at login",
    };

    private static bool Confirmed(CliContext context, string question) =>
        context.Prompt.ReadLine(question)?.Trim() is { Length: > 0 } answer && answer[0] is 'y' or 'Y';

    private static void Done(CliContext context, string what)
    {
        var style = context.ConsoleStyle;
        context.Stderr.WriteLine($"  {style.Paint(context.Stderr, Tone.Success, style.Glyph(context.Stderr, Mark.Done))} {what}");
    }

    private static void Line(CliContext context, string label, string text) => context.Stdout.WriteLine($"  {label,-16} {text}");
}
