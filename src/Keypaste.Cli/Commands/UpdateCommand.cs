#pragma warning disable RS0030 // keypaste update: the CLI's one ask of the update feed, made only when the person runs it.
using System.CommandLine;
using Keypaste.Cli.Output;
using Keypaste.Cli.Styling;
using Keypaste.Core.Install;
using Keypaste.Core.Updates;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// <c>keypaste update</c>: the installed and latest versions, how this copy was installed, and what updates it.
/// </summary>
/// <remarks>
/// It asks dl.keypaste.com's feed once, sending only the running version, and installs nothing: whoever installed this copy
/// updates it, as <see cref="InstallRoute"/> decides for the app and this command alike (THREATS T-9).
/// </remarks>
internal static class UpdateCommand
{
    internal static CliVerb Command { get; } = new(
        "update",
        "say how to update this copy of keypaste\n\n"
            + "asks dl.keypaste.com for the latest version, sending only this one, and prints both, how this copy was "
            + "installed and the command that updates it. it installs nothing, and no other command checks for updates.",
        (line, context) => Execute(line, context))
    {
        CliOptions.Json,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        var route = context.InstallRoute();
        var ask = context.AskLatestRelease ?? LatestRelease.AskAsync;
        var offline = OnlineTerms.Offline(context);
        var latest = offline is null ? ask(context.RunningVersion, context.Internet, CancellationToken.None).GetAwaiter().GetResult() : null;

        // A version keypaste can't read is compared with nothing, so it is never called up to date.
        var installed = SemanticVersion.TryParse(context.RunningVersion, out var running) ? running.ToString() : null;
        var current = latest is not null && installed is not null && !latest.IsOfferedTo(running);
        var newer = latest is not null && installed is not null && !current;

        if (line.GetValue(CliOptions.Json))
        {
            CliJson.WriteObject(context.Stdout, json =>
            {
                json.WriteString("installed", installed);
                json.WriteString("latest", latest?.Version.ToString());
                json.WriteBoolean("update_available", newer);
                json.WriteString("installed_by", EditJson.Snake(route.By.ToString()));
                json.WriteString("update_command", route.UpdateCommand);
            });
        }
        else
        {
            var writer = context.Stdout;
            var style = context.ConsoleStyle;

            writer.WriteLine($"keypaste {installed ?? "version unknown"}");
            StatusCommand.Row(writer, style, "latest", [[latest?.Version.ToString() ?? "unknown"]]);
            StatusCommand.Row(writer, style, "installed", [[Installed(route.By)]]);
            writer.WriteLine($"{style.Paint(writer, Tone.Accent, style.Glyph(writer, Mark.Prompt))} {NextStep(route, current)}");
        }

        if (offline is not null)
        {
            context.Refuse($"keypaste update: {offline}");
            return OnlineTerms.ExitOf(offline);
        }

        if (latest is null)
        {
            context.Refuse("keypaste update: dl.keypaste.com did not answer; check your connection and try again");
            return ExitCode.InternalError;
        }

        return ExitCode.Success;
    }

    private static string Installed(InstalledBy by) => by switch
    {
        InstalledBy.App => "inside the keypaste app",
        InstalledBy.DiskImage => "from the disk image",
        InstalledBy.OtherVolume => "from another disk",
        InstalledBy.Archive => "from an archive",
        InstalledBy.Homebrew => "by Homebrew",
        InstalledBy.Scoop => "by Scoop",
        InstalledBy.Apt => "by apt",
        InstalledBy.Dnf => "by dnf",
        _ => "from a source build or a copy keypaste can't tell",
    };

    private static string NextStep(InstallRoute route, bool current)
    {
        if (current)
        {
            return route.UpdateCommand is { } later ? $"this copy is up to date; `{later}` updates it when a new version is out" : "this copy is up to date";
        }

        return route switch
        {
            { UpdateCommand: { } command } => $"run `{command}` to update",
            { By: InstalledBy.App, SelfUpdate: { } app } when Updater.NeedsAdministrator(app) =>
                $"this account can't change the keypaste app where it's installed, so updating needs an administrator: ask one to update keypaste, or download it from {InstallRoute.DownloadPage} and drag it to Applications with an administrator's name and password",
            { By: InstalledBy.App } => "update the keypaste app in Settings › About; it updates this command too",
            { By: InstalledBy.DiskImage or InstalledBy.OtherVolume } => "move keypaste to Applications and open it there; it then updates itself",
            _ => $"download the new version from {InstallRoute.DownloadPage} and replace this copy",
        };
    }
}
