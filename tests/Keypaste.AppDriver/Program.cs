using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Keypaste.Access;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Recent;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Messages.Ipc;
using Keypaste.Model;
using ToolQuestion = Keypaste.Core.Approval.ToolQuestion;

namespace Keypaste.AppDriver;

/// <summary>Performs one desktop act on one vault through the screen a person uses, and exits.</summary>
/// <remarks>
/// <para>
/// The app half of the cross-process gates. This presses the same commands the views bind to, on the same
/// view models, so a refusal a screen makes before core is reached is the app's refusal too. It never calls
/// core for the act under test.
/// </para>
/// <para>
/// A command that is disabled is a refusal, not a silent no-op, so a greyed-out button cannot pass
/// for a save. Output is the screen's own sentence and never a value. Secrets arrive in the
/// environment. Exit 0 did it, 1 the screen refused, 2 usage, 3 the
/// driver could not arrange the act.
/// </para>
/// <para>
/// <c>hold</c> does not exit: it composes the app's <see cref="AppAuthority"/> as
/// launch does, unlocks, prints the session it holds, and then locks or unlocks again on each line
/// read from standard input until it closes, which it answers as the app answers quitting. Each of
/// those prints a <c>status</c> line as the authority reports it.
/// <c>Keypaste.Processes.Tests</c> drives it. With <c>--locked</c> it starts at the
/// unlock screen, as a launch does, and waits for <c>unlock</c>, so
/// <c>SessionLifecycleTests</c> can relaunch after a crash. With <c>--held-prompt</c> a request
/// that needs a person is put in front of one who never answers, printing <c>asking</c> and then
/// <c>withdrawn</c>, so <c>LockBoundaryTests</c> can lock the app with a real request
/// waiting at its session. With <c>--approving-prompt</c> a person approves every request,
/// printing <c>asking</c> and <c>approved</c>; and the lines <c>edit</c> and <c>delete</c>
/// act on the held vault through the entries screen, so
/// <c>CurrentStateTests</c> can change it between two real requests. With
/// neither, a request is put to the person in the app's own prompt window, as launch does, drawn on
/// a headless display: <c>agent-card</c>, or <c>edit-prompt</c> for a terminal's change and <c>tool-question</c> for whether a tool is still the person's, prints what the window shows, <c>expired</c> after that name when a
/// terminal's or a browser's stays up saying its time ran out, and <c>withdrawn</c> when it comes down, and the lines <c>once</c>, <c>allow</c>, <c>yes</c>, <c>no</c>, <c>deny</c> and <c>close</c> click its buttons through
/// the display's hit-testing or close it, so <c>DesktopApprovalTests</c> can answer a
/// real request as a person would. <c>type</c> types <c>KEYPASTE_DRIVER_NEW_PASSWORD</c> into a card that takes a value and
/// <c>frame</c> saves the prompt on screen as a PNG, which scripts/demo/capture-demo.py records the demo with.
/// </para>
/// <para>
/// A hold prints a <c>merged</c> line for each merge of another program's save the session makes, the notice's own words
/// included. <c>merge</c> has the app's shell compare the file and merge as its folder watch does, then prints
/// <c>merge end</c>; <c>restore</c> presses Restore on Trash.
/// </para>
/// <para>
/// <c>desk</c> does not exit either: it shows the app's Agents screen and its cards on a clock the test moves, as <see cref="AgentDesk"/> says.
/// </para>
/// <para>
/// <c>launch</c> starts the app itself through <c>keypaste-app</c>'s own start, as <see cref="AppLaunch"/> says.
/// </para>
/// <para>
/// <c>crash-endpoint</c> is no act of the app's: it stands in for api.keypaste.com's crash route on loopback, as
/// <see cref="CrashEndpoint"/> says.
/// </para>
/// </remarks>
internal static class Program
{
    private const string _usage =
        "usage: globalization\n" +
        "            (prints whether this process can load ICU and how it compares text)\n" +
        "       open <vault>\n" +
        "       welcome [--keepassxc-config <ini>]\n" +
        "       create <vault> [--new-keyfile <keyfile>]\n" +
        "       edit <vault> <entry-path> <notes> <url>\n" +
        "       item-new <vault> <login|apikey|environment|card|note|identity|sshkey|server|database|wifi|blank> <title> [--username u] [--url u] [--host h] [--key NAME] [--notes n]\n" +
        "       field-rm <vault> <entry-path> <name>\n" +
        "       tag-add <vault> <entry-path> <tag> [--decline]\n" +
        "       tag-rm <vault> <entry-path> <tag> [--decline]\n" +
        "       env-add <vault> <project> <environment> <KEY>\n" +
        "       env-set <vault> <project> <environment> <KEY> [--decline]\n" +
        "       env-rm <vault> <project> <environment> <KEY>\n" +
        "       env-import <vault> <project> <environment> <file>\n" +
        "       projects <vault>\n" +
        "       delete <vault> <entry-path>\n" +
        "       export <vault> <destination>\n" +
        "       access <vault> [--password] [--attach <keyfile> | --new-keyfile <keyfile> | --remove-keyfile]\n" +
        "       tags-review <vault>\n" +
        "       tag-restore <vault> <entry-path> <tag>\n" +
        "       tags-dismiss <vault> <entry-path> <tag>\n" +
        "       tags-again <vault> <entry-path> <tag>\n" +
        "       hold <vault> [--locked] [--held-prompt | --approving-prompt]\n" +
        "            (then per line of standard input: lock, unlock, status, edit <entry-path> [password], delete <entry-path>,\n" +
        "             restore <title>, notice, reload, merge,\n" +
        "             and with the app's own\n" +
        "             prompt: once, allow, yes, no, deny, close, show-prompt, type (KEYPASTE_DRIVER_NEW_PASSWORD into a card that takes a value),\n" +
        "             frame <png> (the prompt as drawn); activity;\n" +
        "             tools, connect <tool>, connect-remove <agent>, confirm, connect-here <agent>;\n" +
        "             answers <agent>, answer <agent> <row>[=<answer>];\n" +
        "             pairings, unpair <name>, which list Settings › Browser's pairings and press Remove;\n" +
        "             browser-status, browser-on <browser>, browser-off <browser>, which list Settings › Browser's browsers\n" +
        "             and press Turn on or Turn off, set up under the KEYPASTE_DRIVER_BROWSER_ folders)\n" +
        "       desk <vault>\n" +
        "            (the app's Agents screen, cards, waiting list and saved notices on a clock that moves only when told; per line of standard input:\n" +
        "             clock <seconds>, card, saved, agents, waiting, open <text of a row>, type <value>, pick <the option's number>,\n" +
        "             once, deny, connect <tool>, disconnect <agent>, set <a row of the agent's Access page>=<answer>, lock, unlock; each answered by one JSON string)\n" +
        "       launch [--background | --online]\n" +
        "            (runs the app as keypaste-app does, on a headless display, until standard input closes;\n" +
        "             per line of standard input: press unlock, which presses the asleep unlock screen's Unlock;\n" +
        "             continue; unlock <vault>; unlock-card; copy <title>; lock; crash <text>;\n" +
        "             online, which prints whether the crash sender and the update schedule run; check now, which presses Check now.\n" +
        "             --online gives the app Core's own updater and the icon library, behind a proxy on this computer)\n" +
        "       crash-endpoint <folder> [--silent]\n" +
        "            (answers crash reports on loopback 204 and keeps each in <folder>, or never answers, until standard input closes)\n" +
        "KEYPASTE_HOME must be set. KEYPASTE_DRIVER_PASSWORD is the password typed (empty for none),\n" +
        "KEYPASTE_DRIVER_KEYFILE the keyfile chosen, KEYPASTE_DRIVER_NEW_PASSWORD a new password, entry password or field value.\n" +
        "KEYPASTE_DRIVER_BROWSER_PROGRAM is the keypaste the browsers start, and KEYPASTE_DRIVER_BROWSER_ followed by HOME, USERPROFILE,\n" +
        "XDG_CONFIG_HOME, APPDATA, LOCALAPPDATA and REGISTRY_ROOT the folders and the key under HKCU they are set up in.\n" +
        "KEYPASTE_DRIVER_NETWORK_LOG is a file every outbound connection, name lookup and HTTP request of this process is recorded in,\n" +
        "and KEYPASTE_DRIVER_NETWORK_PROBE a host name looked up once first, so the record is seen working.";

    private static async Task<int> Main(string[] args)
    {
        // An installed app has keypaste beside it, which this driver has not.
        if (Environment.GetEnvironmentVariable("KEYPASTE_DRIVER_KEYPASTE") is { Length: > 0 } keypaste)
        {
            Core.Ownership.KeypasteBinaries.ForThisProcess = new Core.Ownership.KeypasteBinaries([keypaste]);
        }

        NetworkWatch.StartFromEnvironment();
        IcuFallback.Apply();

        // A browser starts its host with the extension's address; neither part touches a vault or a home.
        if (args is [var caller, ..] && caller.StartsWith("chrome-extension://", StringComparison.Ordinal))
        {
            return await ShownGenerator.PressAsync().ConfigureAwait(false);
        }

        if (args is ["generator-window"])
        {
            return ShownGenerator.Run();
        }

        var home = Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable);

