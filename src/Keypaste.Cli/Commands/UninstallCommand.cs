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
/// <c>keypaste uninstall</c>: lists what keypaste added to this computer, then removes it on the person's word with keypaste itself
/// and its folder, as the app's Help › Uninstall keypaste… does; where it can't remove itself, its last line says how.
/// </summary>
/// <remarks>
/// With <c>--yes</c> it removes only what keypaste added outside its folder: the MSI, Scoop and Homebrew's zap run it so while they
/// remove keypaste themselves.
/// </remarks>
internal static class UninstallCommand
{
    private const string _verb = "keypaste uninstall";

    internal static CliVerb Command { get; } = new(
        "uninstall",
        "remove what keypaste added to this computer\n\n"
            + "lists, then removes on your word: keypaste in each AI tool, browser fill in each browser, the terminal link "
            + "keypaste wrote, Open at login, on Windows keypaste's Windows Hello key, on a Mac the Touch ID keys keypaste left if it quit unexpectedly, and on Linux the handler for keypaste: links and an AppImage's entry in the applications menu. anything at those places that "
            + "keypaste did not write stays. browser fill is removed rather than turned off, so installing keypaste again "
            + "sets it up again. then it removes keypaste itself and moves ~/.keypaste, with your settings, agent rules and activity log, to the Trash; where it can't, "
            + "~/.keypaste stays and the last line says how to remove keypaste. your vaults and their backups stay. quit the keypaste app first. with --yes it "
            + "asks nothing, and keypaste itself and ~/.keypaste stay.",
        Execute)
    {
        CliOptions.Yes,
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
        if (!AppClaim.TryAcquire(KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable)), out var claim))
        {
            context.Refuse($"{_verb}: the keypaste app is running; quit it, or use Help › Uninstall keypaste… there. Nothing was changed.");
            return ExitCode.UsageError;
        }

        using (claim)
        {
            return Remove(context, assumeYes);
        }
    }

    private static int Remove(CliContext context, bool assumeYes)
    {
        var removal = Removal(context);
        var plan = removal.Plan();
        var route = context.InstallRoute();
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        var app = assumeYes ? null : context.AppRemoval(route);
        var contents = app is null ? null : HomeContents.Read(home);

        foreach (var step in plan.Steps)
        {
            Line(context, Label(step.Kind), Described(step));
        }

        foreach (var note in plan.LeftAlone)
        {
            Line(context, "leaves", $"{note.Name}: {DoctorCommand.Shown(note.Reason)}");
        }

        if (contents is null)
        {
            Line(context, "keeps", "your vaults, their backups and " + home);
        }
        else
        {
            Whole(context, contents);
        }

        foreach (var original in assumeYes ? [] : plan.Originals)
        {
            Line(context, "leaves", $"{DoctorCommand.Shown(original.Path)}: {original.Tool}'s settings, copied before keypaste's first change");
        }

        if (app is { ForEveryone: true })
        {
            context.Stdout.WriteLine();
            context.Stdout.WriteLine("This removes keypaste for everyone who uses this computer.");
        }

        foreach (var unread in plan.Unchecked)
        {
            context.Stderr.WriteLine($"{_verb}: could not check {unread.Name}: {DoctorCommand.Shown(unread.Reason)}");
        }

        context.Stdout.WriteLine();

        if (plan.IsEmpty && app is null)
        {
            return Finished(context, route, plan, failed: 0, nothingAdded: true);
        }

        var count = plan.Steps.Count + (contents is null ? 0 : contents.StaysBecause is null ? 2 : 1);

        if (!assumeYes && !Confirmed(context, count == 1 ? "Remove this from this computer? [y/N] " : $"Remove these {count} from this computer? [y/N] "))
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

            context.Stderr.WriteLine($"{_verb}: {Described(result.Step)}: {DoctorCommand.Shown(result.Reason!)}; remove it by hand as keypaste's docs say, or run {_verb} again");
            failed++;
        }

        context.Stdout.WriteLine();
        return app is null || failed > 0 || plan.Unchecked.Count > 0
            ? Finished(context, route, plan, failed, nothingAdded: false)
            : RemoveItself(context, route, app, home);
    }

    private static void Whole(CliContext context, HomeContents contents)
    {
        if (contents.StaysBecause is { } why)
        {
            Line(context, "leaves", $"{contents.Home}, with your settings, agent rules and activity log: {why}");
        }
        else
        {
            Line(context, "folder", $"your settings, agent rules and activity log, in {contents.Home}");
        }

        Line(context, "app", "keypaste itself");

        foreach (var other in contents.Others)
        {
            Line(context, "leaves", $"{DoctorCommand.Shown(Path.Combine(contents.Home, other))}: keypaste didn't put it there");
        }

        Line(context, "keeps", "your vaults and their backups");
    }

    // On Windows a running program's file can't be removed, so there the removal waits for this command to end.
    private static int RemoveItself(CliContext context, InstallRoute route, AppRemoval app, string home)
    {
        UninstalledMark.Leave(home, context.Clock.GetUtcNow());
        AccountCommand.SignOutToUninstall(context);

        if (app.WaitsForTheProgram)
        {
            app.Start(Environment.ProcessId, HomeContents.Read(home), context.Clock.GetUtcNow());
            context.Stdout.WriteLine("keypaste removes itself as soon as this command ends.");
            return ExitCode.Success;
        }

        var helper = app.Helper(processId: 0, HomeContents.Read(home), context.Clock.GetUtcNow());

        // No time limit: the person may still be typing the administrator's password, and a package manager stopped halfway is left broken.
        switch (context.ProcessRunner.Run(helper.FileName, helper.Arguments, null, new UTF8Encoding(false), Timeout.InfiniteTimeSpan).ExitCode)
        {
            case 0:
                context.Stdout.WriteLine("keypaste is removed from this computer.");
                return ExitCode.Success;
            case AppRemoval.HomeStayed:
                context.Stdout.WriteLine($"Not finished: keypaste is removed, but {home} could not be moved to the Trash. Delete it by hand; a vault you keep there is yours to move first.");
                return ExitCode.InternalError;
            default:
                context.Stdout.WriteLine($"Not finished: keypaste could not remove itself, so {home} stays too. {char.ToUpperInvariant(LastStep(route)[0])}{LastStep(route)[1..]}.");
                return ExitCode.InternalError;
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

        return new ComputerRemoval(McpClientMachine.From(context.Environment.Get, McpClientMachine.CurrentPlatform), context.ProcessRunner)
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
