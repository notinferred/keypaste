using System.Globalization;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The drawn states the app renders from each drawing's own sample: one seeder fills a vault with the state's sidebar, list, item,
/// fields and Details, opens it in the main window, and shows what the sample marks (the item selected, a field hovered or being
/// edited, a search typed, the access strip), so a comparison differs only where the app differs.
/// </summary>
/// <remarks>
/// A state is drawn only when everything its drawing shows is in its sample and the seeder can give it: the main window on All items
/// with one listed item open or a completed import. Every other listed state is missing, with the reason, and never stands in another frame.
/// </remarks>
internal static partial class ScreenDrawing
{
    // The design's clock, a Sunday morning, and the day items were created unless a Details row says otherwise.
    private static readonly DateTimeOffset _sampleNow = new(2026, 12, 13, 9, 41, 0, TimeSpan.Zero);

    // How long after the design's clock the window is drawn: the shell reads the agents' state on its status tick.
    private static readonly TimeSpan _shownAfter = TimeSpan.FromSeconds(1);

    private static readonly DateTime _sampleCreated = new(2026, 11, 3, 10, 0, 0, DateTimeKind.Utc);

    // The pages whose states the seeder shows from their samples: the main window, and the item pane's pages, its login item, same-named
    // items, its field types and Edit.
    private static readonly HashSet<string> _seededPages = new(StringComparer.Ordinal)
    {
        "states/main-window.html",
        "app-additions-2026-12-17/screens/A10-login-item.html",
        "app-additions-2026-12-17/screens/A11-same-name.html",
        "app-additions-2026-12-17/screens/A13-search.html",
        "app-additions-2026-12-17/screens/A14-search-filter.html",
        "app-additions-2026-12-17/screens/A15-saved-search-editor.html",
        "final-2026-12-13/screens/401-empty-vault.html",
        "final-2026-12-13/screens/403-search-no-results.html",
        "final-2026-12-13/screens/410-narrow-1100.html",
        "final-2026-12-13/screens/201-share-sheet.html",
        "final-2026-12-13/screens/203-receive-share.html",
        "final-2026-12-13/screens/204-import-sheet.html",
        "final-2026-12-13/screens/209-generator.html",
        "final-2026-12-13/screens/212-update-ready.html",
        "app-additions-2026-12-17/screens/A16-generator-passphrase-advanced.html",
        "app-additions-2026-12-17/screens/A17-generator-history.html",
        "app-additions-2026-12-17/screens/A18-new-item-suggestions.html",
        "final-2026-12-13/screens/310-menu-new.html",
        "final-2026-12-13/screens/412-all-kinds-menu.html",
        "final-2026-12-13/screens/311-menu-item-more.html",
        "final-2026-12-13/screens/312-move-popover.html",
        "final-2026-12-13/screens/313-delete-undo.html",
        "final-2026-12-13/screens/413-recent-menu.html",
        "final-2026-12-13/screens/414-key-hints.html",
        "final-2026-12-13/screens/415-vault-switcher.html",
        "final-2026-12-13/screens/423-field-deleted-undo.html",
        "final-2026-12-13/screens/424-copied-countdown.html",
        "app-additions-2026-12-17/screens/A12-list-sections.html",
        "app-additions-2026-12-17/screens/A19-title-file-status.html",
        "app-additions-2026-12-17/screens/A22-hardware-key-save.html",
        "app-additions-2026-12-17/screens/A21-drop-targets.html",
        "app-additions-2026-12-17/screens/A20-notices-after-event.html",
        "app-additions-2026-12-17/screens/A75-field-note-open.html",
        "app-additions-2026-12-17/screens/A60-share-account-errors.html",
        "app-additions-2026-12-17/screens/A61-receive-share-warnings.html",
        "app-additions-2026-12-17/screens/A62-import-keepass.html",
        "final-2026-12-13/screens/205-import-review.html",
        "app-additions-2026-12-17/screens/A36-uninstall-unfinished.html",
        "app-additions-2026-12-19/screens/A76-item-edit.html",
        "app-additions-2026-12-19/screens/A77-item-more-menu.html",
        "app-additions-2026-12-19/screens/A78-details-marks.html",
        "app-additions-2026-12-19/screens/A79-move-no-folder.html",
        "app-additions-2026-12-19/screens/A80-site-icons.html",
        "app-additions-2026-12-19/screens/A81-one-time-code-copied.html",
        "app-additions-2026-12-19/screens/A82-search-field.html",
    };

    // The final pass's field pages, one state each, which the item pane shows.
    private static readonly System.Text.RegularExpressions.Regex _fieldPages = new(@"^final-2026-12-13/screens/11(0[1-7]|1[0-7])[a-z]?-");

    // What a drawing shows beyond its sample, which the seeder can't give yet: an ask, a review or a toast that only an action brings up.
    private static readonly Dictionary<string, string> _beyondSample = new(StringComparer.Ordinal)
    {
        ["408-loading"] = "the app opens a vault on the lock screen and shows the window once it is open, so it draws no place while it loads",
        ["142-migration"] = "the sample omits the folder results, and the app opens their summary in a separate window with Done",
        ["1103-add-field-sheet"] = "the Add field sheet isn't in the sample",
    };

    // The Details rows the seeder writes: where the item is, its marks, the agents that used it, its projects and its times.
    private static readonly HashSet<string> _seededTables = new(StringComparer.Ordinal)
    {
        "Location", Keypaste.Desktop.Resources.Strings.SecurityChecks, Keypaste.Desktop.Resources.Strings.BrowserFill, "Agents", "Projects", "Created", "Changed",
    };

    // The field types whose values the sample can't give, by the app's own name for each: a key, a certificate, a code's setup or a passkey.
    private static readonly HashSet<string> _specialFields = new(StringComparer.Ordinal) { "Private key", "Certificate", "One-time code", "Passkey" };

    // The sidebar's places that are neither a project nor a folder, in the app's own words.
    private static readonly HashSet<string> _fixedPlaces = new(StringComparer.Ordinal) { "All items", "Favorites", "Trash", "Security", "Agents", "Settings" };

    // A weak password for each of Security's findings, on older items.
    private static readonly string[] _weakPasswords = ["sunshine", "letmein", "dragon", "monkey", "qwerty", "iloveyou", "princess", "football", "baseball"];

    /// <summary>Draws every listed state the seeder can show, each under its ID, and gives the rest with the reason each is missing.</summary>
    /// <param name="list">The list of drawn states, <c>design/states.json</c>.</param>
    /// <param name="output">The folder the frames go to.</param>
    /// <param name="width">The window's width; the drawings' own unless a check draws them narrower.</param>
    /// <param name="scaling">The window's render scaling, 2 for a check at twice the pixels.</param>
    /// <param name="check">What a check does with each state's window once it is drawn, or null.</param>
    /// <param name="failures">Takes each state whose drawing went wrong, so the rest are still drawn; null to stop at the first.</param>
    internal static IReadOnlyDictionary<string, string> DrawSeededStates(string list, string output, int width = _width, double scaling = 1, Action<Window, string>? check = null, IDictionary<string, string>? failures = null) =>
        DrawSamples(DrawnSample.Read(list), output, width, scaling, check, failures);

    internal static IReadOnlyDictionary<string, string> DrawSamples(
        IEnumerable<(string Id, string File, DrawnSample? Sample)> states,
        string output,
        int width,
        double scaling,
        Action<Window, string>? check,
        IDictionary<string, string>? failures = null)
    {
        Dictionary<string, string> missing = new(StringComparer.Ordinal);

        foreach (var (id, file, drawn) in states)
        {
            var steps = _steps.GetValueOrDefault(id);
            var sample = drawn is not null && steps?.Sample is { } complete ? complete(drawn) : drawn;

            if (steps is null && Unseeded(id, file, sample) is { } reason)
            {
                missing[id] = reason;
            }
            else
            {
                try
                {
                    if (IsCards(sample))
                    {
                        DrawCardsSeeded(id, sample!, output, scaling, check);
                    }
                    else if (IsRemovalOverLock(sample))
                    {
                        DrawRemovalOverLock(id, output, width, scaling, check);
                    }
                    else if (IsAgents(sample))
                    {
                        DrawAgentsSeeded(id, sample!, output, width, scaling, check);
                    }
                    else if (IsSecurity(sample))
                    {
                        DrawSecuritySeeded(id, sample!, output, width, scaling, check);
                    }
                    else if (IsNewProject(file, sample))
                    {
                        DrawNewProjectSeeded(id, sample!, output, width, scaling, check);
                    }
                    else if (IsTrash(sample))
                    {
                        DrawTrashSeeded(id, sample!, output, width, scaling, check);
                    }
                    else if (SectionOf(sample) is { } section)
                    {
                        DrawPlaceSeeded(id, sample!, section, output, width, scaling, check);
                    }
                    else if (steps?.System is { } system)
                    {
                        DrawAs(system, () => DrawSeeded(id, sample!, output, width, scaling, check));
                    }
                    else
                    {
                        DrawSeeded(id, sample!, output, width, scaling, check);
                    }
                }
                catch (UnseededException unseeded)
                {
                    missing[id] = unseeded.Message;
                }
                catch (Exception failure) when (failures is not null && failure is not OutOfMemoryException)
                {
                    failures[id] = failure.Message;
                    // A picture an earlier run left would stand in for the one that failed.
                    File.Delete(Path.Combine(output, id + ".png"));
                }
                catch (Exception failure) when (failure is not OutOfMemoryException)
                {
                    throw new InvalidOperationException($"{id}: {failure.Message}", failure);
                }
            }
        }

        return missing;
    }