        if (string.IsNullOrEmpty(home))
        {
            Console.Error.WriteLine("KEYPASTE_HOME is unset, and the driver never touches a real home");
            return 2;
        }

        var driver = new Driver(home);

        try
        {
            return args switch
            {
                ["globalization"] => Driver.ReportGlobalization(),
                ["open", var vault] => await driver.OpenAsync(vault).ConfigureAwait(true),
                ["welcome"] => driver.Welcome(KeePassXcDatabases.LocalConfigPaths),
                ["welcome", "--keepassxc-config", var ini] => driver.Welcome(() => [ini]),
                ["create", var vault] => await driver.CreateAsync(vault).ConfigureAwait(true),
                ["create", var vault, "--new-keyfile", var keyfile] => await driver.CreateWithNewKeyfileAsync(vault, keyfile).ConfigureAwait(true),
                ["edit", var vault, var entry, var notes, var url] => await driver.EditAsync(vault, entry, notes, url).ConfigureAwait(true),
                ["edit", var vault, var entry, var notes, var url, "--username", var username] => await driver.EditAsync(vault, entry, notes, url, username).ConfigureAwait(true),
                ["item-new", var vault, var template, var title, .. var options] => await driver.NewItemAsync(vault, template, title, options).ConfigureAwait(true),
                ["field-rm", var vault, var entry, var name] => await driver.RemoveFieldAsync(vault, entry, name).ConfigureAwait(true),
                ["tag-add", var vault, var entry, var tag] => await driver.AddTagAsync(vault, entry, tag, decline: false).ConfigureAwait(true),
                ["tag-add", var vault, var entry, var tag, "--decline"] => await driver.AddTagAsync(vault, entry, tag, decline: true).ConfigureAwait(true),
                ["tag-rm", var vault, var entry, var tag] => await driver.RemoveTagAsync(vault, entry, tag, decline: false).ConfigureAwait(true),
                ["tag-rm", var vault, var entry, var tag, "--decline"] => await driver.RemoveTagAsync(vault, entry, tag, decline: true).ConfigureAwait(true),
                ["env-add", var vault, var project, var environment, var key] => await driver.AddEnvKeyAsync(vault, project, environment, key).ConfigureAwait(true),
                ["env-set", var vault, var project, var environment, var key] => await driver.ReplaceEnvKeyAsync(vault, project, environment, key, decline: false).ConfigureAwait(true),
                ["env-set", var vault, var project, var environment, var key, "--decline"] => await driver.ReplaceEnvKeyAsync(vault, project, environment, key, decline: true).ConfigureAwait(true),
                ["env-rm", var vault, var project, var environment, var key] => await driver.RemoveEnvKeyAsync(vault, project, environment, key).ConfigureAwait(true),
                ["env-import", var vault, var project, var environment, var file] => await driver.ImportEnvAsync(vault, project, environment, file).ConfigureAwait(true),
                ["projects", var vault] => await driver.ListProjectsAsync(vault).ConfigureAwait(true),
                ["delete", var vault, var entry] => await driver.DeleteAsync(vault, entry).ConfigureAwait(true),
                ["export", var vault, var destination] => await driver.ExportAsync(vault, destination).ConfigureAwait(true),
                ["access", var vault, .. var change] => await driver.ChangeAccessAsync(vault, change).ConfigureAwait(true),
                ["tags-review", var vault] => await driver.ReviewLostTagsAsync(vault).ConfigureAwait(true),
                ["tag-restore", var vault, var entry, var tag] => await driver.RestoreLostTagAsync(vault, entry, tag).ConfigureAwait(true),
                ["tags-dismiss", var vault, var entry, var tag] => await driver.DismissLostTagAsync(vault, entry, tag).ConfigureAwait(true),
                ["tags-again", var vault, var entry, var tag] => await driver.ReviewLostTagAgainAsync(vault, entry, tag).ConfigureAwait(true),
                ["raw-add", var vault, var group, var title] => RawAdd(vault, group, title),
                ["totp", var vault, var group, var title] => SetTotp(vault, group, title),
                ["hold", var vault, .. var options] => await HoldAsync(driver, vault, options).ConfigureAwait(true),
                ["desk", var vault] => await AgentDesk.RunAsync(home, vault).ConfigureAwait(true),
                ["launch"] => AppLaunch.Run(KeypasteHome.Resolve(home), []),
                ["launch", "--background"] => AppLaunch.Run(KeypasteHome.Resolve(home), ["--background"]),
                ["launch", "--online"] => AppLaunch.Run(KeypasteHome.Resolve(home), [], online: true),
                ["crash-endpoint", var folder] => CrashEndpoint.Run(folder, silent: false),
                ["crash-endpoint", var folder, "--silent"] => CrashEndpoint.Run(folder, silent: true),
                _ => Usage(),
            };
        }
        catch (DriverException ex)
        {
            Console.Error.WriteLine($"driver could not arrange the act: {ex.Message}");
            return 3;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"driver failed: {ex}");
            return 3;
        }
    }

    private static async Task<int> HoldAsync(Driver driver, string vault, string[] options)
    {
        var locked = false;
        Func<IApprovalChannel>? prompt = null;

        for (var i = 0; i < options.Length; i++)
        {
            switch (options[i])
            {
                case "--locked":
                    locked = true;
                    break;
                case "--held-prompt" when prompt is null:
                    prompt = () => new Driver.HeldPrompt();
                    break;
                case "--approving-prompt" when prompt is null:
                    prompt = () => new Driver.ApprovingPrompt();
                    break;
                default:
                    return Usage();
            }
        }

        if (prompt is not null)
        {
            return await driver.HoldAsync(vault, prompt, locked, screen: null).ConfigureAwait(true);
        }

        using var screen = new PromptScreen();
        return await driver.HoldAsync(vault, screen.Open, locked, screen).ConfigureAwait(true);
    }

    /// <summary>Gives an item the one-time code whose setup key or <c>otpauth://</c> URI standard input holds, as the item pane's Add one-time code does.</summary>
    private static int SetTotp(string vault, string group, string title)
    {
        var password = Environment.GetEnvironmentVariable("KEYPASTE_DRIVER_PASSWORD") ?? string.Empty;
        var setup = Console.In.ReadLine() ?? string.Empty;

        using var v = ClaimedVault.Open(vault, password);
        v.SetTotp(new EntryName(group, title), setup);
        v.Save();
        Console.WriteLine("totp set");
        return 0;
    }

    // KeePassXC can store a name keypaste refuses to create, so this writes below the product's rules.
    private static int RawAdd(string vault, string group, string title)
    {
        var password = Environment.GetEnvironmentVariable("KEYPASTE_DRIVER_PASSWORD") ?? string.Empty;
        var value = Console.In.ReadLine() ?? string.Empty;

        using var v = ClaimedVault.Open(vault, password);
        v.AddEntry(new VaultEntry { GroupPath = group, Title = title, Password = value });
        v.Save();
        Console.WriteLine("added");
        return 0;
    }

    private static int Usage()
    {
        Console.Error.WriteLine(_usage);
        return 2;
    }
}

internal sealed class DriverException(string message) : Exception(message);

internal sealed class Driver(string home)
{
    private readonly string _password = Environment.GetEnvironmentVariable("KEYPASTE_DRIVER_PASSWORD") ?? string.Empty;
    private readonly string? _keyfile = NullIfEmpty(Environment.GetEnvironmentVariable("KEYPASTE_DRIVER_KEYFILE"));
    private readonly string _newPassword = Environment.GetEnvironmentVariable("KEYPASTE_DRIVER_NEW_PASSWORD") ?? string.Empty;
    private readonly Picker _picker = new();
    private readonly SaidNotice _said = new();

    /// <summary>Says whether this process can load ICU and how its text really compares, as <c>scripts/verify-no-icu.sh</c> reads.</summary>
    internal static int ReportGlobalization()
    {
        // ICU puts a before B; with no ICU comparison is ordinal, and B's code point comes first.
        var collation = string.Compare("a", "B", CultureInfo.InvariantCulture, CompareOptions.None) > 0 ? "ordinal" : "linguistic";
        return Did(string.Create(CultureInfo.InvariantCulture, $"globalization icu={(IcuFallback.IcuLoads() ? "loads" : "none")} collation={collation}"));
    }

    internal async Task<int> OpenAsync(string vault)
    {
        using var session = new AppVaultSession(KeyDerivationPolicy.Production, TimeProvider.System, home: home);
        using var unlock = Screen(session);
        return await UnlockAsync(unlock, session, vault).ConfigureAwait(true) ?? Did("opened");
    }

    /// <summary>Prints the databases the first run offers from KeePassXC, one path a line, as the welcome lists them.</summary>
    internal int Welcome(Func<IReadOnlyList<string>> keePassXcConfigs)
    {
        using var session = new AppVaultSession(KeyDerivationPolicy.Production, TimeProvider.System, home: home);
        using var unlock = new UnlockViewModel(session, home, _picker, () => { }, keePassXcConfigs: keePassXcConfigs);

        if (unlock.HasSelection)
        {
            throw new DriverException("a recent vault is selected, so the welcome is not showing");
        }

        foreach (var item in unlock.KeePassXc)
        {
            Console.Out.WriteLine(item.Path);
        }

        return 0;
    }

