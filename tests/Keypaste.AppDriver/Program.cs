using System.Collections.Concurrent;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Recent;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;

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
/// <c>hold</c> is the one act that does not exit: it composes the app's <see cref="AppAuthority"/> as
/// launch does, unlocks, prints the session it holds, and then locks or unlocks again on each line
/// read from standard input until it closes, which it answers as the app answers quitting. Each of
/// those prints a <c>status</c> line as the authority reports it.
/// <c>Keypaste.Processes.Tests</c> drives it. With <c>--locked</c> it starts at the
/// unlock screen, as a launch does, and waits for <c>unlock</c>, so
/// <c>SessionLifecycleTests</c> can relaunch after a crash. With <c>--held-prompt</c> a request
/// that needs a person is put in front of one who never answers, printing <c>asking</c> and then
/// <c>withdrawn</c>, so <c>LockBoundaryTests</c> can lock the app with a real request
/// waiting at its session. With <c>--approving-prompt</c> a person approves every request, a shell hook's load and Allow this
/// folder included, printing <c>asking</c> and <c>approved</c>, and declines Seal again, printing <c>seal-asking</c> and
/// <c>denied</c>, since sealing a changed file is the one answer a person gives only after reading it; and the lines <c>edit</c> and <c>delete</c>
/// act on the held vault through the entries screen, so
/// <c>CurrentStateTests</c> can change it between two real requests. With
/// neither, a request is put to the person in the app's own prompt window, as launch does, drawn on
/// a headless display: <c>prompt</c> prints what the window shows, <c>prompt expired</c> when its asker gives up or its time
/// runs out and it stays up saying so, and <c>prompt withdrawn</c> when it comes down, and the lines <c>once</c>, <c>always</c>, <c>allow</c>, <c>deny</c> and <c>close</c> click its buttons through
/// the display's hit-testing or close it, so <c>DesktopApprovalTests</c> can answer a
/// real request as a person would. <c>type</c> types <c>KEYPASTE_DRIVER_NEW_PASSWORD</c> into a value prompt and
/// <c>frame</c> saves the prompt on screen as a PNG, which scripts/demo/capture-demo.py records the demo with.
/// </para>
/// <para>
/// A hold prints a <c>merged</c> line for each merge of another program's save the session makes, the notice's own words
/// included. <c>merge</c> has the app's shell compare the file and merge as its folder watch does, then prints
/// <c>merge end</c>; <c>restore</c> presses Restore on Trash.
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
        "       env-export <vault> <project> <environment> <file>\n" +
        "       env-entry-add <vault> <project> <environment> <entry-path> [--decline]\n" +
        "       env-entry-rm <vault> <project> <environment> <entry-path> [--decline]\n" +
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
        "             prompt: once, always, allow, deny, close, show-prompt, type (KEYPASTE_DRIVER_NEW_PASSWORD into a value prompt),\n" +
        "             frame <png> (the prompt as drawn); activity;\n" +
        "             tools, connect <tool>, connect-remove <tool>, confirm; settings <label>,\n" +
        "             setting <label> mode|values|run <word>, setting <label> see <selector,...>,\n" +
        "             setting <label> row <scope>, setting <label> row-mode <scope> <word>, setting <label> use-vault;\n" +
        "             pairings, unpair <name>, which list Settings › Browser's pairings and press Remove;\n" +
        "             browser-status, browser-on <browser>, browser-off <browser>, which list Settings › Browser's browsers\n" +
        "             and press Turn on or Turn off, set up under the KEYPASTE_DRIVER_BROWSER_ folders)\n" +
        "       launch [--background | --updates]\n" +
        "            (runs the app as keypaste-app does, on a headless display, until standard input closes;\n" +
        "             per line of standard input: press unlock, which presses the asleep unlock screen's Unlock;\n" +
        "             continue; unlock <vault>; copy <title>; lock; crash <text>;\n" +
        "             online, which prints whether the crash sender and the update schedule run; check now, which presses Check now.\n" +
        "             --updates gives the app Core's own updater, as an installed copy has)\n" +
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
        NetworkWatch.StartFromEnvironment();
        IcuFallback.Apply();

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
                ["env-export", var vault, var project, var environment, var file] => await driver.ExportEnvAsync(vault, project, environment, file).ConfigureAwait(true),
                ["env-entry-add", var vault, var project, var environment, var entry] => await driver.AddEnvEntryAsync(vault, project, environment, entry, decline: false).ConfigureAwait(true),
                ["env-entry-add", var vault, var project, var environment, var entry, "--decline"] => await driver.AddEnvEntryAsync(vault, project, environment, entry, decline: true).ConfigureAwait(true),
                ["env-entry-rm", var vault, var project, var environment, var entry] => await driver.RemoveEnvEntryAsync(vault, project, environment, entry, decline: false).ConfigureAwait(true),
                ["env-entry-rm", var vault, var project, var environment, var entry, "--decline"] => await driver.RemoveEnvEntryAsync(vault, project, environment, entry, decline: true).ConfigureAwait(true),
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
                ["launch"] => AppLaunch.Run(KeypasteHome.Resolve(home), []),
                ["launch", "--background"] => AppLaunch.Run(KeypasteHome.Resolve(home), ["--background"]),
                ["launch", "--updates"] => AppLaunch.Run(KeypasteHome.Resolve(home), [], updates: true),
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
                return Refused(entries.Error);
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
                form.GeneratePassword = false;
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

            Press(Field(detail, name).RemoveCommand, "Remove");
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
            return Answer(entries, detail, decline) ?? (entries.Error is not null ? Refused(entries.Error) : Did($"tagged {entry} {tag}"));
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
            return Answer(entries, detail, decline) ?? (entries.Error is not null ? Refused(entries.Error) : Did($"untagged {entry} {tag}"));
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
        return entries.Error is not null ? Refused(entries.Error) : null;
    }

    internal Task<int> AddEnvKeyAsync(string vault, string project, string environment, string key) =>
        WithProjectAsync(vault, project, environment, (screen, open) =>
        {
            // The add row: the name in Name, the value typed into Value, then Save, as a person's keystrokes reach it.
            open.Paste.BeginSet(key);

            foreach (var c in _newPassword)
            {
                open.Paste.NewValue.Type(c);
            }

            Press(open.Paste.SaveNewCommand, "Save");

            if (open.Paste.NewProblem is { } problem)
            {
                open.Paste.CancelNewCommand.Execute(null);
                return Refused(problem);
            }

            // A value the stage holds already, or one other stages read, is shown before it is saved.
            if (open.Paste.IsPreviewing)
            {
                foreach (var row in open.Paste.Rows)
                {
                    Console.Out.WriteLine($"paste: {row.Key} {row.Change}{(row.HasAlso ? $", {row.Also}" : string.Empty)}");
                }

                if (!open.Paste.CanSave)
                {
                    open.Paste.CancelCommand.Execute(null);
                    return Refused(screen.Error ?? string.Join("; ", open.Paste.Rows.Select(row => $"{row.Key} {row.Change}")));
                }

                Press(open.Paste.ConfirmCommand, open.Paste.SaveLabel);
            }

            return screen.Error is not null ? Refused(screen.Error) : Did($"added {key} to {project}/{environment}");
        });

    internal Task<int> ReplaceEnvKeyAsync(string vault, string project, string environment, string key, bool decline) =>
        WithProjectAsync(vault, project, environment, (screen, open) =>
        {
            Press(Variable(open, key).ReplaceCommand, "Replace");
            Console.Out.WriteLine($"asked: {open.ReplacePrompt}");

            if (decline)
            {
                Press(open.CancelReplaceCommand, "Cancel");
                return Did("declined");
            }

            Type(open.ReplacementValue);
            Press(open.ConfirmReplaceCommand, "Replace");
            return open.IsReplacing || screen.Error is not null ? Refused(screen.Error) : Did($"replaced {key} in {project}/{environment}");
        });

    internal Task<int> ExportEnvAsync(string vault, string project, string environment, string file) =>
        WithProjectAsync(vault, project, environment, (screen, open) =>
        {
            var said = open.Copy.ExportReferencesToAsync(Path.GetFullPath(file), replace: true).GetAwaiter().GetResult();
            return said.StartsWith("Wrote", StringComparison.Ordinal) ? Did(said) : Refused(said);
        });

    internal Task<int> AddEnvEntryAsync(string vault, string project, string environment, string entry, bool decline) =>
        WithProjectAsync(vault, project, environment, (screen, open) =>
        {
            Press(Listed(open, environment).AddEntry, "Add item");
            open.EntryFilter = entry;
            open.ChosenEntry = open.EntryCandidates.SingleOrDefault(candidate => candidate.Display == entry)
                ?? throw new DriverException($"'{entry}' is not offered to add to {project}/{environment}");
            return AnswerTagChange(screen, open, decline) ?? Did($"added {entry} to {project}/{environment}");
        });

    internal Task<int> RemoveEnvEntryAsync(string vault, string project, string environment, string entry, bool decline) =>
        WithProjectAsync(vault, project, environment, (screen, open) =>
        {
            var member = Listed(open, environment).Members.SingleOrDefault(row => row.Display == entry)
                ?? throw new DriverException($"'{entry}' is not listed in {project}/{environment}");
            Press(member.Remove, "Remove");
            return AnswerTagChange(screen, open, decline) ?? Did($"removed {entry} from {project}/{environment}");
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
                Console.Out.WriteLine($"project {open.DisplayName}{(open.Folder.Folder is { } folder ? $" lives in {folder}" : string.Empty)}");

                foreach (var environment in open.Environments)
                {
                    foreach (var member in environment.Members)
                    {
                        Console.Out.WriteLine($"entry {open.DisplayName}/{environment.DisplayName}: {member.Display} holds {member.KeysText}{(member.HasAlso ? $", {member.AlsoText}" : string.Empty)}");
                    }
                }

                foreach (var row in open.Rows)
                {
                    foreach (var cell in row.Cells.Where(cell => cell.Sources.Count > 0))
                    {
                        Console.Out.WriteLine($"value {open.DisplayName}/{cell.Profile} {row.DisplayKey}: {cell.FullSourceNote}");
                    }
                }
            }

            return 0;
        });

    private static EnvEnvironmentEntries Listed(EnvProjectViewModel open, string environment) =>
        open.Environments.SingleOrDefault(listed => listed.Name == environment)
            ?? throw new DriverException($"{open.Name} lists no environment '{environment}'");

    /// <summary>Prints what a tag change on the Projects screen says it reaches, then confirms or cancels it.</summary>
    private static int? AnswerTagChange(EnvSetsViewModel screen, EnvProjectViewModel open, bool decline)
    {
        if (!open.IsConfirmingTagChange)
        {
            return Refused(screen.Error ?? "nothing was asked");
        }

        foreach (var line in open.TagChangeLines)
        {
            Console.Out.WriteLine($"asked: {line}");
        }

        if (decline)
        {
            Press(open.CancelTagChangeCommand, "Cancel");
            return Did("declined");
        }

        Press(open.ConfirmTagChangeCommand, open.TagChangeAction);
        return open.IsConfirmingTagChange || screen.Error is not null ? Refused(screen.Error) : null;
    }

    internal Task<int> RemoveEnvKeyAsync(string vault, string project, string environment, string key) =>
        WithProjectAsync(vault, project, environment, (screen, open) =>
        {
            Press(Variable(open, key).RemoveCommand, "Remove");
            Press(open.ConfirmRemoveCommand, "Remove");
            return open.IsRemoving || screen.Error is not null ? Refused(screen.Error) : Did($"removed {key} from {project}/{environment}");
        });

    internal Task<int> ImportEnvAsync(string vault, string project, string environment, string file) =>
        WithProjectAsync(vault, project, environment, (screen, open) =>
        {
            open.Folder.ReviewFile(Path.GetFullPath(file));

            if (!open.Folder.IsReviewingMove || open.Folder.HasMoveRefusal)
            {
                var refusal = screen.Error ?? open.Folder.MoveRefusal;
                open.Folder.CancelMoveCommand.Execute(null);
                return Refused(refusal);
            }

            foreach (var row in open.Folder.MoveRows)
            {
                Console.Out.WriteLine($"previewed: {row.Key}  {row.Change}");
            }

            // Import and keep the file: the driver's file stays where the script left it.
            Press(open.Folder.ImportKeepCommand, "Import and keep the file");
            return screen.Error is not null ? Refused(screen.Error) : Did($"imported {file} into {project}/{environment}");
        });

    private static EnvVariableRow Variable(EnvProjectViewModel open, string key) =>
        open.Variables.SingleOrDefault(row => row.Key == key)
            ?? throw new DriverException($"no single '{key}' in {open.Name}/{open.SelectedProfile}");

    /// <summary>Unlocks the vault and opens one environment of a project on the Projects screen.</summary>
    private Task<int> WithProjectAsync(string vault, string project, string environment, Func<EnvSetsViewModel, EnvProjectViewModel, int> act) =>
        WithProjectsAsync(vault, screen =>
        {
            screen.OpenCommand.Execute(project);

            var open = screen.OpenProject ?? throw new DriverException($"'{project}' did not open: {screen.Error}");
            open.SelectedProfile = environment;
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
        using var screen = new EnvSetsViewModel(session, countdown, _picker);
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
            : Refused(entries.Error);
    }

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
            VaultMergeSaveOutcome.Saved => $"merged saved: {MergeNotice.Saved(vault, merged)}",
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
            screen: screen?.Shared);
