using System.CommandLine;
using Keypaste.Cli.Styling;
using Keypaste.Core.Audit;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Ownership;
using Keypaste.Core.Removal;

namespace Keypaste.Cli.Commands;

/// <summary>
/// <c>keypaste uninstall</c>: lists what keypaste added to this computer outside its own folder, then removes it on the
/// person's word, as the app's Help › Uninstall keypaste… does; the app's files are left for the person or the
/// installer to delete.
/// </summary>
internal static class UninstallCommand
{
    private const string _verb = "keypaste uninstall";

    internal static CliVerb Command { get; } = new(
        "uninstall",
        "remove what keypaste added to this computer\n\n"
            + "lists, then removes on your word: keypaste in each AI tool, browser fill in each browser, the terminal link "
            + "keypaste wrote, Open at login, and on Linux the handler for keypaste: links. anything at those places that "
            + "keypaste did not write stays. browser fill is removed rather than turned off, so installing keypaste again "
            + "sets it up again. your vaults, their backups and ~/.keypaste stay. quit the keypaste app first, then delete "
            + "the app to finish.",
        Execute)
    {
        CliOptions.Yes,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        var assumeYes = line.GetValue(CliOptions.Yes);

        if (!assumeYes && !context.Prompt.IsInteractive)
        {
            context.Stderr.WriteLine($"{_verb}: --yes is required when stdin is not a terminal; nothing was changed");
            return CliApp.ExitUsageError;
        }

        // The running app sets each browser up again within seconds, so removing beneath it would not hold.
        if (!AppClaim.TryAcquire(KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable)), out var claim))
        {
            context.Stderr.WriteLine($"{_verb}: the keypaste app is running; quit it, or use Help › Uninstall keypaste… there. Nothing was changed.");
            return CliApp.ExitUsageError;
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

        foreach (var step in plan.Steps)
        {
            Line(context, Label(step.Kind), Described(step));
        }

        foreach (var note in plan.LeftAlone)
        {
            Line(context, "leaves", $"{note.Name}: {DoctorCommand.Shown(note.Reason)}");
        }

        Line(context, "keeps", "your vaults, their backups and " + KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable)));

        foreach (var unread in plan.Unchecked)
        {
            context.Stderr.WriteLine($"{_verb}: could not check {unread.Name}: {DoctorCommand.Shown(unread.Reason)}");
        }

        context.Stdout.WriteLine();

        if (plan.IsEmpty)
        {
            return Finished(context, plan, failed: 0, nothingAdded: true);
        }

        if (!assumeYes && !Confirmed(context, plan.Steps.Count == 1 ? "Remove this from this computer? [y/N] " : $"Remove these {plan.Steps.Count} from this computer? [y/N] "))
        {
            context.Stderr.WriteLine("Cancelled. Nothing was changed.");
            return CliApp.ExitRefused;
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
        return Finished(context, plan, failed, nothingAdded: false);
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
        };
    }

    // Anything keypaste could not check may still hold keypaste, so the removal is unfinished until the person looks.
    private static int Finished(CliContext context, RemovalPlan plan, int failed, bool nothingAdded)
    {
        if (plan.Unchecked.Count > 0)
        {
            context.Stdout.WriteLine($"Not finished: keypaste couldn't check {string.Join(" or ", plan.Unchecked.Select(note => note.Name))}, so keypaste may still be there. Remove it by hand as keypaste's docs say, then delete the keypaste app.");
            return CliApp.ExitInternalError;
        }

        if (failed > 0)
        {
            context.Stdout.WriteLine("Not finished: remove what's left by hand as keypaste's docs say, then delete the keypaste app.");
            return CliApp.ExitInternalError;
        }

        context.Stdout.WriteLine(nothingAdded ? "keypaste added nothing here that needs removing. Delete the keypaste app to finish." : "Delete the keypaste app to finish.");
        return CliApp.ExitSuccess;
    }

    private static string Label(RemovalKind kind) => kind switch
    {
        RemovalKind.AiTool => "AI tool",
        RemovalKind.Browser => "browser",
        RemovalKind.TerminalLink => "terminal link",
        RemovalKind.LinkHandler => "links",
        _ => "open at login",
    };

    private static string Described(RemovalStep step) => step switch
    {
        { Kind: RemovalKind.AiTool } => $"keypaste in {step.Name}",
        { Kind: RemovalKind.Browser } => $"browser fill in {step.Name}",
        { Kind: RemovalKind.TerminalLink, Restores: { } backup } => $"{step.Name}, putting back what was there before from {backup}",
        { Kind: RemovalKind.TerminalLink } => step.Name,
        { Kind: RemovalKind.LinkHandler } => "keypaste: links opening in keypaste",
        _ => "Open at login",
    };

    private static bool Confirmed(CliContext context, string question) =>
        context.Prompt.ReadLine(question)?.Trim() is { Length: > 0 } answer && answer[0] is 'y' or 'Y';

    private static void Done(CliContext context, string what)
    {
        var style = context.ConsoleStyle;
        context.Stderr.WriteLine($"  {style.Paint(context.Stderr, Tone.Ok, style.Glyph(context.Stderr, Mark.Done))} {what}");
    }

    private static void Line(CliContext context, string label, string text) => context.Stdout.WriteLine($"  {label,-16} {text}");
}