    /// <summary>Creates a vault through the unlock screen's create form, which makes it with its password alone; a keyfile is added after, in Settings.</summary>
    internal async Task<int> CreateAsync(string vault)
    {
        using var session = new AppVaultSession(KeyDerivationPolicy.Production, TimeProvider.System, home: home);
        using var unlock = Screen(session);

        _picker.NewPath = vault;

        // With no vault found the screen opens the create form at once, at a default place, so the place is changed there.
        if (unlock.IsCreating)
        {
            await PressAsync(unlock.ChangeLocationCommand, "Change").ConfigureAwait(true);
        }
        else
        {
            await PressAsync(unlock.StartCreateCommand, "Create").ConfigureAwait(true);
        }

        if (!unlock.IsCreating)
        {
            return Refused(unlock.Message);
        }

        foreach (var c in _newPassword)
        {
            unlock.TypeNew(c);
            unlock.TypeConfirm(c);
        }

        if (!unlock.CreateCommand.CanExecute(null))
        {
            return Refused("the Create button is disabled");
        }

        await unlock.CreateCommand.ExecuteAsync(null).ConfigureAwait(true);
        return session.IsUnlocked ? Did("created") : Refused(unlock.Message);
    }

    /// <summary>
    /// Creates a vault, then has Settings make a keyfile for it, as a person now does; a keyfile path already taken is refused before
    /// either, so a refusal leaves no vault behind.
    /// </summary>
    internal async Task<int> CreateWithNewKeyfileAsync(string vault, string keyfile)
    {
        if (File.Exists(keyfile))
        {
            return Refused($"There's already a file at {keyfile}, and keypaste won't replace it.");
        }

        var created = await CreateAsync(vault).ConfigureAwait(true);
        return created != 0 ? created : await ChangeAccessAsync(vault, ["--new-keyfile", keyfile]).ConfigureAwait(true);
    }

    internal Task<int> EditAsync(string vault, string entry, string notes, string url, string? username = null) =>
        WithEntriesAsync(vault, entries =>
        {
            var detail = Select(entries, entry, username);

            // Every field in one Edit and one Save, as the pane does. The password is typed over only when KEYPASTE_DRIVER_NEW_PASSWORD
            // gives one, since an empty one would remove the item's password.
            if (!Edit(entries, detail, () =>
                {
                    detail.NewNotes.Replace(notes);
                    detail.DraftUrl = url;

                    if (_newPassword.Length > 0)
                    {
                        TypeOver(detail.NewPassword, _newPassword);
                    }
                }))
            {
                return Refused(NotSaved(entries, detail));
            }

            return Did($"saved {entry}");
        });

    /// <summary>
    /// Makes an item from a template through New item, in No folder: the template, the title,
    /// the template's plain fields, tags and notes from <paramref name="options"/>,
    /// and the one secret, a password or a key's value, typed from <c>KEYPASTE_DRIVER_NEW_PASSWORD</c>.
    /// </summary>
    internal Task<int> NewItemAsync(string vault, string template, string title, string[] options) =>
        WithEntriesAsync(vault, entries =>
        {
            var kind = TemplateChoice.All.SingleOrDefault(choice => string.Equals(choice.Template.ToString(), template, StringComparison.OrdinalIgnoreCase))
                ?? throw new DriverException($"there is no template '{template}'");
            if (!entries.BeginAddOfKindCommand.CanExecute(kind.Template))
            {
                throw new DriverException("the New button is disabled");
            }

            entries.BeginAddOfKindCommand.Execute(kind.Template);
            var form = entries.NewItem!;
            form.Title = title;

            for (var i = 0; i + 1 < options.Length; i += 2)
            {
                var value = options[i + 1];

                switch (options[i])
                {
                    case "--username": form.Username = value; break;
                    case "--url": form.Url = value; break;
                    case "--host": form.Host = value; break;
                    case "--key": form.KeyName = value; break;
                    case "--notes": form.Notes = value; break;
                    default: throw new DriverException($"item-new takes no '{options[i]}'");
                }
            }

            if (form.ShowsKey)
            {
                Type(form.KeyValue);
            }
            else if (form.ShowsPassword && _newPassword.Length > 0)
            {
                Type(form.Password);
            }

            if (!entries.ConfirmAddCommand.CanExecute(null))
            {
                return Refused("the Create button is disabled");
            }

            Press(entries.ConfirmAddCommand, "Create");
            return entries.IsAdding ? Refused(form.TitleProblem ?? _said.Last) : Did($"created {title}");
        });

    internal Task<int> RemoveFieldAsync(string vault, string entry, string name) =>
        WithEntriesAsync(vault, entries =>
        {
            var detail = Select(entries, entry);

            var remove = Field(detail, name).RemoveCommand
                ?? throw new DriverException($"'{name}' of '{entry}' can't be removed");

            Press(remove, "Remove");
            Press(detail.ConfirmRemoveFieldCommand, "Remove");
            return detail.IsRemovingField || entries.Error is not null ? Refused(entries.Error) : Did($"removed {name} from {entry}");
        });

    internal Task<int> AddTagAsync(string vault, string entry, string tag, bool decline) =>
        WithEntriesAsync(vault, entries =>
        {
            var detail = Select(entries, entry);

            Press(detail.EditCommand, "Edit");
            detail.DraftTag = tag;
            Press(detail.AddTagCommand, "Add tag");
            Press(detail.SaveCommand, "Save");
            return Answer(entries, detail, decline) ?? (NotSaved(entries, detail) is { } why ? Refused(why) : Did($"tagged {entry} {tag}"));
        });

    internal Task<int> RemoveTagAsync(string vault, string entry, string tag, bool decline) =>
        WithEntriesAsync(vault, entries =>
        {
            var detail = Select(entries, entry);
            Press(detail.EditCommand, "Edit");
            var chip = detail.DraftTags.SingleOrDefault(chip => chip.Tag == tag)
                ?? throw new DriverException($"'{entry}' has no chip for the tag '{tag}'");

            Press(chip.RemoveCommand!, "Remove tag");
            Press(detail.SaveCommand, "Save");
            return Answer(entries, detail, decline) ?? (NotSaved(entries, detail) is { } why ? Refused(why) : Did($"untagged {entry} {tag}"));
        });

    /// <summary>Prints what a project tag change says it reaches, then confirms or cancels it; null when nothing was asked.</summary>
    private static int? Answer(EntriesViewModel entries, EntryDetailViewModel detail, bool decline)
    {
        if (!detail.IsConfirmingSave)
        {
            return decline ? Refused("nothing was asked, so there was nothing to decline") : null;
        }

        foreach (var line in detail.SaveLines)
        {
            Console.Out.WriteLine($"asked: {line}");
        }

        if (decline)
        {
            Press(detail.CancelCommand, "Cancel");
            return Did("declined");
        }

        Press(detail.SaveCommand, "Save");
        return NotSaved(entries, detail) is { } why ? Refused(why) : null;
    }

    internal Task<int> AddEnvKeyAsync(string vault, string project, string environment, string key) =>
        WithProjectAsync(vault, project, environment, (screen, open) =>
        {
            // New key: its name, the value typed into its environment, then Save.
            open.Table.AddKey(key);
            var adding = open.Table.NewKey!;

            foreach (var each in adding.Environments)
            {
                adding.Tick(each, each == environment);
            }

            Type(adding.Value);

            if (!open.Table.FinishNewKey())
            {
                return Refused(open.Table.NewKey?.Problem);
            }

            Press(open.Table.SaveCommand, "Save");
            return screen.Error is not null ? Refused(screen.Error) : Did($"added {key} to {project}/{environment}");
        });

    internal Task<int> ReplaceEnvKeyAsync(string vault, string project, string environment, string key, bool decline) =>
        WithProjectAsync(vault, project, environment, (screen, open) =>
        {
            open.Table.BeginEdit(Cell(open, environment, key));

            if (open.Table.AlsoChanges is { } places)
            {
                Console.Out.WriteLine($"changes: {places}");
            }

            open.Table.EditText!.Clear();
            Type(open.Table.EditText);

            if (decline)
            {
                open.Table.CancelEdit();
                return Did("declined");
            }

            Press(open.Table.SaveCommand, "Save");
            return screen.Error is not null ? Refused(screen.Error) : Did($"replaced {key} in {project}/{environment}");
        });

    /// <summary>Prints what the Projects screen lists for every project: environments, entries, where each value lives, and the tags it ignores.</summary>
    internal Task<int> ListProjectsAsync(string vault) =>
        WithProjectsAsync(vault, screen =>
        {
            foreach (var problem in screen.MalformedTags)
            {
                Console.Out.WriteLine($"ignored: {problem.Sentence}");
            }

            foreach (var project in screen.Projects)
            {
                screen.OpenCommand.Execute(project);
                var open = screen.OpenProject ?? throw new DriverException($"'{project}' did not open: {screen.Error}");
                Console.Out.WriteLine($"project {open.DisplayName}: {string.Join(", ", open.Table.Environments)}");

                foreach (var cell in open.Table.Keys.SelectMany(key => key.Cells).Where(cell => cell.HasValue))
                {
                    Console.Out.WriteLine($"value {open.DisplayName}/{cell.Environment} {cell.Row.ShownName}{(cell.LoginName is { } login ? $": {login}" : string.Empty)}");
                }
            }

            return 0;
        });