    /// <summary>Why the seeder can't show a state from its sample, or null when it can.</summary>
    private static string? Unseeded(string id, string file, DrawnSample? sample)
    {
        if (IsCards(sample))
        {
            return CardsUnseeded(sample!);
        }

        if (IsAgents(sample))
        {
            return AgentsUnseeded(sample!);
        }

        if (IsRemovalOverLock(sample))
        {
            return null;
        }

        if (IsSecurity(sample))
        {
            return SecurityUnseeded(id, sample!);
        }

        if (file == _newProjectPage)
        {
            return NewProjectUnseeded(file, sample);
        }

        if (IsProjects(file, sample))
        {
            return "it draws a project's list of environments, which the table replaced";
        }

        if (IsTrash(sample))
        {
            return null;
        }

        if (SectionOf(sample) is not null)
        {
            return PlaceUnseeded(id, sample!);
        }

        if (_beyondSample.TryGetValue(id, out var beyond))
        {
            return beyond;
        }

        if (!_seededPages.Contains(file) && !_fieldPages.IsMatch(file))
        {
            return $"the seeder doesn't show {file}'s states yet";
        }

        // A new vault's list and item pane are both empty, so there is nothing to seed but its places.
        if (IsEmptyVault(sample))
        {
            return null;
        }

        if (sample?.List?.Rows is not { Count: > 0 } rows || (sample.Item is null && !ImportCompleted(sample)))
        {
            return "its sample has no list or open item to seed";
        }

        if (sample.Sidebar?.FirstOrDefault(place => place.Selected) is { Place: not "All items" } place)
        {
            return string.IsNullOrEmpty(place.Place) ? "the icon rail has no matching named sidebar" : $"the seeder opens All items, and this state's list is {place.Place}";
        }

        var adding = NewItemOf(sample) is not null;

        if (!adding && sample.Item is { } item && !rows.Any(row => row.Selected || Title(row) == item.Title))
        {
            return "its open item isn't in the list, as a new item's isn't";
        }

        if (sample.Scope is { } scope)
        {
            return $"its search looks in {scope}, a choice the seeder's one vault on All items doesn't offer";
        }

        if (sample.Sheet is { Conditions: null } sheet && SheetOf(sample) is null && sheet.Title != Keypaste.Desktop.Resources.Strings.GeneratorHistory && sheet.Title != Keypaste.Desktop.Resources.Strings.TouchYourYubiKey)
        {
            return $"its sheet \"{sheet.Title}\" isn't a saved search's, the one sheet the seeder opens";
        }

        if (sample.Tables?.Any(row => row.StartsWith("Generated ", StringComparison.Ordinal)) == true)
        {
            return "its Generated passwords come from the generator's history, which the sample doesn't record";
        }

        // A row whose first cell is the fixed dots is a kept value in the generator history's sheet, seeded from the sample's kept values.
        // A sheet the seeder opens sets its own rows, which follow the open item's Details.
        if (SheetOf(sample) is null && sample.Tables?.Select(row => row.Split(" | ", 2)[0]).FirstOrDefault(name => !_seededTables.Contains(name) && !name.All(character => character == '•')) is { } table)
        {
            return $"its Details row \"{table}\" isn't one the seeder writes";
        }

        // A new item's rows are its form's, which take no stored value. The item's own one-time code drawn as its code is seeded with a setup key
        // that gives that code.
        return !adding && sample.Fields?.FirstOrDefault(field => _specialFields.Contains(field.Name) && !IsDrawnCode(field)) is { } special
            ? $"its {special.Name} field needs a value of that type, which the sample doesn't give"
            : null;
    }

    private static bool IsEmptyVault(DrawnSample? sample) => sample is { List: { Count: "0", Rows: [] }, Item: null };

    // The item's own one-time code, drawn as the code it shows.
    private static bool IsDrawnCode(DrawnField field) =>
        field.Name == Keypaste.Desktop.Resources.Strings.TOTP && field.Value is { } code && Keypaste.Core.Totp.TotpSetup.LooksLikeACode(code.Replace(" ", string.Empty, StringComparison.Ordinal));

    /// <summary>
    /// A setup key whose code at the design's clock, as the window first shows it, is <paramref name="code"/>: keys tried in turn, since no key
    /// can be worked back from a code, about a million for six digits.
    /// </summary>
    private static string SetupGiving(string code)
    {
        var digits = code.Replace(" ", string.Empty, StringComparison.Ordinal);
        var wanted = int.Parse(digits, CultureInfo.InvariantCulture);
        var modulus = (int)Math.Pow(10, digits.Length);
        Span<byte> step = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(step, (_sampleNow + _shownAfter).ToUnixTimeSeconds() / 30);
        var key = new byte[10];
        Span<byte> hash = stackalloc byte[20];

        for (long tried = 0; ; tried++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(key, tried);
#pragma warning disable CA5350 // RFC 6238's default, which the drawn code is computed with; this is test data, not protection.
            System.Security.Cryptography.HMACSHA1.HashData(key, step, hash);
#pragma warning restore CA5350
            var offset = hash[19] & 0x0F;
            var value = ((hash[offset] & 0x7F) << 24 | hash[offset + 1] << 16 | hash[offset + 2] << 8 | hash[offset + 3]) % modulus;

            if (value == wanted)
            {
                return Base32(key);
            }
        }
    }

    // RFC 4648's base32, as a setup key is written.
    private static string Base32(byte[] bytes)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var text = new System.Text.StringBuilder();
        int buffer = 0, bits = 0;

