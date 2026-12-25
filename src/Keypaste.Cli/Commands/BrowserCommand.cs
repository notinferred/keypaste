using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Keypaste.Cli.Output;
using Keypaste.Cli.Styling;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// <c>keypaste browser [on|off]</c>: lists who each browser starts for keypaste's extension and whether the extension is in
/// that browser, and turns this <c>keypaste</c> on or off as that host.
/// </summary>
internal static class BrowserCommand
{
    private const string _verb = "keypaste browser";

    private static readonly Argument<string[]> _browsers = Syntax.Operands("browser", $"{Names}, one or more", minimum: 1);
    private static readonly Argument<string[]> _turnedOn = Syntax.Operands("browser", $"{Names}, one or more; none with --found");
    private static readonly Option<bool> _replace = Syntax.Flag("--replace", "replace another program's manifest, which keypaste cannot put back");
    private static readonly Option<bool> _found = Syntax.Flag("--found", "set up every browser keypaste's extension is installed in, as the running app does every 30 seconds");

    internal static CliVerb Command { get; } = new(
        "browser",
        "turn keypaste on or off as each browser's extension host\n\n"
            + "lists Chrome, Chromium, Edge, Brave, Firefox and LibreWolf: which program each starts for keypaste's extension, and "
            + "whether the extension is installed in it. on writes a manifest naming this keypaste where the browser "
            + "reads it, and replaces another program's only with --replace; off removes keypaste's own, leaves another program's, "
            + "and keeps the browser off, so the app never sets it up on its own. LibreWolf reads Firefox's, and on Windows and "
            + "macOS Brave reads Chrome's, so each pair turns on and off together.",
        List)
    {
        new CliVerb("on", "start this keypaste for keypaste's extension in these browsers", On) { _turnedOn, _replace, _found },
        new CliVerb("off", "remove keypaste's manifest from these browsers and keep them off", (line, context) => Change(line, context, "off", replace: false)) { _browsers },
        CliOptions.Json,
    };

    private static string Names => string.Join(", ", HostPlaces.Browsers.Select(Key));

    private static int List(ParseResult line, CliContext context)
    {
        if (!TryHosts(context, _verb, out var hosts))
        {
            return ExitCode.InternalError;
        }

        var statuses = hosts.Read();

        if (line.GetValue(CliOptions.Json))
        {
            CliJson.WriteArray(context.Stdout, statuses, WriteJson);
            return ExitCode.Success;
        }

        Table(
            context.Stdout,
            context.ConsoleStyle,
            ["BROWSER", "EXTENSION", "ANSWERED BY"],
            [.. statuses.Select(status => new[] { status.Browser.ToString(), Extension(status.Extension), Answer(status) })]);

        var places = Places(context);

        foreach (var status in statuses.Where(status => status.SharesWith.Count > 0 && places.Slot(status.Browser) == status.Browser))
        {
            context.Stderr.WriteLine($"{_verb}: {Reads(status.SharesWith)} {status.Browser}'s manifest, so they turn on and off together");
        }

        return ExitCode.Success;
    }

    private static void Table(TextWriter writer, IConsoleStyle style, string[] headings, List<string[]> rows)
    {
        var widths = headings[..^1]
            .Select((heading, column) => Math.Max(heading.Length, rows.Count == 0 ? 0 : rows.Max(row => row[column].Length)))
            .ToArray();

        string Line(string[] cells) =>
            ("  " + string.Concat(widths.Select((width, column) => cells[column].PadRight(width) + "  ")) + cells[^1]).TrimEnd();

        writer.WriteLine(style.Paint(writer, Tone.Dim, Line(headings)));

        foreach (var row in rows)
        {
            writer.WriteLine(Line(row));
        }
    }

    private static int On(ParseResult line, CliContext context)
    {
        const string verb = $"{_verb} on";
        var named = line.GetValue(_turnedOn) ?? [];

        if (!line.GetValue(_found))
        {
            if (named.Length > 0)
            {
                return Change(line, context, "on", line.GetValue(_replace));
            }

            context.Refuse($"{verb}: name a browser ({Names}), or --found for every browser keypaste's extension is installed in");
            context.Stderr.WriteLine($"see {verb} --help");
            return ExitCode.UsageError;
        }

        if (named.Length > 0 || line.GetValue(_replace))
        {
            context.Refuse($"{verb}: --found names no browser and never replaces another program's manifest; name the browser to turn on, with --replace to replace one");
            context.Stderr.WriteLine($"see {verb} --help");
            return ExitCode.UsageError;
        }

        return TryHosts(context, verb, out var hosts) ? Found(context, hosts, verb) : ExitCode.InternalError;
    }