    internal Task<int> RemoveEnvKeyAsync(string vault, string project, string environment, string key) =>
        WithProjectAsync(vault, project, environment, (screen, open) =>
        {
            open.Table.Clear(Cell(open, environment, key));
            Press(open.Table.SaveCommand, "Save");
            return screen.Error is not null ? Refused(screen.Error) : Did($"removed {key} from {project}/{environment}");
        });

    internal Task<int> ImportEnvAsync(string vault, string project, string environment, string file) =>
        WithProjectAsync(vault, project, environment, (screen, open) =>
        {
            open.CheckFileAsync(Path.GetFullPath(file)).GetAwaiter().GetResult();

            if (open.Import is not { } check)
            {
                return Refused(screen.Error);
            }

            foreach (var line in check.Lines)
            {
                Console.Out.WriteLine($"previewed: {line.Name}  {line.Replaces ?? "new"}");
            }

            foreach (var target in check.Targets)
            {
                if (target.Environment == environment)
                {
                    target.GetsValues = true;
                }
                else
                {
                    target.GetsNames = true;
                }
            }

            Press(check.ImportCommand, "Import");
            return screen.Error is not null ? Refused(screen.Error) : Did($"imported {file} into {project}/{environment}");
        });

    private static TableCell Cell(EnvProjectViewModel open, string environment, string key) =>
        open.Table.Find(key)?[environment] ?? throw new DriverException($"no '{key}' in {open.Name}/{environment}");

    /// <summary>Unlocks the vault and opens one environment of a project on the Projects screen.</summary>
    private Task<int> WithProjectAsync(string vault, string project, string environment, Func<EnvSetsViewModel, EnvProjectViewModel, int> act) =>
        WithProjectsAsync(vault, screen =>
        {
            screen.OpenCommand.Execute(project);

            var open = screen.OpenProject ?? throw new DriverException($"'{project}' did not open: {screen.Error}");

            if (!open.Table.Environments.Contains(environment) && open.Table.CreateAsync(environment).GetAwaiter().GetResult() is { } problem)
            {
                return Refused(problem);
            }

            return act(screen, open);
        });

    /// <summary>Unlocks the vault and shows the Projects screen.</summary>
    private async Task<int> WithProjectsAsync(string vault, Func<EnvSetsViewModel, int> act)
    {
        using var session = new AppVaultSession(KeyDerivationPolicy.Production, TimeProvider.System, home: home);
        using var unlock = Screen(session);

        if (await UnlockAsync(unlock, session, vault).ConfigureAwait(true) is { } refused)
        {
            return refused;
        }

        using var countdown = new ClipboardCountdown(NoClipboard.Instance, TimeProvider.System);
        using var keeper = new EnvFileKeeper(session);
        using var screen = new EnvSetsViewModel(session, countdown, _picker, connections: new ProjectConnections { Files = new KeptProjectFiles(keeper) });
        return act(screen);
    }

    internal Task<int> DeleteAsync(string vault, string entry) =>
        WithEntriesAsync(vault, entries => Delete(entries, entry));

    private static int Delete(EntriesViewModel entries, string entry)
    {
        Select(entries, entry);

        Press(entries.DeleteCommand, "Delete");

        if (entries.IsConfirmingDelete)
        {
            Press(entries.ConfirmDeleteCommand, "Delete for good");
        }

        return entries.Error is not null ? Refused(entries.Error) : Did(entries.Notice);
    }

    /// <summary>Sets an entry's password to the new one, or to <paramref name="password"/>, as the detail pane's edit is used.</summary>
    private int SetPassword(EntriesViewModel entries, string entry, string? password = null)
    {
        var detail = Select(entries, entry);

        return Edit(entries, detail, () => TypeOver(detail.NewPassword, password ?? _newPassword))
            ? Did($"saved {entry}")
            : Refused(NotSaved(entries, detail));
    }

    /// <summary>Why the item's last save was refused, which stands under the field that was changed where there is one, or null.</summary>
    private static string? NotSaved(EntriesViewModel entries, EntryDetailViewModel detail) =>
        entries.Error
        ?? detail.TitleSaveProblem
        ?? detail.UsernameField.SaveProblem
        ?? detail.PasswordField.SaveProblem
        ?? detail.UrlField.SaveProblem
        ?? detail.NotesField.SaveProblem
        ?? detail.ExpiresSaveProblem
        ?? detail.TagsSaveProblem
        ?? detail.AllEditedFields.Select(row => row.SaveProblem).FirstOrDefault(said => said is not null);

    /// <summary>Opens the item's Edit, as its header's button does, changes it, and saves it as Save does.</summary>
    /// <returns>Whether the edit was saved with nothing refused.</returns>
    private static bool Edit(EntriesViewModel entries, EntryDetailViewModel detail, Action change)
    {
        if (!detail.EditCommand.CanExecute(null))
        {
            throw new DriverException("the item cannot be edited");
        }

        detail.EditCommand.Execute(null);

        if (!detail.IsEditing)
        {
            throw new DriverException("Edit did not open the item");
        }

        change();
        Press(detail.SaveCommand, "Save");
        return !detail.IsEditing && entries.Error is null;
    }

    /// <summary>Types <paramref name="value"/> over what a secret's editor starts holding, which is the stored value.</summary>
    private static void TypeOver(SecretField field, string value)
    {
        field.Clear();

        foreach (var c in value)
        {
            field.Type(c);
        }
    }

    /// <summary>Presses Restore on Trash for the item titled <paramref name="title"/>, in the held session.</summary>
    private static int RestoreFromTrash(AppVaultSession session, string title)
    {
        using var countdown = new ClipboardCountdown(NoClipboard.Instance, TimeProvider.System);
        using var trash = new TrashViewModel(session, countdown);

        trash.Selected = trash.Rows.SingleOrDefault(row => row.Title == title)
            ?? throw new DriverException($"no single '{title}' in the trash");
        Press(trash.RestoreCommand, "Restore");
        return trash.Error is not null ? Refused(trash.Error) : Did(trash.Notice);
    }

    /// <summary>The line a hold prints for a merge, with the words the shell's notice or banner says.</summary>
    private static string Merged(AppVaultSession session, MergeResult merged)
    {
        var vault = Path.GetFileName(session.VaultPath ?? string.Empty);

        return merged.Outcome switch
        {
            VaultMergeSaveOutcome.Saved => $"merged saved: {MergeNotice.Saved(merged, vault)}",
            VaultMergeSaveOutcome.Updated => "merged updated",
            VaultMergeSaveOutcome.Unchanged => "merged unchanged",
            VaultMergeSaveOutcome.Locked => "merged locked",
            var refused => $"merged refused {refused}: {MergeNotice.Refused(merged)}",
        };
    }

    private async Task<int> WithTrashAsync(string vault, string title, Func<TrashViewModel, int> act)
    {
        using var session = new AppVaultSession(KeyDerivationPolicy.Production, TimeProvider.System, home: home);
        using var unlock = Screen(session);

        if (await UnlockAsync(unlock, session, vault).ConfigureAwait(true) is { } refused)
        {
            return refused;
        }

        using var countdown = new ClipboardCountdown(NoClipboard.Instance, TimeProvider.System);
        using var trash = new TrashViewModel(session, countdown);

        trash.Selected = trash.Rows.SingleOrDefault(row => row.Title == title)
            ?? throw new DriverException($"no single '{title}' in the trash");
        return act(trash);
    }

    internal async Task<int> ExportAsync(string vault, string destination)
    {
        using var session = new AppVaultSession(KeyDerivationPolicy.Production, TimeProvider.System, home: home);
        using var unlock = Screen(session);

        if (await UnlockAsync(unlock, session, vault).ConfigureAwait(true) is { } refused)
        {
            return refused;
        }

        using var settings = new SettingsViewModel(session, home, new DesktopPreferences(home), _picker) { Toast = _said.Tell };

        _picker.ExportPath = Path.GetFullPath(destination);
        await PressAsync(settings.ExportCommand, "Export").ConfigureAwait(true);
        return _said.Last.StartsWith("An encrypted copy is at", StringComparison.Ordinal)
            ? Did(_said.Last)
            : Refused(_said.Last);
    }

    /// <summary>Lists the project tags Security › Findings found dropped, and how many need review: entry, tag and state, never a value.</summary>
    internal Task<int> ReviewLostTagsAsync(string vault) =>
        WithRecommendationsAsync(vault, list =>
        {
            foreach (var row in list.LostTags)
            {
                var state = row.IsDismissed ? "dismissed" : "needs-review";
                Console.Out.WriteLine($"lost entry={row.EntryPath} tag={row.Tag} state={state}");
            }

            Console.Out.WriteLine(string.Create(CultureInfo.InvariantCulture, $"count {list.LostTags.Count(row => row.NeedsReview)}"));
            return 0;
        });