        foreach (var octet in bytes)
        {
            buffer = (buffer << 8) | octet;
            bits += 8;

            while (bits >= 5)
            {
                text.Append(alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        return bits > 0 ? text.Append(alphabet[(buffer << (5 - bits)) & 31]).ToString() : text.ToString();
    }

    // The kind of item a state draws being made in place, by its header's Cancel and Save and the kind's name under its title; else null.
    private static ItemTemplate? NewItemOf(DrawnSample? sample) =>
        sample?.Item is { Actions: [var cancel, var save], Sub: { } kind } && cancel == Keypaste.Desktop.Resources.Strings.Cancel && save == Keypaste.Desktop.Resources.Strings.Save
            ? TemplateChoice.All.FirstOrDefault(choice => choice.Label == kind)?.Template
            : null;

    /// <summary>
    /// Fills a new item's form with the values its drawing shows: each row's value by the app's own name for the row, skipping a row that shows
    /// only its placeholder or the words a row says in a value's place (Add setup key…, Built from the fields above.); a hidden one takes a
    /// value of its own, and a connection string drawn in the clear is pasted, as a person fills it.
    /// </summary>
    private static void FillNewItem(NewItemViewModel form, DrawnSample sample, FakeClipboard clipboard)
    {
        foreach (var field in sample.Fields ?? [])
        {
            // A row being typed is typed once the window shows it, so its suggestions open as a person's typing opens them.
            if (field.Editing || field.Placeholder || field.Value is not { Length: > 0 } value || value == Keypaste.Desktop.Resources.Strings.AddSetupKey || value == Keypaste.Desktop.Resources.Strings.BuiltFromTheFields)
            {
                continue;
            }

            switch (field.Name)
            {
                case var name when name == form.SelectedTemplate?.UsernameLabel:
                    form.Username = value;
                    break;
                case "Password":
                    form.Password.Load($"demo-password-{value.Length}");
                    break;
                case "Website":
                    form.Url = value;
                    break;
                case "Notes":
                    form.Notes = value;
                    break;
                case "Host":
                    form.Host = value;
                    break;
                case "Engine":
                    form.Engine = Keypaste.Core.DatabaseEngines.All.First(engine => engine.ToString() == value);
                    break;
                case "Connection string" when field.Hidden:
                    form.ConnectionString.Load("demo-connection-string");
                    break;
                case "Connection string":
                    clipboard.Plant(value);
                    form.ConnectionString.Paste().Finish();
                    break;
                default:
                    form.CustomFields.First(custom => custom.Name == field.Name).Value = value;
                    break;
            }
        }
    }

    // A row's item title: a row drawn with a second line holds it after the name, as the list tells same-named items apart.
    private static string Title(DrawnRow row) =>
        row.Sub is { Length: > 0 } sub && row.Name.EndsWith(" " + sub, StringComparison.Ordinal) ? row.Name[..^(sub.Length + 1)] : row.Name;

    // A listed item's folder where an open menu says it, "staging-environment in imports" as the search's menu words it; else No folder.
    private static string DrawnFolder(DrawnSample sample, string title, IReadOnlyList<DrawnPlace> folders) =>
        folders.FirstOrDefault(folder => sample.Menus?.Any(menu => menu.Contains(title + " " + Keypaste.Desktop.Resources.UseText.InFolder(folder.Place))) == true)?.Place ?? string.Empty;

    // The open item's folder, from its Details' Location or, where the drawing cuts Details off, its header's line, "Login · Folders › Host":
    // "Folders › Host", or "Personal › Host" in the vault's own name; empty at the top.
    private static string OpenFolder(DrawnSample sample) =>
        (sample.Table("Location") ?? sample.Item?.Sub?.Split(" · ")[^1])?.Split(" › ", 2) is [var under, var folder] && (under == "Folders" || under == (sample.Vault ?? "Personal")) ? folder : string.Empty;

    // A row's second line naming the tag a search found it by, as the list words it ("tag env"), or null.
    private static string? FoundByTag(DrawnRow row) =>
        Keypaste.Desktop.Resources.Strings.MatchedTagValue.Split("{0}") is [var before, var after] && row.Sub is { } sub && sub.Length > before.Length + after.Length
            && sub.StartsWith(before, StringComparison.Ordinal) && sub.EndsWith(after, StringComparison.Ordinal)
            ? sub[before.Length..^after.Length]
            : null;

    // A row's second line as the username that tells it from another of its name, unless it gives why a search found it.
    private static string? UsernameOf(DrawnRow row) => FoundByTag(row) is null ? row.Sub : null;

    private static bool ImportCompleted(DrawnSample sample) =>
        sample.Toast is { Icon: "check", Action: null } done && done.Words.StartsWith("Imported ", StringComparison.Ordinal)
        && sample.List?.Rows?.Any(row => row.Selected) == false && sample.Fields is null && sample.Tables is null && sample.Sheet is null;

    // The row of the open item: the one drawn selected, or the first with its title.
    private static DrawnRow OpenRow(DrawnSample sample) =>
        sample.List!.Rows!.FirstOrDefault(row => row.Selected) ?? sample.List.Rows!.First(row => Title(row) == sample.Item!.Title);

    // A project's own group leads a grouped list. A tag alone leaves the item in its original folder.
    private static string? SectionGroup(DrawnSample sample, DrawnRow row)
    {
        if (row.Section is not { } section || sample.Sidebar is not { } places)
        {
            return null;
        }

        if (places.Any(place => place.Section == "Folders" && place.Place == section && !_fixedPlaces.Contains(place.Place)))
        {
            return section;
        }

        return row.Icon == EntryKinds.Icon(EntryKind.Project) && places.Any(place => place.Section == "Projects" && place.Place == section)
            ? EnvConvention.GroupPath(section)
            : null;
    }

    // Access marks and requests identify the item by its full path in the seeded vault.
    private static string EntryPath(DrawnSample sample, DrawnRow row)
    {
        var group = SectionGroup(sample, row) ?? (sample.Item is not null && row == OpenRow(sample) ? OpenFolder(sample) : string.Empty);
        return group.Length > 0 ? group + "/" + Title(row) : Title(row);
    }

    // An item by its title and, where two share it, its username.
    private static string ItemKey(string title, string? username) => username is { Length: > 0 } ? title + "\n" + username : title;

    private static string? Username(IReadOnlyList<DrawnField>? fields) => fields?.FirstOrDefault(field => field.Name == "Username") is { } field ? ValueOf(field) : null;

    // The input that holds the caret in a drawn Edit: the item's own rows by the app's names for their inputs, any other field by its editor.
    private static Control? EditInput(Window window, string field) => field switch
    {
        "Username" => Find(window, "DraftUsername"),
        "Password" => Find(window, "ReplacementPassword"),
        "Website" => Find(window, "DraftUrl"),
        "Notes" => Find(window, "DraftNotes"),
        _ => window.GetVisualDescendants().OfType<Control>().FirstOrDefault(input => input.Name is "EditedFieldValue" or "EditedFieldText" or "TemplateFieldValue" or "TemplateFieldText"
            && input.IsEffectivelyVisible && input.DataContext is EditedFieldRow { OpenedName: var name } && name == field),
    };

    private static Control? Find(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().FirstOrDefault(input => input.Name == name && input.IsEffectivelyVisible);

    private static void DrawSeeded(string id, DrawnSample sample, string output, int width, double scaling, Action<Window, string>? check)
    {
        var steps = _steps.GetValueOrDefault(id);
        var directory = Directory.CreateTempSubdirectory("keypaste-drawn-state-").FullName;

        try
        {
            var path = Path.Combine(directory, (sample.Vault ?? "Personal") + ".kdbx");
            FillFromSample(path, sample);
            steps?.Vault?.Invoke(path, sample);

            var clock = new ManualClock(_sampleNow);

            // What a toast names that the sample no longer lists, put in the vault at the design's clock for the action that leaves the toast.
            if (ToastBefore(sample, out var act) is { } named)
            {
                using var vault = ClaimedVault.Open(path, _master, clock);
                var open = OpenRow(sample);
                var folder = SectionGroup(sample, open) ?? OpenFolder(sample);

                if (sample.Toast!.Words.StartsWith(named + " moved", StringComparison.Ordinal))
                {
                    // A same-name login is already beside its namesake, as another app can leave it.
                    if (DeletedNamesake(sample) is null)
                    {
                        vault.CreateEntry(new VaultEntry { Title = named, GroupPath = folder }, [], []);
                    }
                }
                else
                {
                    var entry = vault.ReadEntries().First(entry => entry.Title == Title(open) && entry.GroupPath == folder);
                    Assert.True(vault.AddField(new EntryName(entry.GroupPath, entry.Title) { Uuid = entry.Uuid }, new FieldWrite(named, "demo-" + named.ToLowerInvariant())));
                }

                vault.Save();
            }

            using var vaults = VaultsOf(directory, clock);
            var authority = vaults.InView.Authority!;
            var session = vaults.InView.Session;

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
            }

            OpenBeside(vaults, sample, directory);

            AgentsActed(directory, session, sample, clock);


            // "1 hour ago, by you": the person made the item's last change in the pane, as this run would know.
            if (sample.Table("Changed")?.EndsWith(", by you", StringComparison.Ordinal) == true)
            {
                using var read = session.Read();
                var open = OpenRow(sample);
                var folder = SectionGroup(sample, open) ?? OpenFolder(sample);
                foreach (var entry in read.Vault!.ReadEntries().Where(entry => entry.Title == Title(open) && entry.GroupPath == folder && entry.Uuid is not null))
                {
                    // The person's change is the item's last, as the vault stamped it.
                    session.NotePersonChanged(entry.Uuid!, read.Vault.ReadTimes(new EntryName(entry.GroupPath, entry.Title) { Uuid = entry.Uuid })?.Modified);
                }
            }

            var clipboard = new FakeClipboard();
            using var shares = SharesFor(sample, directory);
            var picker = SheetOf(sample) is SeededSheet.KeePassImport or SeededSheet.ImportFile or SeededSheet.ExportReview || IsEmptyVault(sample) || steps is not null ? new FakeVaultFilePicker() : null;
            using var updates = ReadyVersion(sample.Strip) is null ? null : UpdatesFromSample(directory, sample);
            using var library = DrawnSites(sample) is { Count: > 0 } sites ? new FakeIconLibrary { Answer = site => IconsOf(sites, site) } : null;
            using var shell = new ShellViewModel(session, directory, authority, clipboard: clipboard, clock: clock, picker: picker) { SiteIcons = library?.For(new DesktopPreferences(directory)), ShareTransport = shares, Updates = updates, ComputerRemoval = () => UnfinishedRemoval(directory), Vaults = sample.Others.Count > 0 ? vaults : null };
            // A waiting request puts its item first under Recent. A later mark alone is already supplied by AgentsActed.
            var listed = sample.List!.Rows!;
            var marksAreRecent = sample.Strip is null && sample.List.Sort == Keypaste.Desktop.Resources.Strings.Recent && listed is not [{ Agent: true }, ..];
            var asking = steps?.Asks != false && !marksAreRecent && listed.Any(row => row.Agent) ? Count(sample.Sidebar?.FirstOrDefault(place => place.Place == "Agents")?.Count) ?? 0 : 0;
            using var waiting = RequestsWaiting(authority, path, asking, [.. listed.Where(row => row.Agent).Select(row => EntryPath(sample, row))],
                listed.FirstOrDefault(row => listed.Count(other => Title(other) == Title(row)) == 1) is { } first ? EntryPath(sample, first) : string.Empty);

            // The shell reads the agents' state on its status tick.
            clock.Advance(_shownAfter);
            shell.EntryActivity?.Refresh();
            // StateChecks can request an explicit width independently of the drawing's own window.
            var window = new MainWindow { Width = width == _width ? sample.Window?.Width ?? width : width, Height = sample.Window?.Height ?? _height };
            var commands = steps is null ? null : new AppCommands(new AppCommandHost { Session = session, Shell = () => shell, Unlock = () => null, Window = () => window });
            window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell, Commands = commands };

            if (steps?.System is not null)
            {
                window.UseMenuButton(AppMenu.Flyout(commands!.AppMenu, commands.Menus));
            }

            window.Show();

            if (steps?.System is not null)
            {
                DrawnDecorations.Show(window, 1);
            }

            if (scaling != 1)
            {
                window.SetRenderScaling(scaling);
            }

            shell.Current = Destinations.Of(DestinationKind.Entries);
            var entries = Assert.IsType<EntriesViewModel>(shell.Content);
            if (NewItemOf(sample) is { } template)
            {
                entries.BeginAddOfKindCommand.Execute(template);
                FillNewItem(entries.NewItem!, sample, clipboard);
            }
            else if (sample.Item is not null)
            {
                var chosen = OpenRow(sample);
                // Of rows that share its title, the one at its place among them, as the list keeps the sample's order.
                var sameTitled = sample.List!.Rows!.Where(row => Title(row) == Title(chosen)).ToList();
                // A namesake awaiting deletion is not the login the drawing still shows open.
                var username = UsernameOf(chosen) ?? (DeletedNamesake(sample) is null ? null : Username(sample.Fields));
                entries.Selected = entries.Rows.Where(row => row.Title == Title(chosen) && (username is null || row.Username == username))
                    .ElementAt(username is null ? sameTitled.IndexOf(chosen) : 0);
            }

            // A grouped list: by folder, its folded sections folded.
            if (sample.List?.Sections is { Count: > 0 } sections)
            {
                entries.Grouping = ListGrouping.Folder;

                foreach (var folded in sections.Where(section => section.Folded))
                {
                    entries.ToggleSectionCommand.Execute(entries.ListedRows.OfType<ListSection>().First(section => section.Title == folded.Title));
                }
            }

            // A drawing whose strip is the notice about the file has no agents' strip, which says only who has access.
            if (sample.Strip is { } sentence && sentence != sample.Notice && updates is null)
            {
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.Sentence), sentence);
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.OffersEnd), true);
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.IsShown), true);
            }

            if (NewItemOf(sample) is null && sample.Fields?.FirstOrDefault(field => field.Editing) is { } edited)
            {
                entries.Detail!.EditCommand.Press();
                WindowInput.Drain();
                EditInput(window, edited.Name)?.Focus(Avalonia.Input.NavigationMethod.Tab);
                WindowInput.Drain();

                // The field being typed drawn as dots is Edit masked: the window is not in front.
                if (edited.Value is { Length: > 0 } drawn && drawn.All(dot => dot == '•'))
                {
                    WindowInput.Deactivate(window);
                }
            }

            ShowSearch(window, shell, sample);
            ShowGenerator(shell, entries, sample);
            ShowFileStatus(shell, sample);

            if (act?.Invoke(shell, entries) == true)
            {
                if (sample.Toast?.Action == Keypaste.Desktop.Resources.Strings.ClearNow)
                {
                    // Advance the real countdown only to a time the drawing names and the copy can reach.
                    var remaining = shell.Clipboard.SecondsLeft;
                    var format = System.Text.CompositeFormat.Parse(Keypaste.Desktop.Resources.Strings.ClearsInValueS);
                    var times = Enumerable.Range(1, remaining)
                        .Where(seconds => sample.Text.Contains(string.Format(CultureInfo.CurrentCulture, format, seconds)))
                        .ToList();

                    if (times is [var shown] && shown < remaining)
                    {
                        clock.Advance(TimeSpan.FromSeconds(remaining - shown));
                    }
                }

                // The action chose another row; the list stands at its top again, as the drawing shows it.
                WindowInput.Drain();
                window.GetVisualDescendants().OfType<ListBox>().FirstOrDefault(list => list.Name == "Rows")?.ScrollIntoView(0);
            }

            ShowSheet(window, shell, session, sample, shares, picker, directory);

            if (!ShowNotice(shell, sample, out var unshown))
            {
                window.Close();
                throw new UnseededException(unshown!);
            }

            WindowInput.Drain();

            if (sample.Kept?.FirstOrDefault(kept => kept.Hover) is { } pointed)
            {
                WindowInput.Hover(window, window.GetVisualDescendants().OfType<Border>().First(row => row.Classes.Contains("generator-history-row") && row.DataContext is GeneratedPasswordRow { } kept && kept.Item == pointed.Item));
            }

            // A new item's field being typed holds the keyboard, its words typed into it, as its suggestions open under it.
            if (NewItemOf(sample) is not null && sample.Fields?.FirstOrDefault(field => field.Editing) is { Value: { } typed } typing)
            {
                // By its place among the form's rows, as drawn, so the row is found in any language.
                var rows = window.GetVisualDescendants().OfType<FieldRow>().Where(row => row.IsEffectivelyVisible && row.Classes.Contains("draft")).ToList();
                if (rows.ElementAtOrDefault(sample.Fields!.ToList().IndexOf(typing))?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.IsEffectivelyVisible) is not { } input)
                {
                    window.Close();
                    throw new UnseededException($"the new item shows no row {typing.Name} to type in");
                }

                input.Focus(Avalonia.Input.NavigationMethod.Pointer);
                WindowInput.Type(window, typed);
                WindowInput.Drain();
            }

            if (NewItemOf(sample) is null && sample.Fields?.FirstOrDefault(field => field.Hover) is { } hovered)
            {
                WindowInput.Hover(window, window.GetVisualDescendants().OfType<FieldRow>().First(row => row.IsEffectivelyVisible && row.Label == hovered.Name));
            }

            // The words a drawn field shows selected, selected in its value as a double-click selects them.
            if (NewItemOf(sample) is null && sample.Fields?.FirstOrDefault(field => field.Selected is not null) is { Selected: { } words } selecting)
            {
                var value = window.GetVisualDescendants().OfType<FieldRow>().First(row => row.IsEffectivelyVisible && row.Label == selecting.Name)
                    .GetVisualDescendants().OfType<SelectableTextBlock>().First(text => text.IsEffectivelyVisible);

                if (value.Text?.IndexOf(words, StringComparison.Ordinal) is not ({ } from and >= 0))
                {
                    window.Close();
                    throw new UnseededException($"{selecting.Name} shows no \"{words}\" to select");
                }

                value.SelectionStart = from;
                value.SelectionEnd = from + words.Length;
                WindowInput.Drain();
            }

            CueDrop(window, sample, directory);

            var drawing = new Drawing(sample, window, shell, session, clipboard, clock, directory);
            steps?.Show?.Invoke(drawing);

            if (library is not null)
            {
                ShowSiteIcons(window, library, DrawnSites(sample));
            }

            ShowSampleCounts(window, shell, sample);

            // The menu the drawing shows open, opened from the window's button whose menu it is, and drawn over the window as the screen shows it.
            var over = drawing.Over;

            if (over.Count == 0 && DrawnMenu(sample) is { } lines)
            {
                TopLevel? Opened() => OpenMenuOf(window, lines) ?? OpenPopoverOf(window, entries, lines) ?? OpenChoiceOf(window, lines);

                if ((Opened() ?? (BackToList(window) ? Opened() : null)) is not { } opened)
                {
                    window.Close();
                    throw new UnseededException(shell.ShowsRail && lines.Contains(Keypaste.Desktop.Resources.Strings.CreateVaultLabel)
                        ? "a narrow window's icon rail has no vault menu, so an open vault can't be chosen there"
                        : $"its menu \"{lines[0]}\" is none the window's buttons open");
                }

                over.Add(opened);
            }

            Save(window, output, id, over: over);
            drawing.Ended.ForEach(end => end());
            check?.Invoke(window, id);
            window.Close();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A file dragged over the window, named as drawn, cued as the window cues it while it is dragged.
    private static void CueDrop(Window window, DrawnSample sample, string directory)
    {
        if (sample.Drop is not { } dragged)
        {
            return;
        }

        var file = Path.Combine(directory, dragged.File);
        File.WriteAllText(file, Path.GetExtension(file) switch
        {
            ".env" => "PORT=8080\n",
            ".json" => """{"encrypted":false,"folders":[],"items":[{"type":1,"name":"example.com","login":{"username":"demo"}}]}""",
            _ => "demo",
        });
        Assert.True(window.GetVisualDescendants().OfType<ShellView>().First().CueFile(file), $"the window takes no drop of {dragged.File}");
        WindowInput.Drain();
    }

    /// <summary>
    /// Shows the counts the drawing gives for a vault larger than the rows it draws: the sidebar's places, folders and projects, Security's and Agents', the
    /// list's and its sections', and the search field's. The vault holds only the drawn rows, so every count the app works out is theirs; the
    /// drawing's are set once the window is drawn, where the app keeps them as state, else as the words the window shows, since a count worked
    /// out from the list's rows has no state of its own.
    /// </summary>
    private static void ShowSampleCounts(Window window, ShellViewModel shell, DrawnSample sample)
    {
        var places = sample.Sidebar ?? [];

        if (Count(places.FirstOrDefault(place => place.Place == "All items")?.Count) is > 0 and var all)
        {
            shell.SearchBar.Placeholder = Keypaste.Desktop.Resources.UseText.SearchItems(all);
        }

        foreach (var foot in shell.FootPlaces)
        {
            if (places.FirstOrDefault(place => place.Place == foot.Title) is { } drawn)
            {
                foot.Count = drawn.Count ?? string.Empty;
            }
        }

        WindowInput.Drain();

        foreach (var row in window.GetVisualDescendants().OfType<ListBoxItem>().Where(row => row.IsEffectivelyVisible))
        {
            var drawn = row.DataContext switch
            {
                PlaceRow place => places.FirstOrDefault(drawn => drawn.Place == place.Title && drawn.Section is null or "Folders"),
                FolderRow folder => places.FirstOrDefault(drawn => drawn.Place == folder.Name && drawn.Section == "Folders"),
                ProjectRow project => places.FirstOrDefault(drawn => drawn.Place == project.Name && drawn.Section == "Projects"),
                _ => null,
            };

            // A project being renamed has its count beside the name typed too.
            foreach (var count in row.GetVisualDescendants().OfType<TextBlock>().Where(text => drawn is not null && text.Classes.Contains("place-count")))
            {
                count.Text = drawn!.Count ?? string.Empty;
            }

            if (row.DataContext is ListSection section && sample.List?.Sections?.FirstOrDefault(drawn => drawn.Title == section.Title) is { Count: { } sectionCount }
                && row.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.Text == section.CountText) is { } shown)
            {
                shown.Text = sectionCount;
            }
        }

        if (sample.List?.Count is { } listed && window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.Name == "ListCount" && text.IsEffectivelyVisible) is { } header)
        {
            header.Text = listed;
        }

        // The activity log's verdict and count, where the app's verdict is the drawn one: "History intact · 4,812 entries since 3 Nov 2026".
        if (sample.Text.FirstOrDefault(run => run.StartsWith("History ", StringComparison.Ordinal) && run.Contains(" entries", StringComparison.Ordinal)) is { } history
            && window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.IsEffectivelyVisible && text.Text?.StartsWith(history.Split(" · ")[0] + " · ", StringComparison.Ordinal) == true) is { } verdict)
        {
            verdict.Text = history;
        }

        var file = " · " + Keypaste.Desktop.Resources.Strings.KeePassFile;

        if (sample.Item?.Sub is { } held && held.EndsWith(file, StringComparison.Ordinal)
            && window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.IsEffectivelyVisible && text.Text?.EndsWith(file, StringComparison.Ordinal) == true) is { } summary)
        {
            summary.Text = held;
        }

        WindowInput.Drain();
    }

    /// <summary>A state the seeder found it can't show once it drew its window, with the reason.</summary>
    private sealed class UnseededException(string reason) : Exception(reason);

    // The menu a state draws open that a button opens: neither the search field's, which ShowSearch opens, nor a saved search rule's.
    private static IReadOnlyList<string>? DrawnMenu(DrawnSample sample) =>
        sample.Menus is [var lines, ..] && !sample.SearchFocus && sample.Sheet?.Conditions is null ? lines : null;

    // A narrow window shows the open item in the list's place, so a menu of the list's is reached by Back, as a person reaches it.
    private static bool BackToList(Window window)
    {
        if (window.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button is { Name: "BackToList", IsEffectivelyVisible: true }) is not { } back)
        {
            return false;
        }

        WindowInput.Tap(window, back);
        WindowInput.Drain();
        return true;
    }

    /// <summary>
    /// Opens the window's menu the drawing shows: of the buttons on screen whose menu is a list of rows, the one whose rows' words most of the
    /// drawn lines begin with, at least two; the window that menu is drawn in, or null when no button's menu matches.
    /// </summary>
    private static TopLevel? OpenMenuOf(Window window, IReadOnlyList<string> lines)
    {
        // A row's words: its header, or the text its template draws.
        static IEnumerable<string> Words(MenuFlyout menu) => menu.Items.OfType<MenuItem>().Concat(Menus.Rows(menu))
            .Select(row => row.Header as string ?? string.Join(' ', row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text)))
            .Where(words => words.Length > 0);

        int Matches(Button button)
        {
            var (menu, _) = Menus.Open(button);
            var words = Words(menu).ToList();
            menu.Hide();
            Menus.WaitOutTheExit(menu);
            return lines.Count(line => words.Any(row => line == row || line.StartsWith(row + " ", StringComparison.Ordinal)));
        }

        var found = window.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.Flyout is MenuFlyout)
            .ToList()
            .Select(button => (Button: button, Matches: Matches(button)))
            .ToList();
        var best = found.OrderByDescending(candidate => candidate.Matches).FirstOrDefault();

        if (best.Button is null || best.Matches < 2)
        {
            return null;
        }

        var (_, drawn) = Menus.Open(best.Button);
        Menus.WaitOutTheEntrance();
        return drawn;
    }

    /// <summary>
    /// What the sample shows of search: its recent searches, the search in effect, and the field holding the keyboard with its menu, the
    /// filter open with as many rows as it draws, or the saved search editor as Save this search or Edit opens it, its rule's menu open.
    /// </summary>
    private static void ShowSearch(Window window, ShellViewModel shell, DrawnSample sample)
    {
        var bar = shell.SearchBar;
        var host = (ISearchBarHost)shell;

        // Recent searches, oldest first, so the newest leads the menu as it does once searched.
        foreach (var query in MenuGroup(sample, Keypaste.Desktop.Resources.Strings.RecentSearches).Reverse())
        {
            host.RememberSearch(query);
        }

        if (sample.Search is { } typed)
        {
            if (bar.ScopeChoices.FirstOrDefault(choice => choice.Label == sample.Scope && !choice.IsChosen) is { } wider)
            {
                wider.Command.Execute(wider.Scope);
            }

            bar.Run(typed);
        }

        WindowInput.Drain();
        var field = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == ShellView.SearchName);

        if (sample.Sheet is { Conditions: { } conditions } sheet)
        {
            if (sheet.Title?.StartsWith("New ", StringComparison.Ordinal) == true)
            {
                host.SaveSearch();
            }
            else
            {
                shell.BeginSmartGroup(shell.VaultInView, shell.SavedSearches.Single(row => row.Title == sheet.Name).Group);
            }

            var editor = Assert.IsType<SmartGroupEditor>(shell.SmartGroupEditor);
            editor.Name = sheet.Name ?? string.Empty;
            Assert.Equal(conditions.Select(condition => condition[0]), editor.Conditions.Select(row => row.Rule.Label));
            WindowInput.Drain();

            if (sample.Menus is { Count: > 0 })
            {
                window.GetVisualDescendants().OfType<ComboBox>().First(box => box.Name == "ConditionRule").IsDropDownOpen = true;
            }
            else if (sheet.Typing)
            {
                // The name being typed: the keyboard in it, the caret at its end.
                var named = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "SmartGroupName");
                named.Focus(Avalonia.Input.NavigationMethod.Pointer);
                named.CaretIndex = named.Text?.Length ?? 0;
            }
        }
        else if (sample.Filter is { Count: > 0 } rows)
        {
            window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "FilterButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            WindowInput.Drain();
            bar.ShowsMoreOptions = rows.Contains(Keypaste.Desktop.Resources.Strings.Kind);
        }
        else if (sample.SearchFocus)
        {
            field.Focus(Avalonia.Input.NavigationMethod.Pointer);
            WaitOutTheDropdown(window);

            // The field keeps the keyboard with its menu closed once Return has run what it holds.
            if (sample.Menus is not { Count: > 0 } && sample.Search is { } run)
            {
                bar.Run(run);
            }
        }

        WaitOutTheDropdown(window);
    }

    /// <summary>
    /// What the sample shows of the generator: the popover open at the field being edited, or on its own with none, set to the choices,
    /// rows and More it draws; or the generator history's sheet, asking before it clears where the sample says so.
    /// </summary>
    private static void ShowGenerator(ShellViewModel shell, EntriesViewModel entries, DrawnSample sample)
    {
        if (sample.Generator is { } drawn)
        {
            if (sample.Fields?.Any(field => field.Editing) == true)
            {
                entries.Detail!.OpenGeneratorCommand.Press();
            }
            else
            {
                shell.OpenGeneratorCommand.Press();
            }

            var popover = (shell.GeneratorPopover ?? entries.Detail!.GeneratorPopover)!;
            var generator = popover.Generator;

            foreach (var (words, on) in (drawn.On ?? []).Select(words => (words, true)).Concat((drawn.Off ?? []).Select(words => (words, false))))
            {
                Choose(generator, words, on);
            }

            foreach (var row in drawn.Rows ?? [])
            {
                Set(generator, row[0], row[1]);
            }

            if (drawn.Advanced)
            {
                popover.OpenMoreCommand.Press();
            }
            else if (drawn.Rows is { Count: > 0 })
            {
                popover.OpenSettingsCommand.Press();
            }
        }

        if (sample.Sheet?.Title == Keypaste.Desktop.Resources.Strings.GeneratorHistory)
        {
            shell.OpenGeneratorHistoryCommand.Press();

            if (sample.Clearing)
            {
                shell.GeneratorHistory!.ClearCommand.Press();
            }
        }
    }

    /// <summary>
    /// What the title bar says of the vault file, as the app reaches each: a save another program made taken in at the drawn time, a merge under
    /// way, the idle lock's countdown, or a file changed on disk or unreadable; and the danger strip the app shows for a change it didn't merge.
    /// </summary>
    private static void ShowFileStatus(ShellViewModel shell, DrawnSample sample)
    {
        var shellType = typeof(ShellViewModel);
        const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;

        switch (sample.Status)
        {
            case { Kind: "clock" } clock:
                SetDrawnState(shell, nameof(ShellViewModel.Countdown), Keypaste.Desktop.Resources.UseText.LockingIn(int.Parse(System.Text.RegularExpressions.Regex.Match(clock.Words, @"\d+").Value, CultureInfo.InvariantCulture)));
                break;
            case { Kind: "busy" }:
                shellType.GetMethod("ShowMerging", inside)!.Invoke(shell, null);
                break;
            case { Kind: "ok" } updated when updated.Words.Split(' ') is [_, var at]:
                var today = TimeZoneInfo.ConvertTime(_sampleNow, TimeZoneInfo.Local);
                var local = new DateTimeOffset(today.Date + TimeSpan.Parse(at, CultureInfo.InvariantCulture), today.Offset);
                var updates = (Dictionary<AppVaultSession, DateTimeOffset>)shellType.GetField("_updatedAt", inside)!.GetValue(shell)!;
                updates[(AppVaultSession)shellType.GetProperty("ShownSession", inside)!.GetValue(shell)!] = local.ToUniversalTime();
                shellType.GetMethod("ReadVaultStatus", inside)!.Invoke(shell, null);
                break;
            case { Kind: "danger" } danger:
                // The app's own words for a file it can't hold, as its save state says them.
                Assert.Contains(danger.Words, new[] { "changed on disk", "file unreadable" });
                SetDrawnState(shell, nameof(ShellViewModel.VaultStatusTone), StatusTone.Danger);
                SetDrawnState(shell, nameof(ShellViewModel.VaultSaveWords), danger.Words);
                break;
        }

        // A save waiting on the vault's YubiKey: its touch sheet over the window.
        if (sample.Sheet?.Title == Keypaste.Desktop.Resources.Strings.TouchYourYubiKey)
        {
            SetDrawnState(shell, nameof(ShellViewModel.IsWaitingForTouch), true);
        }

        if (sample.Notice is { } notice)
        {
            SetDrawnState(shell, nameof(ShellViewModel.VaultChanged),
                notice.StartsWith("Couldn’t merge", StringComparison.Ordinal) ? MergeRefused(shell.VaultName) : Keypaste.Desktop.Resources.UseText.ChangedElsewhere(shell.VaultName));
        }
    }

    /// <summary>What the strip says when a vault can't be merged because of its format.</summary>
    private static string MergeRefused(string vault) =>
        MergeNotice.NotMerged(new MergeResult(VaultMergeSaveOutcome.BelowKdbx4, string.Empty, null, [], false, DateTimeOffset.MinValue), vault);

    /// <summary>
    /// A notice after an event, in the app's own words for it: a merge naming the open item both copies changed, an upgrade's report from the
    /// counts its lines give, or an import's done toast; false, with why, for one the app says only as part of another notice.
    /// </summary>
    private static bool ShowNotice(ShellViewModel shell, DrawnSample sample, out string? unshown)
    {
        unshown = null;
        var say = typeof(ShellViewModel).GetMethod("Say", BindingFlags.Instance | BindingFlags.NonPublic)!;

        if (sample.Merged is not null)
        {
            var item = new EntryName(string.Empty, sample.Item?.Title ?? string.Empty);
            var report = new VaultMergeReport(true, [new MergeConflict(item, OpenCopyCurrent: false)], [], []);
            var merged = new MergeResult(VaultMergeSaveOutcome.Saved, string.Empty, report, [], true, _sampleNow);
            say.Invoke(shell, [MergeNotice.Saved(merged), true, true, MergeNotice.MachineNames(merged)]);
        }

        switch (sample.Toast)
        {
            case { Icon: "info", Lines: { Count: 3 } lines }:
                int Count(int line) => int.Parse(System.Text.RegularExpressions.Regex.Match(lines[line], @"\d+").Value, CultureInfo.InvariantCulture);
                var kept = new VaultBackup(Path.Combine("~", "vaults", "Personal.kdbx.backups", "Personal.kept.kdbx"), _sampleNow) { KeptApart = true };
                var upgraded = new UnlockUpgrade(new Core.Upgrades.VaultUpgradeReport(Count(0), Count(1), kept), Count(2));
                SetDrawnState(shell, nameof(ShellViewModel.Notice), Keypaste.Desktop.Resources.UseText.Upgraded(upgraded));
                shell.UpgradeBackup = kept.Path;
                break;
            case { Icon: "check" } done:
                shell.ShowDone(done.Words);
                break;
            // An item's changes a lock dropped, which the notice after the unlock names: the listed item whose name its words carry.
            case { Icon: "info" } dropped when sample.List?.Rows?.FirstOrDefault(row => Keypaste.Desktop.Resources.UseText.ChangesNotSavedAtLock(Title(row)) == dropped.Words) is { } lost:
                var source = shell.Account.Vaults[0].Session;
                var name = new EntryName(string.Empty, Title(lost));

                if (source.Identity is not { } identity || source.Read(vault => vault.EntryUuid(name), null) is not { } uuid)
                {
                    unshown = "the item named by the lock notice is missing";
                    return false;
                }

                shell.SayEditDropped(new DroppedEdit(Title(lost), uuid, identity.Key));
                break;
            case { Icon: "other" } other when ToastBefore(sample, out var acts) is null && acts is null:
                unshown = $"its toast \"{other.Words}\" comes from an action the seeder doesn't do";
                return false;
            case { Icon: "agent" }:
                unshown = "the access change belongs to a move or folder rename report, but the sample names neither change";
                return false;
        }

        return true;
    }

    // A choice the generator draws on or off, by the app's own words for it.
    private static void Choose(GeneratorViewModel generator, string words, bool on)
    {
        Dictionary<string, Action<bool>> choices = new(StringComparer.Ordinal)
        {
            [Keypaste.Desktop.Resources.Strings.Password] = chosen => generator.UseWords = !chosen,
            [Keypaste.Desktop.Resources.Strings.Passphrase] = chosen => generator.UseWords = chosen,
            [Keypaste.Desktop.Resources.Strings.UppercaseRange] = chosen => generator.Uppercase = chosen,
            [Keypaste.Desktop.Resources.Strings.LowercaseRange] = chosen => generator.Lowercase = chosen,
            [Keypaste.Desktop.Resources.Strings.DigitsRange] = chosen => generator.Digits = chosen,
            [Keypaste.Desktop.Resources.Strings.SymbolsRange] = chosen => generator.Symbols = chosen,
            [Keypaste.Desktop.Resources.Strings.FirstCapital] = chosen => generator.Capitalize = chosen,
            [Keypaste.Desktop.Resources.Strings.AddANumber] = chosen => generator.AddNumber = chosen,
            [Keypaste.Desktop.Resources.Strings.AvoidLookalikes] = chosen => generator.AvoidsLookalikes = chosen,
        };

        if (!choices.TryGetValue(words, out var choose))
        {
            throw new InvalidOperationException($"the generator has no choice \"{words}\"");
        }

        choose(on);
    }

    // A setting's row by the app's own label for it: a slider's number, or what goes between the words.
    private static void Set(GeneratorViewModel generator, string label, string value)
    {
        int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);

        if (label == Keypaste.Desktop.Resources.Strings.Length)
        {
            generator.Length = Number(value);
        }
        else if (label == Keypaste.Desktop.Resources.Strings.Words)
        {
            generator.WordCount = Number(value);
        }
        else if (label == Keypaste.Desktop.Resources.Strings.Between)
        {
            generator.Separator = value;
        }
        else
        {
            throw new InvalidOperationException($"the generator has no setting \"{label}\"");
        }
    }

    /// <summary>The lines under one of the search menu's headings, up to the next heading.</summary>
    private static IEnumerable<string> MenuGroup(DrawnSample sample, string heading)
    {
        string[] headings = [Keypaste.Desktop.Resources.Strings.RecentSearches, Keypaste.Desktop.Resources.Strings.LastUsed, Keypaste.Desktop.Resources.Strings.SavedSearches];
        return sample.Menus?.FirstOrDefault(menu => menu.Contains(heading)) is { } lines
            ? lines.SkipWhile(line => line != heading).Skip(1).TakeWhile(line => !headings.Contains(line))
            : [];
    }

    /// <summary>
    /// The vault's saved searches: each the search menu lists, its name without the shortcut drawn after it and finding its own name, since
    /// the menu draws no conditions; and the one the editor edits, with the conditions it draws, by the app's own words for each rule.
    /// </summary>
    private static List<SmartGroup> SavedSearches(DrawnSample sample)
    {
        List<SmartGroup> groups = [.. MenuGroup(sample, Keypaste.Desktop.Resources.Strings.SavedSearches)
            .Select(line => System.Text.RegularExpressions.Regex.Replace(line, @" \S*\d$", string.Empty))
            .Select(name => SmartGroups.New(name, [new SmartCondition(SmartRule.SearchFinds, name)]))];

        if (sample.Sheet is { Name: { } name, Conditions: { } conditions, Title: { } title } && !title.StartsWith("New ", StringComparison.Ordinal))
        {
            groups.Add(SmartGroups.New(name, [.. conditions.Select(condition => SavedCondition(condition[0], condition[1]))]));
        }

        return groups;
    }

    // A drawn condition as the editor would save it: its rule by the menu's words, a kind by its label, a folder by its path.
    private static SmartCondition SavedCondition(string rule, string value)
    {
        var chosen = SmartRuleChoice.All.Single(choice => choice.Label == rule).Rule;
        return new SmartCondition(chosen, chosen == SmartRule.KindIs ? SmartKindChoice.All.Single(kind => kind.Label == value).Kind : value);
    }

    /// <summary>
    /// Holds the drawn requests open until the frame is saved. The Agents page supplies the tool and field.
    /// A marked item on another page receives a request for a value it holds that agents are asked about, or, where it holds none, such as
    /// a project's <c>.env</c> with only its <c>PORT</c>, a request to save its password: keypaste refuses a request for an empty field and
    /// answers one for a plain field without asking.
    /// </summary>
    private static CancellationTokenSource RequestsWaiting(AppAuthority authority, string vault, int count, IReadOnlyList<string> marked, string first, string? asker = null, string? field = null)
    {
        CancellationTokenSource stop = new();

        if (count == 0)
        {
            return stop;
        }

        var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        List<Task> asked = [];

        // One connection carries one exchange at a time, so each waiting request comes over its own. The requests name the rows an
        // agent acted on, first to last, or the first row whose title no other row shares, since the one asked now marks its row as in use and puts it first under Recent.
        var named = marked.Count > 0 ? marked : [first];
        var clientName = asker ?? "claude-code";
        var label = asker ?? "Claude Code";

        for (var i = 0; i < count; i++)
        {
            var entry = named[i % named.Count];
            var client = Task.Run(async () =>
            {
                var connected = await ApproverClient.TryConnectAsync(serving.Endpoint, TimeSpan.FromSeconds(10), stop.Token).ConfigureAwait(false);
                Assert.NotNull(connected);
                Assert.True((await connected.AttachAsync(new AttachRequest(vault) { Client = new AttachClient(clientName, "1", label) }, stop.Token).ConfigureAwait(false))!.Attached);
                return connected;
            }).GetAwaiter().GetResult();
            stop.Token.Register(() => client.DisposeAsync().AsTask().GetAwaiter().GetResult());
            const string reason = "run the newsletter migration";
            string[] exposure = ["**"];
            asked.Add((field ?? AskedField(authority.Session, entry)) is { } wanted
                ? Task.Run(() => client.RequestAsync(
                    new CredentialRequest
                    {
                        Entry = entry,
                        Field = wanted,
                        Reason = reason,
                        Exposure = exposure,
                        ClientName = clientName,
                        ClientLabel = label,
                        Vault = vault,
                        Session = serving.Session,
                    },
                    stop.Token).AsTask())
                : Task.Run(() => client.SaveAsync(
                    new SaveRequest
                    {
                        Item = entry,
                        Field = SaveRequestRules.Password,
                        Reason = reason,
                        Exposure = exposure,
                        ClientName = clientName,
                        ClientLabel = label,
                        Vault = vault,
                        Session = serving.Session,
                    },
                    stop.Token).AsTask()));

            // The first is the one asked now, so the rest come only once it waits, and each joins the line behind the one before.
            InLine(authority, asked, i + 1);
        }

        return stop;
    }

    // A field with a value whose type is asked about by default, the password first; null when the item holds none. An item outside the list,
    // such as one in Trash, is asked for its password.
    private static string? AskedField(AppVaultSession session, string path)
    {
        using var read = session.Read();
        var named = read.Vault!.ReadEntries().Where(entry => entry.Path == path).ToList();

        if (named.Count == 0 || named.Any(entry => entry.Password.Length > 0))
        {
            return SaveRequestRules.Password;
        }

        foreach (var entry in named)
        {
            var name = new EntryName(entry.GroupPath, entry.Title) { Uuid = entry.Uuid };

            if (read.Vault.Fields(name)?.FirstOrDefault(field => CredentialFields.IsAgentCustom(field.Name)
                && FieldTypes.Of(FieldTypes.ShownAs(field, entry.Kind)).DefaultRule == AccessRule.Ask
                && !read.Vault.IsFieldEmpty(name, field.Name)) is { } held)
            {
                return held.Name;
            }

            if (entry.Notes.Length > 0)
            {
                return "notes";
            }
        }

        return null;
    }

    // The session asks the person on the window's thread, so it runs while the request comes in; the gate asks one request at a time
    // and the rest wait their turn in the line.
    private static void InLine(AppAuthority authority, List<Task> asked, int count)
    {
        var until = DateTime.UtcNow.AddSeconds(10);

        while (authority.Activity.InLine < count && DateTime.UtcNow < until)
        {
            WindowInput.Drain();
            Thread.Sleep(20);
        }

        Assert.True(authority.Activity.InLine == count, $"{authority.Activity.InLine} of {count} agent requests waited: " + string.Join("; ", asked.Where(task => task.IsCompleted).Select(task => task.Exception?.InnerException?.Message ?? "answered " + (task is Task<CredentialReply?> credential ? credential.Result?.Reason : ((Task<SaveReply?>)task).Result?.Reason))));
    }

    /// <summary>The person, who answers no request while a state is drawn.</summary>
    private sealed class HoldsEveryAsk : IApprovalChannel
    {
        public async ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return ApprovalAnswer.Denied;
        }

        public async ValueTask<SaveAnswer> AskToSaveAsync(SavePrompt prompt, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return SaveAnswer.NoChannel;
        }
    }

    /// <summary>
    /// An agent's release of each row the sample marks, in the vault's audit log, as the list's agent mark reads it, and of the open item as
    /// often and as lately as its Details' Agents row says.
    /// </summary>
    private static void AgentsActed(string home, AppVaultSession session, DrawnSample sample, ManualClock clock)
    {
        var rows = sample.List!.Rows!.ToList();
        var changed = clock.GetUtcNow() - Ago(sample.Table("Changed"));
        var open = sample.Item is null ? null : OpenRow(sample);

        // A row above the open item was used after it changed.
        DateTimeOffset UsedAt(int at) => (open is not null && at < rows.IndexOf(open) && changed < clock.GetUtcNow() - _abovesAge ? clock.GetUtcNow() - _abovesAge : changed).AddMinutes(-at);

        // When each marked row was last used in the sample's order, so the agent's use keeps the list where the drawing has it.
        // The open item's releases are the Agents row's own where Details draws one.
        var counted = sample.Table("Agents") is not null;
        List<(DrawnRow Row, DateTimeOffset At)> releases = [.. rows.Where(row => row.Agent && !(counted && row == open)).Select(row => (row, UsedAt(rows.IndexOf(row)).AddSeconds(30)))];

        // "Claude Code · 25 minutes ago · 2 times": that many releases, the last that long ago.
        if (open is not null && sample.Table("Agents")?.Split(" · ") is [_, var ago, var times] && (times == "once" ? 1 : Count(times.Split(' ')[0])) is { } count)
        {
            releases.AddRange(Enumerable.Range(0, count).Select(i => (open, clock.GetUtcNow() - Ago(ago) - TimeSpan.FromMinutes(i))));
        }

        foreach (var (row, at) in releases)
        {
            Assert.True(AuditLog.TryOpen(KeypasteHome.AuditPath(home), new ManualClock(at), out var log, out var error), error);

            using (log)
            {
                // The open item's release names the field the drawing marks, or none, so no row is marked the drawing leaves bare.
                var field = row == open ? sample.Fields?.FirstOrDefault(drawn => drawn.Agent)?.Name : "password";
                Assert.True(log.TryAppend(
                    new AuditRecord
                    {
                        Tool = "request_credential",
                        Client = new AuditClient(AuditActor.Agent, "claude-code", null, "Claude Code"),
                        Args = AuditArgs.ForCredentialRequest(EntryPath(sample, row), field, "run the newsletter migration"),
                        Decision = AuditDecision.Granted,
                        Method = AuditMethod.Prompt,
                        Reason = "a person approved this request",
                        Exposure = ["**"],
                        Vault = session.Identity!.Key,
                    },
                    out var failure), failure);
            }
        }
    }

    // How long ago the rows above an older open item were used, as most drawings' first row says.
    private static readonly TimeSpan _abovesAge = TimeSpan.FromHours(1);

    // The vaults this run holds, the sample's own in view and locked.
    private static OpenVaults VaultsOf(string home, ManualClock clock)
    {
#pragma warning disable CA2000 // The open vaults own every session and authority made here.
        return new OpenVaults(
            new AppVaultSession(CheapKeyDerivation.Policy, clock, home: home),
            () => new AppVaultSession(CheapKeyDerivation.Policy, clock, home: home),
            (open, session) => new AppAuthority(session, null, () => new HoldsEveryAsk(), turns: open.Turns, otherKeys: () => open.KeysBesides(session), pairings: open.Pairings));
#pragma warning restore CA2000
    }

    // Opens the other vault the sample draws rows of beside its own.
    private static void OpenBeside(OpenVaults vaults, DrawnSample sample, string home)
    {
        if (sample.Others.Count == 0)
        {
            return;
        }

        var path = Path.Combine(home, "Work.kdbx");
        FillFromSample(path, sample with { Vault = "Work", Sidebar = [.. sample.Sidebar!.Where(place => place.Section is null)], List = sample.List! with { Rows = sample.Others }, Item = null, Fields = null, Tables = sample.Tables?.Where(row => row.StartsWith("Changed | ", StringComparison.Ordinal)).ToList() });
        using var master = TempVault.Secret(_master);
        Assert.Equal(UnlockOutcome.Opened, vaults.Add(path).Session.TryUnlock(path, master.Value));
    }

    /// <summary>
    /// Fills a vault with the drawn rows, the open item's fields, folders and any fields the drawn requests need.
    /// <see cref="ShowSampleCounts"/> supplies the counts for a larger vault without filling it with extra items.
    /// </summary>
    private static void FillFromSample(string path, DrawnSample sample, params DrawnAgentRequest?[] requests)
    {
        var places = sample.Sidebar ?? [];
        // A sectioned place's list holds its sections, Agents' its AI tools, Security's its findings and a project's its stages, not items.
        // A new item's row stands for the item being made, which the vault doesn't hold yet.
        IReadOnlyList<DrawnRow> rows = SectionOf(sample) is null && !IsAgents(sample) && !IsSecurity(sample) && !ChoosesProject(sample) ? [.. sample.List!.Rows!.Where(row => NewItemOf(sample) is null || !row.Selected)] : [];
        var projects = places.Where(place => place.Section == "Projects" && !_fixedPlaces.Contains(place.Place)).ToList();
        var folders = places.Where(place => place.Section == "Folders" && !_fixedPlaces.Contains(place.Place)).ToList();

        // The open item's place, from its Details: "Projects › name" or "Folders › name".
        var location = sample.Table("Location")?.Split(" › ", 2);
        var itemProject = location is ["Projects", var named] ? named : projects.FirstOrDefault()?.Place;
        var itemFolder = OpenFolder(sample);
        var created = DateTime.TryParse(sample.Table("Created"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var day)
            ? day.AddHours(10)
            : _sampleCreated;

        List<string> order = [];
        List<(string Title, string Folder)> intoFolder = [];
        Dictionary<string, int> inProject = new(StringComparer.Ordinal);
        // The listed items that are in no project, each by its name as made, to stand in a project no drawn row is in.
        List<EntryName> outsideProjects = [];

        using (var vault = ClaimedVault.Create(path, _master))
        {
            foreach (var folder in folders)
            {
                Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, folder.Place, out _));
            }

            var openRow = rows.Count > 0 && sample.Item is not null && NewItemOf(sample) is null ? OpenRow(sample) : null;

            foreach (var row in rows)
            {
                var item = sample.Item;
                var open = row == openRow;
                var title = Title(row);
                // The open row drawn with a site's icon in place of its kind's is of the kind its header names; another row drawn so is a site's login.
                var kind = open && row.Icon is null && KindNamed(item?.Sub) is { } headed ? headed
                    : row.Stored && row.Icon is null ? EntryKind.Login
                    : KindOf(row.Icon);
                // A row with the open item's title and no second line is in its folder too, so nothing tells them apart.
                var groupPath = SectionGroup(sample, row)
                    ?? (open || (row.Sub is null && title == item?.Title) ? itemFolder : DrawnFolder(sample, title, folders));

                order.Add(ItemKey(title, open || (row.Sub is null && title == item?.Title) ? Username(sample.Fields) : UsernameOf(row)));

                if (kind == EntryKind.Project)
                {
                    var ownProject = EnvConvention.ProjectOf(groupPath);
                    var project = ownProject ?? (open ? itemProject : projects.FirstOrDefault()?.Place);

                    if (project is null)
                    {
                        throw new InvalidOperationException($"{title} is a project item, but the sample's sidebar has no project");
                    }

                    // An invented variable on an old home item would upgrade to a separate item on opening.
                    List<FieldWrite> fields = open
                        ? [.. (sample.Fields ?? []).Select(field => new FieldWrite(field.Name, ValueOf(field), Protect: field.Hidden, Type: field.Hidden ? FieldType.Secret : FieldType.Text))]
                        : ownProject is null ? [new FieldWrite(VariableName(title), "demo-" + order.Count.ToString(CultureInfo.InvariantCulture), Type: FieldType.Secret)] : [];
                    var variable = new VaultEntry { Title = title, GroupPath = groupPath };

                    if (ownProject is null)
                    {
                        vault.CreateEntry(variable, fields, [Tag(project)]);
                    }
                    else
                    {
                        var name = new EntryName(groupPath, title);
                        vault.CreateEntryAtPath(variable);
                        Assert.True(vault.AddTag(name, Tag(project)));

                        if (fields.Count > 0)
                        {
                            Assert.True(vault.SetFields(name, fields));
                        }
                    }

                    inProject[project] = inProject.GetValueOrDefault(project) + 1;
                }
                else
                {
                    // A row with the open item's title and no second line holds what the open item holds, so nothing tells them apart.
                    var username = row.Sub is null ? (title == item?.Title ? Username(sample.Fields) : null) : UsernameOf(row);
                    var entry = open ? OpenEntry(title, kind, groupPath, sample) : ListedEntry(title, username, kind, order.Count);

                    // A row a search found by its tag carries that tag.
                    if (FoundByTag(row) is { } found && !entry.Tags.Contains(found))
                    {
                        entry.Tags.Add(found);
                    }

                    // The app makes no second item of one name in a folder, so one is made in No folder and moved there as another program would.
                    var alike = !open && groupPath.Length > 0;
                    vault.CreateEntry(entry.Entry with { GroupPath = alike ? string.Empty : groupPath }, entry.Fields, entry.Tags);

                    if (open)
                    {
                        MarkOpenEntry(vault, new EntryName(groupPath, title), sample);
                    }

                    if (alike)
                    {
                        intoFolder.Add((title, groupPath));
                    }

                    if (!open && rows.Count(other => Title(other) == title) == 1)
                    {
                        outsideProjects.Add(new EntryName(alike ? string.Empty : groupPath, title));
                    }

                    // An item a stage tag puts in a project counts in that project's place.
                    foreach (var tagged in entry.Tags.Select(tag => projects.FirstOrDefault(project => tag.StartsWith($"env:{project.Place}:", StringComparison.Ordinal))).OfType<DrawnPlace>())
                    {
                        inProject[tagged.Place] = inProject.GetValueOrDefault(tagged.Place) + 1;
                    }
                }

            }

            if (DeletedNamesake(sample) is { } login)
            {
                vault.CreateEntry(new VaultEntry { Title = login.Title, Username = login.Username }, [], []);
                intoFolder.Add((login.Title, itemFolder));
            }

            // A folded section draws none of its rows, so its folder holds an item of its own, which the fold hides.
            foreach (var folded in (sample.List?.Sections ?? []).Where(section => section.Folded && folders.Any(folder => folder.Place == section.Title) && !rows.Any(row => row.Section == section.Title)))
            {
                var title = $"{folded.Title} note";
                vault.AddEntry(new VaultEntry { Title = title, GroupPath = folded.Title, Notes = "Kept for reference.", Kind = ItemKind.SecureNote });
                order.Add(ItemKey(title, null));
            }

            // A project is the items tagged into it, so a drawn project no drawn row is in is the oldest listed item's too, which a tag puts
            // there without another row; with no such item listed, it is an item of its own. The project chosen on screen is its own stages' items,
            // which its place's seeder writes.
            foreach (var project in projects.Where(project => !project.Selected && !inProject.ContainsKey(project.Place)))
            {
                if (outsideProjects.Count > 0)
                {
                    Assert.True(vault.AddTag(outsideProjects[^1], Tag(project.Place)));
                    outsideProjects.RemoveAt(outsideProjects.Count - 1);
                }
                else
                {
                    var title = $".env.{project.Place}";
                    vault.CreateEntry(new VaultEntry { Title = title }, [new FieldWrite("PORT", "8080", Protect: false, Type: FieldType.Text)], [Tag(project.Place)]);
                    order.Add(ItemKey(title, null));
                }
            }

            if (IsSecurity(sample))
            {
                order.AddRange(AddFindings(vault, sample));
            }

            foreach (var requested in requests.OfType<DrawnAgentRequest>().GroupBy(request => request.Item, StringComparer.Ordinal))
            {
                var fields = requested.Select(request => request.Field).Distinct(StringComparer.Ordinal)
                    .Select(name => new FieldWrite(name, "demo-" + name, Protect: true, Type: FieldType.Secret));
                vault.CreateEntry(new VaultEntry { Title = requested.Key }, [.. fields], []);
                order.Add(ItemKey(requested.Key, null));
            }

            vault.WriteSmartGroups(SavedSearches(sample));

            StarOne(vault, sample);

            // The generator history's kept values, oldest first, each for the listed item of its name or, where none has it, for none.
            foreach (var (kept, index) in (sample.Kept ?? []).Reverse().Select((kept, index) => (kept, index)))
            {
                using var value = new SecretBuffer();
                value.Append("Kq7-generated-" + index.ToString(CultureInfo.InvariantCulture));
                vault.KeepGenerated(value, vault.ReadEntries().FirstOrDefault(entry => entry.Title == kept.Item)?.Uuid);
            }

            vault.Save();
        }

        // When each kept value was kept, oldest first, as the sheet says it by the design's clock in this computer's time zone.
        var keptAt = (sample.Kept ?? []).Reverse().Select(kept => KeptAt(kept.When)).ToList();

        // Newest first in the sample's order, as the list's Recent sort reads it: the open item changed and was last used when its Details
        // say, each row after it a minute older.
        var changed = _sampleNow.UtcDateTime - Ago(sample.Table("Changed"));
        // Each item's place in the order by its title and username, or its title alone; of items alike, each takes the next place, the vault's
        // own order matching the sample's, items in No folder first.
        HashSet<int> placed = [];
        int Place(string key, string titleOnly)
        {
            var at = Enumerable.Range(0, order.Count).FirstOrDefault(i => !placed.Contains(i) && order[i] == key, -1);
            at = at >= 0 ? at : Enumerable.Range(0, order.Count).FirstOrDefault(i => !placed.Contains(i) && order[i] == titleOnly, -1);
            placed.Add(at);
            return at;
        }

        // A row the drawing lists among another vault's keeps its place among both.
        int MinutesOlder(int place) => place >= 0 && place < rows.Count && rows[place].Place is { } among ? among : place;
        // A row above the open item changed after it did.
        var opened = sample.Item is not null && NewItemOf(sample) is null && rows.Count > 0 ? order.IndexOf(ItemKey(Title(OpenRow(sample)), Username(sample.Fields))) : -1;
        var above = _sampleNow.UtcDateTime - _abovesAge;
        DateTime ChangedAt(int place) => (place >= 0 && place < opened && changed < above ? above : changed).AddMinutes(-MinutesOlder(place));

        ForeignEdit.InFile(path, _master, database =>
        {
            foreach (var (title, folder) in intoFolder)
            {
                var moved = database.RootGroup.Entries.First(entry => entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == title);
                database.RootGroup.Entries.Remove(moved);
                database.RootGroup.GetGroups(true).First(group => group.Name == folder).AddEntry(moved, true);
            }

            var generated = database.RootGroup.GetEntries(true).Where(entry => entry.ParentGroup?.Name == "generated" && entry.ParentGroup.ParentGroup?.Name == ReservedGroups.Root).ToList();

            foreach (var (entry, at) in generated.Zip(keptAt))
            {
                entry.CreationTime = at;
                entry.LastModificationTime = at;
            }

            foreach (var entry in database.RootGroup.GetEntries(true).Except(generated))
            {
                var title = entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField);
                var at = ChangedAt(Place(ItemKey(title, entry.Strings.ReadSafe(KeePassLib.PwDefs.UserNameField)), ItemKey(title, null)));
                entry.CreationTime = created;
                entry.LastModificationTime = at;
                entry.LastAccessTime = at.AddSeconds(30);
                entry.UsageCount = 1;
                entry.LocationChanged = at;
            }
        });
    }

    // The sidebar lists Favorites only while an item is starred: one not open, whose header would draw the star, and none where the
    // search's menu would list it among its top items.
    private static void StarOne(Vault vault, DrawnSample sample)
    {
        var entries = vault.ReadEntries();

        if (sample.Sidebar?.Any(place => place.Place == Keypaste.Desktop.Resources.Strings.Favorites) == true && !(sample.SearchFocus && sample.Menus is { Count: > 0 })
            && !vault.ReadTags().Any(tagged => tagged.Tags.Contains(Favorites.Tag))
            && entries.Select(EntryName.Of).LastOrDefault(name => name.Title != sample.Item?.Title && !vault.NameIsShared(name)) is { Title.Length: > 0 } starred)
        {
            Assert.True(vault.AddTag(starred, Favorites.Tag));
        }
    }

    // A kept value's time as the generator history says it, "Today, 08:02", "Yesterday, 09:41" or "11 Dec 2026, 18:20", in this computer's
    // time zone, the one the sheet reads it in.
    private static DateTime KeptAt(string when)
    {
        var today = TimeZoneInfo.ConvertTime(_sampleNow, TimeZoneInfo.Local).Date;
        var (day, clock) = when.Split(", ", 2) is [var d, var c] ? (d, TimeSpan.Parse(c, CultureInfo.InvariantCulture)) : throw new InvalidOperationException($"\"{when}\" is no day and time");
        var date = day == Keypaste.Desktop.Resources.Strings.Today ? today
            : day == Keypaste.Desktop.Resources.Strings.Yesterday ? today.AddDays(-1)
            : DateTime.ParseExact(day, "d MMM yyyy", CultureInfo.InvariantCulture);
        return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(date + clock, DateTimeKind.Unspecified), TimeZoneInfo.Local);
    }

    // The open item's marks as its Details draw them, Left out and Hidden by the app's own words, and its one-time code as drawn.
    private static void MarkOpenEntry(Vault vault, EntryName name, DrawnSample sample)
    {
        if (sample.Table(Keypaste.Desktop.Resources.Strings.SecurityChecks) == Keypaste.Desktop.Resources.Strings.LeftOut)
        {
            Assert.True(vault.SetLeftOutOfChecks(name, leftOut: true));
        }

        if (sample.Table(Keypaste.Desktop.Resources.Strings.BrowserFill) == Keypaste.Desktop.Resources.Strings.Hidden)
        {
            Assert.True(vault.SetHiddenFromBrowsers(name, hidden: true));
        }

        if (sample.Fields?.FirstOrDefault(IsDrawnCode) is { Value: { } code })
        {
            Assert.True(vault.SetTotp(name, SetupGiving(code)));
        }

        HideDrawnNotes(vault, name, sample);
    }

    // A note drawn as dots is one someone hid, as is a key's text, which a drawing shows only while it is held shown.
    private static void HideDrawnNotes(Vault vault, EntryName name, DrawnSample sample)
    {
        foreach (var note in (sample.Fields ?? []).Where(field => field is { Editing: false } && (field.Hidden ? field.Name == "Notes" || field.Type == nameof(FieldType.Note) : field.Type == nameof(FieldType.Note) && field.Value?.StartsWith("-----", StringComparison.Ordinal) == true)))
        {
            Assert.True(vault.SetNoteHidden(name, note.Name, hidden: true));
        }
    }

    // The open item: its standard fields by their drawn names, the rest as fields of their own, its tags from Tags.
    private static (VaultEntry Entry, List<FieldWrite> Fields, List<string> Tags) OpenEntry(string title, EntryKind kind, string groupPath, DrawnSample sample)
    {
        var drawn = sample.Fields ?? [];
        string Value(string name) => drawn.FirstOrDefault(field => field.Name == name) is { } field ? ValueOf(field) : string.Empty;
        string[] standard = ["Username", "Password", "Website", "Notes", "Tags"];
        var entry = new VaultEntry
        {
            Title = title,
            GroupPath = groupPath,
            Kind = ItemKindOf(kind),
            Username = Value("Username"),
            Password = Value("Password"),
            Url = Value("Website"),
            Notes = Value("Notes"),
        };
        var fields = drawn.Where(field => !standard.Contains(field.Name) && !IsDrawnCode(field)).Select(Custom).ToList();
        var tags = Value("Tags").Split(' ', StringSplitOptions.RemoveEmptyEntries).Union(ProjectTags(sample), StringComparer.Ordinal).ToList();
        return (entry, fields, tags);

        FieldWrite Custom(DrawnField field)
        {
            if (field.Type is { } named)
            {
                var type = Enum.Parse<FieldType>(named);
                return new FieldWrite(field.Name, ValueOf(field), Protect: type is FieldType.Secret or FieldType.PrivateKey, Type: type);
            }

            // A plain sample says its text is shown. An untyped, unprotected import would still be masked.
            var plain = field is { Type: null, Plain: true, Editing: false, Placeholder: false, Value: { Length: > 0 } text }
                && !text.All(character => character == '•');
            return new FieldWrite(field.Name, ValueOf(field), Protect: field.Hidden, Type: plain ? FieldType.Text : null);
        }
    }

    // Details' Projects row, "billing › prod protected", comes from the item's stage tags, which its Tags row leaves out.
    private static IEnumerable<string> ProjectTags(DrawnSample sample) =>
        sample.Table("Projects")?.Split(" › ", 2) is [var project, var stage] && ProjectTag.TryFor(project, stage.Split(' ')[0], out var tag, out _) ? [tag] : [];

    // A listed item that isn't open: what its kind holds, with values of its own.
    private static (VaultEntry Entry, List<FieldWrite> Fields, List<string> Tags) ListedEntry(string title, string? username, EntryKind kind, int index)
    {
        var password = $"Kp{index}-v9!Qe7#Lw2@Rz5$Tn8%Xc{index * 7}";
        var entry = kind switch
        {
            EntryKind.Login => new VaultEntry { Title = title, Kind = ItemKind.Login, Username = username ?? "sam", Password = password, Url = title.Contains('.', StringComparison.Ordinal) ? "https://" + title : string.Empty },
            EntryKind.Note => new VaultEntry { Title = title, Kind = ItemKind.SecureNote, Notes = "Kept for reference." },
            EntryKind.Database => new VaultEntry { Title = title, Kind = ItemKind.Database, Username = "postgres", Password = password },
            _ => new VaultEntry { Title = title, Kind = ItemKindOf(kind), Password = password },
        };
        return (entry, [], []);
    }

    // The app's kind that draws a drawn icon, by the one map both read (Theme/Icons/icon-meanings.json, through EntryKinds.Icon).
    private static EntryKind KindOf(string? icon) =>
        icon is null ? EntryKind.Note : Enum.GetValues<EntryKind>().First(kind => EntryKinds.Icon(kind) == icon);

    // The kind a header's line names first, as "Login · Folders › Host" names a login, by the app's own label for each kind.
    private static EntryKind? KindNamed(string? sub) =>
        sub?.Split(" · ", 2)[0] is { } label && Enum.GetValues<EntryKind>().Where(kind => EntryKinds.Label(kind) == label).ToList() is [var kind] ? kind : null;

    private static ItemKind ItemKindOf(EntryKind kind) => kind switch
    {
        EntryKind.Note => ItemKind.SecureNote,
        EntryKind.None => ItemKind.None,
        _ => Enum.Parse<ItemKind>(kind.ToString()),
    };

    // A hidden value is drawn as the fixed dots, so the seeder gives it a value of its own; a plain one is seeded as drawn, and the words an
    // empty row shows in its place are no value.
    private static string ValueOf(DrawnField field) =>
        // A value being typed drawn masked shows a dot per character, so it holds as many.
        field is { Editing: true, Hidden: true, Value: { Length: > 0 } dots } ? string.Concat(Enumerable.Repeat($"demo-{field.Name.ToLowerInvariant()}-4c8b2f", 4))[..dots.Length]
        : field.Hidden ? $"demo-{field.Name.ToLowerInvariant()}-4c8b2f"
        : field.Value is { } value && _emptyRows.Contains(value) ? string.Empty
        : field.Value ?? string.Empty;

    // What the item's own rows say while they hold nothing.
    private static readonly HashSet<string> _emptyRows = new(StringComparer.Ordinal)
    {
        Keypaste.Desktop.Resources.Strings.UsernameOrEmail, Keypaste.Desktop.Resources.Strings.TypeOrGenerateOne,
        Keypaste.Desktop.Resources.Strings.WebAddressStart, Keypaste.Desktop.Resources.Strings.AddANote,
    };

    private static string VariableName(string title) => title.Trim('.').Replace('.', '_').Replace('-', '_').ToUpperInvariant() + "_TOKEN";

    private static string Tag(string project) =>
        ProjectTag.TryFor(project, EnvProfileNames.Default, out var tag, out var invalid) ? tag : throw new InvalidOperationException(invalid);

    private static int? Count(string? drawn) => int.TryParse(drawn, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ? count : null;

    // How long ago a Details row's "1 hour ago, by you", "Just now, by you" or "3 Nov 2026, by you" was, or an hour when it says no time.
    private static TimeSpan Ago(string? drawn)
    {
        var words = (drawn ?? string.Empty).Split(' ', ',');

        if (words.Length >= 3 && words[2] == "ago" && Count(words[0] is "an" or "a" ? "1" : words[0]) is { } amount)
        {
            return words[1].TrimEnd('s') switch
            {
                "minute" => TimeSpan.FromMinutes(amount),
                "hour" => TimeSpan.FromHours(amount),
                "day" => TimeSpan.FromDays(amount),
                "week" => TimeSpan.FromDays(7 * amount),
                "month" => TimeSpan.FromDays(31 * amount),
                _ => TimeSpan.FromHours(1),
            };
        }

        if (words[0] == "Just")
        {
            return TimeSpan.Zero;
        }

        return DateTime.TryParseExact((drawn ?? string.Empty).Split(", ")[0], "d MMM yyyy", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day)
            ? _sampleNow.UtcDateTime - day.AddHours(10)
            : TimeSpan.FromHours(1);
    }
}