    private static int Found(CliContext context, BrowserHosts hosts, string verb)
    {
        // A takeover found here is still kept as keypaste's, so the running app says it too.
        var check = hosts.SetUpFound(forgetsTaken: false);
        var places = Places(context);
        var exit = ExitCode.Success;

        foreach (var change in check.SetUp)
        {
            if (change.Outcome == HostOutcome.Failed)
            {
                context.Stderr.WriteLine($"{verb}: {change.Browser}: {DoctorCommand.Shown(change.Reason ?? "it could not be set up")}");
                exit = ExitCode.InternalError;
                continue;
            }

            Done(context, change.Browser, Said(change, hosts, places, "on"));
        }

        foreach (var taken in check.TakenOver)
        {
            context.Stderr.WriteLine($"{verb}: {taken.Browser}: another program took keypaste's place: {DoctorCommand.Shown(taken.Program ?? "")}; {_verb} on {Key(taken.Browser)} --replace puts keypaste back");
        }

        var statuses = hosts.Read();

        foreach (var status in statuses.Where(status => places.Slot(status.Browser) == status.Browser && check.TakenOver.All(taken => taken.Browser != status.Browser)))
        {
            var installed = statuses.Any(other => places.Slot(other.Browser) == status.Browser && other.Extension == ExtensionState.Installed);

            if (installed && status.State == HostState.Other)
            {
                context.Stderr.WriteLine($"{verb}: {status.Browser}: another program's manifest is there ({DoctorCommand.Shown(status.Program ?? "")}); keypaste leaves it, and {_verb} on {Key(status.Browser)} --replace replaces it");
            }
            else if (installed && status.TurnedOff && status.State == HostState.NotSetUp)
            {
                context.Stderr.WriteLine($"{verb}: {status.Browser}: turned off, so keypaste leaves it; {_verb} on {Key(status.Browser)} turns it on");
            }
        }

        if (check.GaveUp is { } gaveUp)
        {
            context.Refuse($"{verb}: not every browser was checked: {DoctorCommand.Shown(gaveUp)}; try again");
            return ExitCode.InternalError;
        }

        if (check.SetUp.Count == 0 && exit == ExitCode.Success)
        {
            context.Stderr.WriteLine($"{verb}: no browser to set up; {_verb} lists each browser");
        }

        return exit;
    }

    private static int Change(ParseResult line, CliContext context, string word, bool replace)
    {
        var verb = $"{_verb} {word}";
        var named = line.GetValue(word == "on" ? _turnedOn : _browsers)!.Distinct(StringComparer.Ordinal).ToList();

        if (named.FirstOrDefault(name => Parse(name) is null) is { } unknown)
        {
            context.Refuse($"{verb}: unknown browser '{DoctorCommand.Shown(unknown)}'; name {Names}");
            context.Stderr.WriteLine($"see {verb} --help");
            return ExitCode.UsageError;
        }

        if (!TryHosts(context, verb, out var hosts))
        {
            return ExitCode.InternalError;
        }

        var exit = ExitCode.Success;

        foreach (var browser in named.Select(name => Parse(name)!.Value))
        {
            var change = word == "on" ? hosts.TurnOn(browser, replace) : hosts.TurnOff(browser);

            if (change.Outcome == HostOutcome.Failed)
            {
                context.Stderr.WriteLine($"{verb}: {browser}: {DoctorCommand.Shown(change.Reason ?? "it could not be changed")}");
                exit = ExitCode.InternalError;
                continue;
            }

            if (word == "on" && change.Outcome == HostOutcome.LeftOther)
            {
                context.Stderr.WriteLine(
                    $"{verb}: {browser}: another program's manifest is there ({DoctorCommand.Shown(change.Replaced ?? "")}); keypaste leaves it. "
                        + $"{_verb} on {Key(browser)} --replace replaces it, and keypaste can't put it back");
                exit = ExitCode.UsageError;
                continue;
            }

            Done(context, browser, Said(change, hosts, Places(context), word));
        }

        return exit;
    }