    /// <summary>Presses Restore tag on one finding, prints what it was asked, and confirms.</summary>
    internal Task<int> RestoreLostTagAsync(string vault, string entry, string tag) =>
        WithRecommendationsAsync(vault, list =>
        {
            var row = list.LostTags.SingleOrDefault(row => row.EntryPath == entry && row.Tag == tag && row.NeedsReview)
                ?? throw new DriverException($"no dropped {tag} needing review on '{entry}'");

            Press(row.RestoreCommand, "Restore tag");

            foreach (var line in row.Confirmation)
            {
                Console.Out.WriteLine($"asked {line}");
            }

            Press(row.ConfirmRestoreCommand, "Add tag");
            return _said.Last.StartsWith("Put ", StringComparison.Ordinal) ? Did(_said.Last) : Refused(_said.Last);
        });

    /// <summary>Presses Dismiss on one finding.</summary>
    internal Task<int> DismissLostTagAsync(string vault, string entry, string tag) =>
        WithRecommendationsAsync(vault, list =>
        {
            var row = list.LostTags.SingleOrDefault(row => row.EntryPath == entry && row.Tag == tag && row.NeedsReview)
                ?? throw new DriverException($"no dropped {tag} needing review on '{entry}'");

            _said.Clear();
            Press(row.DismissCommand, "Dismiss");
            return _said.Last.Length == 0 ? Did("dismissed") : Refused(_said.Last);
        });

    /// <summary>Presses Review again on one dismissed finding.</summary>
    internal Task<int> ReviewLostTagAgainAsync(string vault, string entry, string tag) =>
        WithRecommendationsAsync(vault, list =>
        {
            var row = list.LostTags.SingleOrDefault(row => row.EntryPath == entry && row.Tag == tag && row.IsDismissed)
                ?? throw new DriverException($"no dismissed {tag} on '{entry}'");

            _said.Clear();
            Press(row.ReviewAgainCommand, "Review again");
            return _said.Last.Length == 0 ? Did("restored") : Refused(_said.Last);
        });

    private async Task<int> WithRecommendationsAsync(string vault, Func<RecommendationsViewModel, int> act)
    {
        using var session = new AppVaultSession(KeyDerivationPolicy.Production, TimeProvider.System, home: home);
        using var unlock = Screen(session);

        if (await UnlockAsync(unlock, session, vault).ConfigureAwait(true) is { } refused)
        {
            return refused;
        }

        using var list = new RecommendationsViewModel(session, home) { Toast = _said.Tell };
        await list.Checking.ConfigureAwait(true);
        return act(list);
    }

    internal async Task<int> ChangeAccessAsync(string vault, string[] change)
    {
        using var session = new AppVaultSession(KeyDerivationPolicy.Production, TimeProvider.System, home: home);
        using var unlock = Screen(session);

        if (await UnlockAsync(unlock, session, vault).ConfigureAwait(true) is { } refused)
        {
            return refused;
        }

        using var access = new VaultAccessViewModel(session, home, _picker) { Toast = _said.Tell };

        foreach (var c in _password)
        {
            access.TypeCurrent(c);
        }

        for (var i = 0; i < change.Length; i++)
        {
            switch (change[i])
            {
                case "--password":
                    access.SetPassword = true;

                    foreach (var c in _newPassword)
                    {
                        access.TypeNew(c);
                        access.TypeConfirm(c);
                    }

                    break;

                case "--attach" when i + 1 < change.Length:
                    _picker.KeyfilePath = change[++i];
                    await PressAsync(access.ChooseKeyfileCommand, "Choose keyfile").ConfigureAwait(true);

                    if (!access.AttachKeyfile)
                    {
                        return Refused(access.Message);
                    }

                    break;

                case "--new-keyfile" when i + 1 < change.Length:
                    _picker.NewKeyfilePath = change[++i];
                    await PressAsync(access.CreateKeyfileCommand, "Create keyfile").ConfigureAwait(true);

                    if (!access.AttachKeyfile)
                    {
                        return Refused(access.Message);
                    }

                    break;

                case "--remove-keyfile":
                    access.RemoveKeyfile = true;
                    break;

                default:
                    throw new DriverException($"'{change[i]}' is not an access change");
            }
        }

        if (!access.ReviewCommand.CanExecute(null))
        {
            return Refused("the Review button is disabled");
        }

        access.ReviewCommand.Execute(null);
        await PressAsync(access.ConfirmCommand, "Change").ConfigureAwait(true);
        return _said.Last.StartsWith("Changed.", StringComparison.Ordinal) ? Did(_said.Last) : Refused(_said.Last);
    }

    private async Task<int> WithEntriesAsync(string vault, Func<EntriesViewModel, int> act)
    {
        using var session = new AppVaultSession(KeyDerivationPolicy.Production, TimeProvider.System, home: home);
        using var unlock = Screen(session);

        if (await UnlockAsync(unlock, session, vault).ConfigureAwait(true) is { } refused)
        {
            return refused;
        }

        return OnEntries(session, act);
    }

    private int OnEntries(AppVaultSession session, Func<EntriesViewModel, int> act)
    {
        using var countdown = new ClipboardCountdown(NoClipboard.Instance, TimeProvider.System);
        using var entries = new EntriesViewModel(session, countdown) { Toast = _said.Tell };
        return act(entries);
    }

    /// <summary>Does something through the app's shell over the held session, as launch composes it.</summary>
    private void OnShell(AppVaultSession session, AppAuthority authority, Action<ShellViewModel> act)
    {
        using var shell = new ShellViewModel(session, home, authority);
        act(shell);
    }

    private static void Post(SynchronizationContext? context, Action action)
    {
        if (context is null)
        {
            action();
        }
        else
        {
            context.Post(_ => action(), null);
        }
    }

    internal async Task<int> HoldAsync(string vault, Func<IApprovalChannel> prompt, bool startLocked, PromptScreen? screen)
    {
        // The authority owns the session from here, and disposing it is quitting.
#pragma warning disable CA2000
        var session = new AppVaultSession(KeyDerivationPolicy.Production, TimeProvider.System, AppVaultSession.MaximumIdleTimeout, home);
        var context = SynchronizationContext.Current;
        using var countdown = new ClipboardCountdown(NoClipboard.Instance, TimeProvider.System);
        var generators = new Generators();
        using var authority = new AppAuthority(
            session,
            Environment.GetEnvironmentVariable(ApproverEndpoint.EnvironmentVariable),
            prompt,
            // `keypaste lock` locks it as launch composes the app, started from the thread this hold runs on.
            AppAuthority.RequestLock(session, action => Post(context, () =>
            {
                action();
                Console.Out.WriteLine("locked");
            })),
            PromptScreen.Unexpected,
            screen: screen?.Shared,
            pairings: new OwnerPairings(BrowserPairings.In(home), generate: (page, _) =>
            {
                Post(context, () =>
                {
                    generators.OpenFor(page, session, countdown);
                    Console.Out.WriteLine($"generator browser={page.Browser} site={page.Site}");
                });
                return Task.FromResult<string?>(null);
            }));
#pragma warning restore CA2000
        using var agents = new AgentsScreen(authority, home);
        session.Merged += (_, merged) => Console.Out.WriteLine(Merged(session, merged));

        if (startLocked)
        {
            Report(authority);
        }
        else if (await HoldOnceAsync(authority, vault).ConfigureAwait(true) is { } refused)
        {
            return refused;
        }

        while (await Console.In.ReadLineAsync().ConfigureAwait(true) is { } command)
        {
            switch (command.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                case ["lock"]:
                    agents.Close();
                    session.Lock(VaultLockReason.Manual);
                    Console.Out.WriteLine("locked");
                    Report(authority);
                    break;

                case ["unlock"]:
                    if (await HoldOnceAsync(authority, vault).ConfigureAwait(true) is { } again)
                    {
                        return again;
                    }

                    break;

                case ["status"]:
                    Report(authority);
                    break;

                case ["edit", var entry]:
                    OnEntries(session, entries => SetPassword(entries, entry));
                    break;

                case ["edit", var entry, var password]:
                    OnEntries(session, entries => SetPassword(entries, entry, password));
                    break;

                case ["restore", var title]:
                    RestoreFromTrash(session, title);
                    break;

                case ["merge"]:
                    using (var shell = new ShellViewModel(session, home, authority))
                    {
                        await shell.Merging.ConfigureAwait(true);
                    }

                    Console.Out.WriteLine("merge end");
                    break;

                case ["delete", var entry]:
                    OnEntries(session, entries => Delete(entries, entry));
                    break;

                case ["notice"]:
                    OnShell(session, authority, shell =>
                        Console.Out.WriteLine(shell.HasVaultChanged ? $"notice {shell.VaultChanged}" : "notice none"));
                    break;

                case ["reload"]:
                    OnShell(session, authority, shell =>
                    {
                        shell.ReloadCommand.Execute(null);
                        Console.Out.WriteLine(shell.HasVaultChanged ? $"not reloaded: {shell.VaultChanged}" : "reloaded");
                    });
                    break;

                case ["activity"]:
                    Activity(authority);
                    break;

                case ["pairings"]:
                    Pairings(authority);
                    break;

                case ["unpair", ..]:
                    Unpair(authority, command["unpair ".Length..]);
                    break;

                case ["apply"]:
                    await (generators.Shown?.UseCommand.ExecuteAsync(null) ?? Task.CompletedTask).ConfigureAwait(true);
                    Console.Out.WriteLine(generators.Shown is null ? "applied" : "not applied");
                    break;

                case ["frames"]:
                    Frames(authority);
                    break;

                case ["distrust", var top, var frame]:
                    Distrust(authority, top, frame);
                    break;

                case ["browser-status"]:
                    BrowserStatus();
                    break;

                case [("browser-on" or "browser-off") and var turn, var browser]:
                    TurnBrowser(browser, on: turn == "browser-on");
                    break;

                case ["show-prompt"]:
                    Console.Out.WriteLine(await (screen ?? throw new DriverException("show-prompt needs the app's own prompt"))
                        .RaiseAsync(() => ShowPrompt(authority)).ConfigureAwait(true));
                    break;

                case ["tools"]:
                    agents.Do(() => agents.ToolsAsync());
                    break;

                case ["connect", var tool]:
                    agents.Do(() => agents.ConnectAsync(tool));
                    break;

                case ["connect-remove", var tool]:
                    agents.Do(() => agents.DisconnectAsync(tool));
                    break;

                case ["confirm"]:
                    agents.Do(() => agents.ConfirmAsync());
                    break;

                case ["connect-here", var agent]:
                    agents.Do(() => agents.ConnectHereAsync(agent));
                    break;

                case ["answers", var agent]:
                    agents.Do(() => agents.AnswersAsync(agent));
                    break;

                case ["answer", var agent, ..]:
                    agents.Do(() => agents.AnswerAsync(agent, command[$"answer {agent} ".Length..]));
                    break;

                case ["type"]:
                    await (screen ?? throw new DriverException("type needs the app's own prompt"))
                        .TypeAsync(_newPassword).ConfigureAwait(true);
                    break;

                case ["frame", var path]:
                    await (screen ?? throw new DriverException("frame needs the app's own prompt"))
                        .SaveFrameAsync(path).ConfigureAwait(true);
                    break;

                case [("once" or "allow" or "yes" or "no" or "deny" or "close") and var answer]:
                    await (screen ?? throw new DriverException("hold answers a prompt only with the app's own"))
                        .AnswerAsync(answer).ConfigureAwait(true);
                    break;

                default:
                    throw new DriverException($"hold does not understand '{command}'");
            }
        }

        // Standard input closing is quitting, as the app quits.
        agents.Close();
        authority.Dispose();
        Console.Out.WriteLine("shut down");
        Report(authority);
        return 0;
    }