#pragma warning restore CA2000
        using var agents = new AgentsScreen(this, authority);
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
                    await agents.ToolsAsync().ConfigureAwait(true);
                    break;

                case ["connect", var tool]:
                    await agents.ConnectAsync(tool).ConfigureAwait(true);
                    break;

                case ["connect-remove", var tool]:
                    await agents.DisconnectAsync(tool).ConfigureAwait(true);
                    break;

                case ["confirm"]:
                    await agents.ConfirmAsync().ConfigureAwait(true);
                    break;

                case ["settings", var label]:
                    await agents.ShowSettingsAsync(label).ConfigureAwait(true);
                    break;

                case ["setting", var label, .. var change]:
                    await agents.ChangeAsync(label, change).ConfigureAwait(true);
                    break;

                case ["type"]:
                    await (screen ?? throw new DriverException("type needs the app's own prompt"))
                        .TypeAsync(_newPassword).ConfigureAwait(true);
                    break;

                case ["frame", var path]:
                    await (screen ?? throw new DriverException("frame needs the app's own prompt"))
                        .SaveFrameAsync(path).ConfigureAwait(true);
                    break;

                case [("once" or "always" or "allow" or "deny" or "close") and var answer]:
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

    /// <summary>Prints what Agents shows, read by its own view model from the authority and the audit file.</summary>
    private void Activity(AppAuthority authority)
    {
        using var model = OpenActivity(authority);

        if (model.IsUnavailable)
        {
            Console.Out.WriteLine($"unavailable {model.Unavailable}");
        }

        foreach (var row in model.Waiting)
        {
            Console.Out.WriteLine($"waiting n={row.Number} {Describe(row)}");
        }

        // What Security › Activity log draws, read by that screen's own view model, which shows the whole file.
        var history = new LogViewModel(home);

        if (history.HasMessage)
        {
            Console.Out.WriteLine($"history-message {history.Message}");
        }

        foreach (var row in history.Rows)
        {
            Console.Out.WriteLine($"history {row.RowName}");
        }

        Console.Out.WriteLine("activity end");
    }

    /// <summary>Presses Show the prompt on Agents, on the prompt's display thread, as the person's click does.</summary>
    private void ShowPrompt(AppAuthority authority)
    {
        using var model = OpenActivity(authority);
        Press(model.ShowPromptCommand, "Show the prompt");
    }

    // Its ticks are posted nowhere and it looks for no tools: each command reads once, and a timer thread
    // must not rewrite the lists while they are printed.
    private AgentActivityViewModel OpenActivity(AppAuthority authority) => new(authority, home, TimeProvider.System, _ => { });

    // The screen a person keeps open: its ticks and what a look finds are posted to a queue this driver
    // applies before each command, as the window's loop would, and it looks for the tools on this machine.
    private AgentActivityViewModel OpenAgents(AppAuthority authority, Action<Action> post) =>
        new(authority, home, TimeProvider.System, post, ClientConnector.ForThisProcess(), toast: _said.Tell);

    /// <summary>
    /// The Agents screen, kept open across lines as the screen stays open and closed by a lock as the shell
    /// closes it: the AI tools it finds on this machine, a tool's Connect pane and an agent's settings.
    /// </summary>
    /// <remarks>
    /// Connecting uses the programs the app would: each tool's own command on PATH, and the
    /// <c>keypaste mcp</c> the app finds. What the pane says is printed as it changes, so the check can be
    /// started on one line and its prompt answered on the next. A change to an agent's settings is made the
    /// same way, so the confirmation it opens can be answered on the next line.
    /// </remarks>
    private sealed class AgentsScreen(Driver driver, AppAuthority authority) : IDisposable
    {
        private readonly ConcurrentQueue<Action> _posted = new();
        private AgentActivityViewModel? _screen;
        private ConnectClientViewModel? _watched;

        /// <summary>Waits for the look in progress and applies what the screen posted, as its window's loop would.</summary>
        private async Task<AgentActivityViewModel> SettledAsync()
        {
            var screen = _screen ??= driver.OpenAgents(authority, _posted.Enqueue);
            await screen.Looking.ConfigureAwait(true);

            while (_posted.TryDequeue(out var posted))
            {
                posted();
            }

            return screen;
        }

        /// <summary>Prints each row once the look has finished: a found tool by its id and state, any other by its key.</summary>
        internal async Task ToolsAsync()
        {
            var screen = await SettledAsync().ConfigureAwait(true);

            foreach (var row in screen.Rows)
            {
                Console.Out.WriteLine(row is { Tool: not null, Presence: { } presence }
                    ? $"tool id={row.Key} state={State(presence.State)}"
                    : $"agent key={row.Key}");
            }

            Console.Out.WriteLine("tools end");
        }

        /// <summary>Presses a tool's Connect, or Repair where its entry differs from what Connect writes, and prints the plan.</summary>
        internal async Task ConnectAsync(string tool)
        {
            var screen = await SettledAsync().ConfigureAwait(true);
            var row = Row(screen, tool);

            if (screen.ConnectCommand.CanExecute(row))
            {
                screen.ConnectCommand.Execute(row);
            }
            else if (screen.RepairCommand.CanExecute(row))
            {
                screen.RepairCommand.Execute(row);
            }
            else
            {
                throw new DriverException($"{tool}'s row offers no Connect");
            }

            await ShownAsync(screen).ConfigureAwait(true);
        }

        /// <summary>Opens a tool's Settings, presses Disconnect, and prints the plan.</summary>
        internal async Task DisconnectAsync(string tool)
        {
            var screen = await SettledAsync().ConfigureAwait(true);
            var row = Row(screen, tool);
            row.IsOpen = true;

            if (!screen.DisconnectCommand.CanExecute(row))
            {
                throw new DriverException($"{tool}'s Settings offer no Disconnect");
            }

            screen.DisconnectCommand.Execute(row);
            await ShownAsync(screen).ConfigureAwait(true);
        }

        /// <summary>Presses the action, prints what it did, and once connected the check's one line.</summary>
        internal async Task ConfirmAsync()
        {
            var model = await PaneAsync().ConfigureAwait(true);
            await PressAsync(model.ConfirmCommand, model.Title).ConfigureAwait(true);
            Console.Out.WriteLine($"message {model.Message}");
            await model.Checking.ConfigureAwait(true);
            Console.Out.WriteLine("check end");
        }

        /// <summary>Opens a row's Settings, as pressing its disclosure does, and prints what they hold.</summary>
        internal async Task ShowSettingsAsync(string label)
        {
            var settings = await SettingsAsync(label).ConfigureAwait(true);
            settings.Refresh();

            Console.Out.WriteLine(
                $"settings agent={settings.Agent} run={settings.RunChoices.FirstOrDefault(choice => choice.IsChosen)?.Word ?? "none"}" +
                (settings.HasProblem ? $" problem={settings.Problem}" : string.Empty));
        }

        /// <summary>Starts one change on a row's settings and returns; <c>setting-done</c> and what the panel then says follow once it has its answer.</summary>
        internal async Task ChangeAsync(string label, string[] change)
        {
            var settings = await SettingsAsync(label).ConfigureAwait(true);

            if (change is not ["run", var word])
            {
                throw new DriverException($"setting does not understand '{string.Join(' ', change)}'");
            }

            driver._said.Clear();
            settings.ChooseCommand.Execute(settings.RunChoices.FirstOrDefault(choice => string.Equals(choice.Word, word, StringComparison.Ordinal))
                ?? throw new DriverException($"the settings offer no run {word}"));
            Console.Out.WriteLine($"setting-done {driver._said.Last}");
        }

        /// <summary>The settings open on a row, opened from its disclosure if they are not.</summary>
        private async Task<AgentSettingsViewModel> SettingsAsync(string label)
        {
            var screen = await SettledAsync().ConfigureAwait(true);

            if (screen.Rows.FirstOrDefault(row => string.Equals(row.Label, label, StringComparison.Ordinal)) is { Settings: { } open })
            {
                return open;
            }

            // Read again, as the screen does each second, so an agent that asked since it opened has its row.
            screen.Refresh();
            var row = screen.Rows.FirstOrDefault(row => string.Equals(row.Label, label, StringComparison.Ordinal))
                ?? throw new DriverException($"Agents shows no row for {label}");

            if (!row.HasSettings)
            {
                throw new DriverException($"{label}'s row has no settings");
            }

            row.IsOpen = true;
            return row.Settings ?? throw new DriverException($"{label}'s settings did not open");
        }

        private static AgentRow Row(AgentActivityViewModel screen, string key) =>
            screen.Rows.FirstOrDefault(row => string.Equals(row.Key, key, StringComparison.Ordinal))
                ?? throw new DriverException($"Agents shows no row for {key}");

        private static string State(McpToolState state) => state switch
        {
            McpToolState.Connected => "connected",
            McpToolState.NotConnected => "connect",
            McpToolState.CannotTell => "cannot-tell",
            _ => "problem",
        };

        /// <summary>The pane open on the screen, watched so what it says is printed as it changes.</summary>
        private async Task<ConnectClientViewModel> PaneAsync()
        {
            var screen = await SettledAsync().ConfigureAwait(true);
            var pane = screen.Connection ?? throw new DriverException("no Connect pane is open");

            if (!ReferenceEquals(pane, _watched))
            {
                _watched = pane;
                pane.PropertyChanged += (_, changed) => Print(pane, changed.PropertyName);
            }

            return pane;
        }

        /// <summary>Waits for the pane just opened to compose its plan, then prints it.</summary>
        private async Task ShownAsync(AgentActivityViewModel screen)
        {
            await screen.Opening.ConfigureAwait(true);
            var model = await PaneAsync().ConfigureAwait(true);

            foreach (var line in model.Preview.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                Console.Out.WriteLine($"preview {line}");
            }

            if (model.HasMessage)
            {
                Console.Out.WriteLine($"message {model.Message}");
            }

            Console.Out.WriteLine("preview end");
        }

        /// <summary>Closes the screen, as a lock or quitting does.</summary>
        internal void Close()
        {
            _screen?.Dispose();
            _screen = null;
            _watched = null;
        }

        public void Dispose() => Close();

        private static void Print(ConnectClientViewModel model, string? property)
        {
            switch (property)
            {
                case nameof(ConnectClientViewModel.CheckMessage) when model.HasCheckMessage:
                    Console.Out.WriteLine($"check {model.CheckMessage}");
                    break;
            }
        }
    }

    private static string Describe(ActivityRow row) =>
        $"client={row.Client} label={row.Label} entry={row.Entry} field={row.Field} left={row.Left}";

    /// <summary>A person in front of the prompt who approves whatever is asked.</summary>
    internal sealed class ApprovingPrompt : IApprovalChannel
    {
        public ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
        {
            Console.Out.WriteLine($"asking {prompt.Entry}");
            Console.Out.WriteLine("approved");
            return ValueTask.FromResult(ApprovalAnswer.ApprovedOnce);
        }

        public ValueTask<ApprovalAnswer> AskAsync(TerminalEditPrompt prompt, CancellationToken cancellationToken)
        {
            Console.Out.WriteLine($"edit-asking command={prompt.Command} item={prompt.Item}");
            Console.Out.WriteLine("approved");
            return ValueTask.FromResult(ApprovalAnswer.ApprovedOnce);
        }

        public ValueTask<ApprovalAnswer> AskAsync(ShellLoadPrompt prompt, CancellationToken cancellationToken)
        {
            Console.Out.WriteLine($"shell-asking project={prompt.Project} stage={prompt.Stage} shell={prompt.Shell}");
            Console.Out.WriteLine("approved");
            return ValueTask.FromResult(ApprovalAnswer.ApprovedOnce);
        }

        public ValueTask<ApprovalAnswer> AskAsync(FolderAllowPrompt prompt, CancellationToken cancellationToken)
        {
            Console.Out.WriteLine($"folder-asking project={prompt.Project} folder={prompt.Folder}");
            Console.Out.WriteLine("approved");
            return ValueTask.FromResult(ApprovalAnswer.ApprovedOnce);
        }

        public ValueTask<ApprovalAnswer> AskAsync(FileSealPrompt prompt, CancellationToken cancellationToken)
        {
            Console.Out.WriteLine($"seal-asking project={prompt.Project} folder={prompt.Folder}");
            Console.Out.WriteLine("denied");
            return ValueTask.FromResult(ApprovalAnswer.Denied);
        }
    }

    /// <summary>A person in front of the prompt who never answers.</summary>
    internal sealed class HeldPrompt : IApprovalChannel
    {
        public ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken) =>
            HoldAsync($"asking {prompt.Entry}", cancellationToken);

        public ValueTask<ApprovalAnswer> AskAsync(TerminalEditPrompt prompt, CancellationToken cancellationToken) =>
            HoldAsync($"edit-asking command={prompt.Command} item={prompt.Item}", cancellationToken);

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