    private static string Said(HostChange change, BrowserHosts hosts, HostPlaces places, string word)
    {
        var browser = change.Browser;
        var together = places.SharingSlot(browser).Where(other => other != browser).ToList();
        var with = together.Count == 0 ? string.Empty : $"; {Reads(together)} the same manifest, so {(together.Count == 1 ? "it is" : "they are")} {word} too";

        return change switch
        {
            { Outcome: HostOutcome.On, Replaced: { } replaced } =>
                $"now starts {DoctorCommand.Shown(hosts.Program)} for keypaste's extension; it replaced {DoctorCommand.Shown(replaced)}, which {browser} started before{with}",
            { Outcome: HostOutcome.On } => $"now starts {DoctorCommand.Shown(hosts.Program)} for keypaste's extension{with}",
            { Outcome: HostOutcome.Off } => $"off; keypaste's manifest is removed{with}",
            { Outcome: HostOutcome.LeftOther } => $"another program's manifest is there ({DoctorCommand.Shown(change.Replaced ?? "")}); keypaste leaves it",
            _ => $"already {word}",
        };
    }

    /// <summary>The browsers' manifests for removing keypaste's, which never writes one, so any absolute program stands in for the one a manifest would name.</summary>
    internal static BrowserHosts ForRemoval(CliContext context) => new(
        Places(context),
        OperatingSystem.IsWindows() ? new RegistryHostKeys() : null,
        new HostProgram(context.ProcessPath is { } running && Path.IsPathFullyQualified(running) ? running : Path.Combine(AppContext.BaseDirectory, CliProgram.ExecutableName)),
        KeypasteHome.BrowserHostsPath(context.Environment.Get(KeypasteHome.EnvironmentVariable)));

    private static bool TryHosts(CliContext context, string verb, [NotNullWhen(true)] out BrowserHosts? hosts)
    {
        if (!HostProgram.TryForTheCli(context.ProcessPath, context.AppImage(), out var program, out var error))
        {
            context.Stderr.WriteLine($"{verb}: {error}");
            hosts = null;
            return false;
        }

        hosts = new BrowserHosts(
            Places(context),
            OperatingSystem.IsWindows() ? new RegistryHostKeys() : null,
            program,
            KeypasteHome.BrowserHostsPath(context.Environment.Get(KeypasteHome.EnvironmentVariable)));
        return true;
    }

    private static void Done(CliContext context, HostBrowser browser, string what)
    {
        var style = context.ConsoleStyle;
        var done = style.Paint(context.Stderr, Tone.Success, style.Glyph(context.Stderr, Mark.Done));
        context.Stderr.WriteLine($"  {done} {browser} {style.Glyph(context.Stderr, Mark.Dot)} {what}");
    }

    private static void WriteJson(Utf8JsonWriter json, HostStatus status)
    {
        json.WriteString("browser", Key(status.Browser));
        json.WriteString("state", status.State switch
        {
            HostState.Keypaste => "keypaste",
            HostState.KeypasteMissing => "keypaste-missing",
            HostState.Other => "other",
            _ => "not-set-up",
        });

        if (status.Program is { } program)
        {
            json.WriteString("program", program);
        }
        else
        {
            json.WriteNull("program");
        }

        json.WriteString("extension", status.Extension switch
        {
            ExtensionState.Installed => "installed",
            ExtensionState.NotFound => "not-found",
            _ => "browser-not-found",
        });

        json.WriteStartArray("shares_with");

        foreach (var other in status.SharesWith)
        {
            json.WriteStringValue(Key(other));
        }

        json.WriteEndArray();
        json.WriteBoolean("turned_off", status.TurnedOff);
    }

    private static string Answer(HostStatus status) => status.State switch
    {
        HostState.Keypaste => $"keypaste at {DoctorCommand.Shown(status.Program!)}",
        HostState.KeypasteMissing => $"keypaste at {DoctorCommand.Shown(status.Program!)}, which no longer exists",
        HostState.Other => $"another program: {DoctorCommand.Shown(status.Program!)}",
        _ when status.TurnedOff => "turned off",
        _ => "not set up",
    };

    private static string Extension(ExtensionState state) => state switch
    {
        ExtensionState.Installed => "installed",
        ExtensionState.NotFound => "not found",
        _ => "browser not found",
    };

    private static HostPlaces Places(CliContext context) =>
        HostPlaces.From(context.Environment.Get, McpClientMachine.CurrentPlatform, context.HostRegistryRoot);

    private static string Reads(IReadOnlyList<HostBrowser> browsers) => $"{string.Join(" and ", browsers)} {(browsers.Count == 1 ? "reads" : "read")}";

    private static HostBrowser? Parse(string name) => HostPlaces.Browsers.Where(browser => Key(browser) == name).Cast<HostBrowser?>().FirstOrDefault();

    private static string Key(HostBrowser browser) => browser.ToString().ToLowerInvariant();
}