    /// <summary>Prints the pairings Settings › Browser lists, by name and build, or <c>pairings none</c>.</summary>
    private static void Pairings(AppAuthority authority)
    {
        using var browserFill = new BrowserFillViewModel(authority);

        if (browserFill.Rows.Count == 0)
        {
            Console.Out.WriteLine("pairings none");
        }

        foreach (var row in browserFill.Rows)
        {
            Console.Out.WriteLine($"pairing identity={row.Identity} name={row.Name}");
        }
    }

    /// <summary>Prints the sign-in frames Settings › Browser lists as trusted, or <c>frames none</c>.</summary>
    private static void Frames(AppAuthority authority)
    {
        using var browserFill = new BrowserFillViewModel(authority);

        if (browserFill.Frames.Count == 0)
        {
            Console.Out.WriteLine("frames none");
        }

        foreach (var row in browserFill.Frames)
        {
            Console.Out.WriteLine($"frame pairing={row.Trust.Pairing} top={row.Trust.Top} frame={row.Trust.Frame}");
        }
    }

    /// <summary>Presses Stop allowing on the allowed frame of that page and frame in Settings › Browser.</summary>
    private static void Distrust(AppAuthority authority, string top, string frame)
    {
        var said = new SaidNotice();
        using var browserFill = new BrowserFillViewModel(authority) { Toast = said.Tell };
        var row = browserFill.Frames.FirstOrDefault(row => string.Equals(row.Trust.Top, top, StringComparison.Ordinal) && string.Equals(row.Trust.Frame, frame, StringComparison.Ordinal))
            ?? throw new DriverException($"Settings lists no trusted frame {frame} on {top}");

        browserFill.AskRemoveFrameCommand.Execute(row);
        browserFill.RemoveFrameCommand.Execute(row);
        Console.Out.WriteLine(browserFill.Frames.Contains(row) || browserFill.Frames.Any(left => left.Trust == row.Trust)
            ? $"not distrusted: {said.Last}"
            : $"distrusted {top} {frame}");
    }

    /// <summary>Presses Remove on the pairing of that name in Settings › Browser.</summary>
    private static void Unpair(AppAuthority authority, string name)
    {
        var said = new SaidNotice();
        using var browserFill = new BrowserFillViewModel(authority) { Toast = said.Tell };
        var row = browserFill.Rows.FirstOrDefault(row => string.Equals(row.Name, name, StringComparison.Ordinal))
            ?? throw new DriverException($"Settings lists no pairing named {name}");

        browserFill.RemoveCommand.Execute(row);
        Console.Out.WriteLine(browserFill.Rows.Any(listed => string.Equals(listed.Name, name, StringComparison.Ordinal))
            ? $"not unpaired: {said.Last}"
            : $"unpaired {name}");
    }

    /// <summary>
    /// Prints <c>browser-shared &lt;sentence&gt;</c> where browsers read one setting, then each browser Settings › Browser
    /// lists, as <c>browser &lt;browser&gt; on=&lt;bool&gt; other=&lt;bool&gt; answer=&lt;sentence&gt; extension=&lt;sentence&gt;</c>.
    /// </summary>
    private static void BrowserStatus()
    {
        var hosts = BrowserFillHosts();

        if (hosts.HasSharedText)
        {
            Console.Out.WriteLine($"browser-shared {hosts.SharedText}");
        }

        foreach (var row in hosts.Rows)
        {
            Console.Out.WriteLine($"browser {row.Name.ToLowerInvariant()} on={Word(row.IsOn)} other={Word(row.ReplacesAnother)} status={row.Status} program={row.Program ?? "none"}");
        }
    }

    /// <summary>
    /// Presses Turn on or Turn off for one browser and prints <c>browser-on|browser-off &lt;browser&gt;: &lt;message&gt;</c>,
    /// <c>browser-on &lt;browser&gt; confirm: &lt;prompt&gt;</c> when Turn on asks before replacing another program, which this
    /// leaves unanswered, or <c>... not offered: &lt;why&gt;</c> when the row's button is the other one.
    /// </summary>
    private static void TurnBrowser(string browser, bool on)
    {
        var said = new SaidNotice();
        var hosts = BrowserFillHosts(said);
        var row = hosts.Rows.FirstOrDefault(row => string.Equals(row.Name, browser, StringComparison.OrdinalIgnoreCase))
            ?? throw new DriverException($"Settings lists no browser named {browser}");
        var verb = on ? "browser-on" : "browser-off";

        if (row.IsOn == on || !hosts.ChangeCommand.CanExecute(row))
        {
            Console.Out.WriteLine($"{verb} {browser} not offered: Settings shows {row.Name} {(row.IsOn ? "on" : "off")}");
            return;
        }

        hosts.ChangeCommand.Execute(row);
        Console.Out.WriteLine(row.IsConfirmingReplace
            ? $"{verb} {browser} confirm: {row.ReplacePrompt}"
            : $"{verb} {browser}: {said.Last}");
    }

    // The driver is no app bundle, so it sets the browsers up for the keypaste the test names, under the folders it names.
    private static BrowserHostsViewModel BrowserFillHosts(SaidNotice? said = null)
    {
        static string? Given(string name) => NullIfEmpty(Environment.GetEnvironmentVariable($"KEYPASTE_DRIVER_BROWSER_{name}"));

        var program = Given("PROGRAM") ?? throw new DriverException("KEYPASTE_DRIVER_BROWSER_PROGRAM names no keypaste");
        var registryRoot = Given("REGISTRY_ROOT") ?? throw new DriverException("KEYPASTE_DRIVER_BROWSER_REGISTRY_ROOT names no key");
        var places = HostPlaces.From(Given, McpClientMachine.CurrentPlatform, registryRoot);
        IHostRegistry? registry = OperatingSystem.IsWindows() ? new RegistryHostKeys() : null;

        return new BrowserHostsViewModel(new BrowserHosts(places, registry, new HostProgram(program)), string.Empty) { Toast = said is null ? null : said.Tell };
    }

    private static string Word(bool value) => value ? "true" : "false";

    /// <summary>Prints what waits for the person, what Security › Activity log shows, and why agents can't reach the vault where they can't.</summary>
    private void Activity(AppAuthority authority)
    {
        if (authority.Status is not AuthorityStatus.Serving)
        {
            Console.Out.WriteLine($"unavailable {authority.Status.GetType().Name}");
        }

        foreach (var (index, waiting) in authority.Activity.Waiting.Index())
        {
            var keys = waiting.Ask.Keys.Select(key => $"{key.Title} {key.Field.Name}");
            Console.Out.WriteLine($"waiting n={index + 1} client={waiting.Ask.Agent} keys={string.Join(", ", keys)}");
        }

        // Read by that screen's own view model, which shows the whole file.
        var history = new LogViewModel(home);

        if (history.HasMessage)
        {
            Console.Out.WriteLine($"history-message {history.Message}");
        }

        foreach (var row in history.Rows)
        {
            Console.Out.WriteLine($"history {row.RowName} detail={row.Detail?.ReplaceLineEndings(" ")}");
        }

        Console.Out.WriteLine("activity end");
    }

    /// <summary>Brings the prompt forward on its display thread, as Show the prompt does.</summary>
    private static void ShowPrompt(AppAuthority authority)
    {
        if (!authority.ShowPrompt())
        {
            throw new DriverException("no prompt waits to be shown");
        }
    }

    /// <summary>
    /// The Agents page, kept open across lines as the page stays open and closed by a lock as the shell closes it: the agents connected
    /// in the vault, the AI tools found on this machine, and the sheets that connect and disconnect one.
    /// </summary>
    /// <remarks>
    /// Connecting uses the programs the app would: each tool's own command on PATH, and the <c>keypaste mcp</c> the app finds. Each
    /// command runs in a loop of its own, one thing after another as in the window's, and first does what was posted since the last.
    /// </remarks>
    private sealed class AgentsScreen(AppAuthority authority, string home) : IDisposable
    {
        private readonly CommandLoop _loop = new();
        private VaultAgents? _access;
        private AgentTools? _tools;
        private AgentsViewModel? _screen;

        /// <summary>Runs one command to its end.</summary>
        internal void Do(Func<Task> command) => _loop.Run(command);

        /// <summary>Looks for the tools again, as opening the page does, after what was posted since.</summary>
        private async Task<AgentsViewModel> SettledAsync()
        {
            await Task.Yield();
            var connector = ClientConnector.ForThisProcess();
            _access ??= new VaultAgents(authority, KeypasteHome.AuditPath(home), TimeProvider.System, _loop.Post);
            _tools ??= new AgentTools(authority.Session, connector, () => { });
            _access.Tools = await McpToolSurvey.LookAsync(connector.Machine, CancellationToken.None).ConfigureAwait(true);
            _screen ??= new AgentsViewModel(_access, _tools, null, TimeProvider.System, () => { });
            await PageLookedAsync().ConfigureAwait(true);
            return _screen;
        }

        private Task PageLookedAsync() => _screen?.Page?.Looking ?? Task.CompletedTask;

        /// <summary>Prints each agent connected in the vault, and each tool found with whether it is set up and connected.</summary>
        internal async Task ToolsAsync()
        {
            var screen = await SettledAsync().ConfigureAwait(true);

            foreach (var row in screen.Agents)
            {
                Console.Out.WriteLine($"agent name={row.Agent.Name} maker={row.Agent.Maker?.Words}");
            }

            foreach (var found in _access!.Tools)
            {
                Console.Out.WriteLine($"tool id={found.Tool.Id} state={(_access.NotConnectedHere.Contains(found.Tool.Id) ? "connect-here" : State(found.Presence.State))}");
            }

            Console.Out.WriteLine("tools end");
        }

        /// <summary>Connects an agent in the vault under the name its bridge gives, as the sheet does for a tool set up already, and lets it find every item and read values, as the person can on its page.</summary>
        /// <remarks>All agents may read values too, since a program whose maker doesn't match gets only what both allow.</remarks>
        internal async Task ConnectHereAsync(string agent)
        {
            await SettledAsync().ConfigureAwait(true);
            AgentScopePage own = new(_access!, Who.Agent(agent), _access!.Contents);
            AgentScopePage all = new(_access, Who.AllAgents, _access.Contents);
            Func<LinkedAccess, AccessSentences>[] turns = [all.Turn(ScopeKind.ReadValues, isOn: true), own.Turn(ScopeKind.Everything, isOn: true), own.Turn(ScopeKind.ReadValues, isOn: true)];
            var problem = await _access.ConnectAsync(agent, access => turns.Aggregate(access, (held, turn) => _access.Read(turn(held))).Sentences).ConfigureAwait(true);
            Console.Out.WriteLine(problem is null ? $"connected here {agent}" : $"not connected here: {problem}");
        }

        /// <summary>Opens the sheet that connects a tool, and prints what connecting runs or adds.</summary>
        internal async Task ConnectAsync(string tool)
        {
            var screen = await SettledAsync().ConfigureAwait(true);
            screen.OpenConnect(tool);
            var sheet = screen.Connect!;

            if (sheet.SetsUpNext)
            {
                sheet.ContinueCommand.Execute(null);
            }

            await sheet.Looking.ConfigureAwait(true);
            Preview([sheet.Plan?.Lines ?? string.Empty], sheet.Problem);
        }

        /// <summary>Opens the sheet that disconnects an agent, and prints what leaves its tool's settings.</summary>
        internal async Task DisconnectAsync(string agent)
        {
            var screen = await SettledAsync().ConfigureAwait(true);
            var row = screen.Agents.FirstOrDefault(each => each.Agent.Name == agent) ?? throw new DriverException($"Agents lists no {agent}");
            screen.Disconnect(row.Agent);
            var sheet = screen.Disconnecting!;
            await sheet.Looking.ConfigureAwait(true);
            Preview([sheet.Command, .. sheet.Files.Select(file => file.Lines)], sheet.Problem);
        }

        /// <summary>Presses the open sheet's action, and prints what it says then: a problem, or that the sheet closed.</summary>
        internal async Task ConfirmAsync()
        {
            var screen = await SettledAsync().ConfigureAwait(true);
            var sheet = screen.Sheet ?? throw new DriverException("no sheet is open");
            await PressAsync(sheet is DisconnectSheetViewModel leaving ? leaving.RemoveCommand : ((ConnectAgentViewModel)sheet).ConnectCommand, sheet.Title).ConfigureAwait(true);
            Console.Out.WriteLine($"message {(screen.Sheet is null ? "closed" : sheet.Problem)}");
        }

        /// <summary>Prints each row of an agent's Access page as a screen reader says it.</summary>
        internal async Task AnswersAsync(string agent)
        {
            foreach (var row in await RowsAsync(agent).ConfigureAwait(true))
            {
                Console.Out.WriteLine($"answer {row.Spoken}");
            }

            Console.Out.WriteLine("answers end");
        }

        /// <summary>Chooses an answer on a row of an agent's Access page, each named as the page names it, such as <c>All projects=Never</c>; a row named alone is pressed, which opens its parts.</summary>
        internal async Task AnswerAsync(string agent, string change)
        {
            var (name, answer) = change.Split('=') is [var named, var chosen] ? (named, chosen) : (change, null);
            var row = (await RowsAsync(agent).ConfigureAwait(true)).FirstOrDefault(each => each.Spoken.StartsWith(name + ":", StringComparison.Ordinal))
                ?? throw new DriverException($"{agent}'s page has no {name}");

            if (answer is null)
            {
                (row.Turns ? row.TurnCommand : row.PressCommand).Execute(null);
            }
            else
            {
                (row.Choices.FirstOrDefault(each => each.Label == answer) ?? throw new DriverException($"{name} offers no {answer}")).Command!.Execute(null);
            }

            Console.Out.WriteLine($"answered {_screen!.Problem}");
        }

        private async Task<IReadOnlyList<AgentSettingRow>> RowsAsync(string agent)
        {
            var screen = await SettledAsync().ConfigureAwait(true);
            screen.OpenAgent(agent);
            screen.Page?.Tabs.Chosen = AgentTab.Access;
            await PageLookedAsync().ConfigureAwait(true);

            return screen.Page is { Agent.Name: var shown } page && shown == agent ? [.. page.Access.Everything, .. page.Access.Projects, .. page.Access.Outside, .. page.Access.Also, .. page.Access.Own] : throw new DriverException($"Agents lists no {agent}");
        }

        private static void Preview(IEnumerable<string> lines, string problem)
        {
            foreach (var line in lines.SelectMany(shown => shown.Split('\n', StringSplitOptions.RemoveEmptyEntries)))
            {
                Console.Out.WriteLine($"preview {line}");
            }

            if (problem.Length > 0)
            {
                Console.Out.WriteLine($"message {problem}");
            }

            Console.Out.WriteLine("preview end");
        }

        private static string State(McpToolState state) => state switch
        {
            McpToolState.Connected => "connected",
            McpToolState.NotConnected => "connect",
            McpToolState.CannotTell => "cannot-tell",
            _ => "problem",
        };

        /// <summary>Closes the page, as a lock or quitting does.</summary>
        internal void Close()
        {
            _screen?.Dispose();
            _tools?.Dispose();
            _access?.Dispose();
            (_screen, _tools, _access) = (null, null, null);
        }

        public void Dispose() => Close();
    }

    /// <summary>What the window's loop is to the app's pages: what a command leads to runs on one thread, in order.</summary>
    private sealed class CommandLoop : SynchronizationContext
    {
        private readonly Queue<Action> _posted = new();

        internal void Post(Action action)
        {
            lock (_posted)
            {
                _posted.Enqueue(action);
                Monitor.Pulse(_posted);
            }
        }

        public override void Post(SendOrPostCallback d, object? state) => Post(() => d(state));

        /// <summary>Runs what is posted until the command is over; the rest waits for the next.</summary>
        internal void Run(Func<Task> command)
        {
            var before = Current;
            SetSynchronizationContext(this);

            try
            {
                var running = command();
                _ = running.ContinueWith(_ => Post(() => { }), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

                while (!running.IsCompleted)
                {
                    Next()();
                }

                running.GetAwaiter().GetResult();
            }
            finally
            {
                SetSynchronizationContext(before);
            }
        }

        private Action Next()
        {
            lock (_posted)
            {
                while (_posted.Count == 0)
                {
                    Monitor.Wait(_posted);
                }

                return _posted.Dequeue();
            }
        }
    }

    /// <summary>A person in front of the prompt who approves whatever is asked.</summary>
    internal sealed class ApprovingPrompt : IApprovalChannel
    {
        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken)
        {
            Console.Out.WriteLine($"asking {string.Join(", ", question.Ask.Keys.Select(key => key.Title))}");
            Console.Out.WriteLine("approved");
            return ValueTask.FromResult(new CardAnswer(ApprovalAnswer.ApprovedOnce));
        }

        public ValueTask<ToolAnswer> AskAsync(ToolQuestion question, CancellationToken cancellationToken)
        {
            Console.Out.WriteLine($"asking whether {question.Agent} is still theirs");
            Console.Out.WriteLine("approved");
            return ValueTask.FromResult(ToolAnswer.Yes);
        }

        public ValueTask<ApprovalAnswer> AskAsync(TerminalEditPrompt prompt, CancellationToken cancellationToken)
        {
            Console.Out.WriteLine($"edit-asking command={prompt.Command} item={prompt.Item}");
            Console.Out.WriteLine("approved");
            return ValueTask.FromResult(ApprovalAnswer.ApprovedOnce);
        }
    }

    /// <summary>A person in front of the prompt who never answers.</summary>
    internal sealed class HeldPrompt : IApprovalChannel
    {
        public async ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) =>
            new(await HoldAsync($"asking {string.Join(", ", question.Ask.Keys.Select(key => key.Title))}", cancellationToken).ConfigureAwait(false));

        public ValueTask<ApprovalAnswer> AskAsync(TerminalEditPrompt prompt, CancellationToken cancellationToken) =>
            HoldAsync($"edit-asking command={prompt.Command} item={prompt.Item}", cancellationToken);

        public async ValueTask<ToolAnswer> AskAsync(ToolQuestion question, CancellationToken cancellationToken)
        {
            await HoldAsync($"asking whether {question.Agent} is still theirs", cancellationToken).ConfigureAwait(false);
            return ToolAnswer.Unanswered;
        }

        private static async ValueTask<ApprovalAnswer> HoldAsync(string asking, CancellationToken cancellationToken)
        {
            Console.Out.WriteLine(asking);

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Console.Out.WriteLine("withdrawn");
            }

            return ApprovalAnswer.Denied;
        }
    }

    private async Task<int?> HoldOnceAsync(AppAuthority authority, string vault)
    {
        var session = authority.Session;
        using var unlock = Screen(session);

        if (await UnlockAsync(unlock, session, vault).ConfigureAwait(true) is { } refused)
        {
            if (unlock.HasOwner)
            {
                Console.Out.WriteLine($"owner: {unlock.Owner}");
            }

            Report(authority);
            return refused;
        }

        // The app's OpenVaults lists each vault it unlocks in the local account, which a tool connected to All vaults reaches.
        Keypaste.Core.Settings.LocalAccount.Hold(session.Home, vault);

        Console.Out.WriteLine(Report(authority) is AuthorityStatus.Serving serving
            ? $"holding session {serving.Session} as process {serving.Owner.ProcessId} on {serving.Endpoint}"
            : $"holding session {session.SessionId} as process {Environment.ProcessId}, not served");

        return null;
    }

    /// <summary>Prints what the authority says agents meet now.</summary>
    private static AuthorityStatus Report(AppAuthority authority)
    {
        var status = authority.Status;

        Console.Out.WriteLine(status switch
        {
            AuthorityStatus.Serving serving =>
                $"status serving {serving.Session} as process {serving.Owner.ProcessId} on {serving.Endpoint}",
            AuthorityStatus.HeldBy held => $"status held by {held.Owner.Describe()}",
            AuthorityStatus.NotServing notServing => $"status not serving: {notServing.Reason}",
            _ => "status locked",
        });

        return status;
    }

    private UnlockViewModel Screen(AppVaultSession session) => new(session, home, _picker, () => { });

    /// <summary>Chooses the vault and the keyfile and types the password, as the unlock screen is used.</summary>
    /// <returns>Null when the vault opened, or the refusal's exit code.</returns>
    private async Task<int?> UnlockAsync(UnlockViewModel unlock, AppVaultSession session, string vault)
    {
        if (!unlock.Offer(vault))
        {
            return Refused(unlock.Message);
        }

        if (await ChooseKeyfileAsync(unlock).ConfigureAwait(true) is { } refused)
        {
            return refused;
        }

        foreach (var c in _password)
        {
            unlock.Type(c);
        }

        if (!unlock.UnlockCommand.CanExecute(null))
        {
            return Refused("the Unlock button is disabled");
        }

        await unlock.UnlockCommand.ExecuteAsync(null).ConfigureAwait(true);
        return session.IsUnlocked ? null : Refused(unlock.Message);
    }

    /// <summary>Picks the configured keyfile, or clears one the recent list remembered when none is configured.</summary>
    private async Task<int?> ChooseKeyfileAsync(UnlockViewModel unlock)
    {
        if (_keyfile is null)
        {
            if (unlock.HasKeyfile)
            {
                Press(unlock.ClearKeyfileCommand, "Clear keyfile");
            }

            return null;
        }

        _picker.KeyfilePath = _keyfile;
        await PressAsync(unlock.ChooseKeyfileCommand, "Choose keyfile").ConfigureAwait(true);
        return unlock.HasKeyfile ? null : Refused(unlock.Message);
    }

    /// <summary>Chooses the row of a path, which two items of one name need their usernames to tell apart.</summary>
    private static EntryDetailViewModel Select(EntriesViewModel entries, string path, string? username = null)
    {
        entries.Selected = entries.Rows.SingleOrDefault(row => row.Path == path && (username is null || row.Username == username))
            ?? throw new DriverException($"no single '{path}' in the entry list");
        return entries.Detail ?? throw new DriverException($"'{path}' has no detail pane: {entries.Error}");
    }

    private static EntryFieldRow Field(EntryDetailViewModel detail, string name) =>
        detail.Fields.SingleOrDefault(field => field.Name == name)
            ?? throw new DriverException($"the pane lists no field '{name}'");

    /// <summary>Types the new value into a masked field one keystroke at a time, as the control forwards them.</summary>
    private void Type(SecretField field)
    {
        foreach (var c in _newPassword)
        {
            field.Type(c);
        }
    }

    private static void Press(IRelayCommand command, string button)
    {
        if (!command.CanExecute(null))
        {
            throw new DriverException($"the {button} button is disabled");
        }

        // A command that saves works off the window's thread, and the driver, which has no window's thread, waits for it as a person waits for the save.
        if (command is IAsyncRelayCommand saving)
        {
            saving.ExecuteAsync(null).GetAwaiter().GetResult();
            return;
        }

        command.Execute(null);
    }

    private static async Task PressAsync(IAsyncRelayCommand command, string button)
    {
        if (!command.CanExecute(null))
        {
            throw new DriverException($"the {button} button is disabled");
        }

        await command.ExecuteAsync(null).ConfigureAwait(true);
    }

    private static int Did(string? what)
    {
        Console.Out.WriteLine(what ?? "done");
        return 0;
    }

    private static int Refused(string? why)
    {
        Console.Out.WriteLine($"refused: {why}");
        return 1;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private sealed class Picker : IVaultFilePicker
    {
        internal string? NewPath { get; set; }

        internal string? ExportPath { get; set; }

        internal string? KeyfilePath { get; set; }

        internal string? NewKeyfilePath { get; set; }

        public Task<string?> PickExistingAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickNewAsync() => Task.FromResult(NewPath);

        public Task<string?> PickExportDestinationAsync(string suggestedName) => Task.FromResult(ExportPath);

        public Task<string?> PickKeyfileAsync() => Task.FromResult(KeyfilePath);

        public Task<string?> PickNewKeyfileAsync(string suggestedName) => Task.FromResult(NewKeyfilePath);

        public Task<string?> PickDotEnvAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
    }
}

/// <summary>What the app last said in its floating notice, as a person reads it at the window's foot.</summary>
internal sealed class SaidNotice
{
    internal string Last { get; private set; } = string.Empty;

    internal void Tell(string said, ToastTone tone) => Last = said;

    /// <summary>Forgets what was said, so an act that says nothing reads as having said nothing.</summary>
    internal void Clear() => Last = string.Empty;
}
