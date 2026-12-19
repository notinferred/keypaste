using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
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
/// with one listed item open. Every other listed state is missing, with the reason, and never stands in another frame.
/// </remarks>
internal static partial class ScreenDrawing
{
    // The design's clock, a Sunday morning, and the day items were created unless a Details row says otherwise.
    private static readonly DateTimeOffset _sampleNow = new(2026, 12, 13, 9, 41, 0, TimeSpan.Zero);

    private static readonly DateTime _sampleCreated = new(2026, 11, 3, 10, 0, 0, DateTimeKind.Utc);

    // The pages whose states the seeder shows from their samples: the main window, and the item pane's pages, its login item, same-named
    // items and its field types.
    private static readonly HashSet<string> _seededPages = new(StringComparer.Ordinal)
    {
        "states/main-window.html",
        "app-additions-2026-12-17/screens/A10-login-item.html",
        "app-additions-2026-12-17/screens/A11-same-name.html",
        "app-additions-2026-12-17/screens/A13-search.html",
        "app-additions-2026-12-17/screens/A14-search-filter.html",
        "app-additions-2026-12-17/screens/A15-saved-search-editor.html",
        "final-2026-12-13/screens/403-search-no-results.html",
    };

    // The final pass's field pages, one state each, which the item pane shows.
    private static readonly System.Text.RegularExpressions.Regex _fieldPages = new(@"^final-2026-12-13/screens/11(0[1-7]|1[0-7])[a-z]?-");

    // What a drawing shows beyond its sample, which the seeder can't give yet: an ask, a review or a toast that only an action brings up.
    private static readonly Dictionary<string, string> _beyondSample = new(StringComparer.Ordinal)
    {
        ["A10-login-item--rotate"] = "the rotate ask comes from Rotate, which the sample doesn't record",
        ["A10-login-item--delete-field"] = "the delete-field ask comes from a field's menu, which the sample doesn't record",
        ["A10-login-item--paste-env-one"] = "the paste into Add field isn't in the sample, which lists the pasted line as a stored field",
        ["A10-login-item--paste-env-lines"] = "the paste review isn't in the sample, which lists the pasted lines as stored fields",
        ["A10-login-item--paste-env-added"] = "the pasted fields' changed marks aren't in the sample",
        ["A10-login-item--leaves-protected-stage"] = "the tag edit that removes the stage tag isn't in the sample",
        ["1101b-add-field-row"] = "the field being added isn't in the sample, which lists it as a stored field",
        ["1102-add-field-guess"] = "the field being added and its guessed type aren't in the sample, which lists it as a stored field",
        ["1103-add-field-sheet"] = "the Add field sheet isn't in the sample",
        ["A11-same-name--moved-to-trash"] = "the Trash toast comes from a delete, which the sample doesn't record",
    };

    // The Details rows the seeder writes: where the item is, the agents that used it, its projects and its times.
    private static readonly HashSet<string> _seededTables = new(StringComparer.Ordinal) { "Location", "Agents", "Projects", "Created", "Changed" };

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
    internal static IReadOnlyDictionary<string, string> DrawSeededStates(string list, string output, int width = _width, double scaling = 1, Action<Window, string>? check = null)
    {
        Dictionary<string, string> missing = new(StringComparer.Ordinal);

        foreach (var (id, file, sample) in DrawnSample.Read(list))
        {
            if (Unseeded(id, file, sample) is { } reason)
            {
                missing[id] = reason;
            }
            else
            {
                try
                {
                    if (IsAgents(sample))
                    {
                        DrawAgentsSeeded(id, sample!, output, width, scaling, check);
                    }
                    else if (IsSecurity(sample))
                    {
                        DrawSecuritySeeded(id, sample!, output, width, scaling, check);
                    }
                    else if (SectionOf(sample) is { } section)
                    {
                        DrawPlaceSeeded(id, sample!, section, output, width, scaling, check);
                    }
                    else
                    {
                        DrawSeeded(id, sample!, output, width, scaling, check);
                    }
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
        if (IsAgents(sample))
        {
            return AgentsUnseeded(id, sample!);
        }

        if (IsSecurity(sample))
        {
            return SecurityUnseeded(id, sample!);
        }

        if (SectionOf(sample) is not null)
        {
            return PlaceUnseeded(id, sample!);
        }

        if (!_seededPages.Contains(file) && !_fieldPages.IsMatch(file))
        {
            return $"the seeder doesn't show {file}'s states yet";
        }

        if (_beyondSample.TryGetValue(id, out var beyond))
        {
            return beyond;
        }

        if (sample?.List?.Rows is not { Count: > 0 } rows || sample.Item is not { } item)
        {
            return "its sample has no list or open item to seed";
        }

        if (sample.Sidebar?.FirstOrDefault(place => place.Selected) is { Place: not "All items" } place)
        {
            return $"the seeder opens All items, and this state's list is {place.Place}";
        }

        if (!rows.Any(row => row.Selected || Title(row) == item.Title))
        {
            return "its open item isn't in the list, as a new item's isn't";
        }

        if (sample.Scope is { } scope)
        {
            return $"its search looks in {scope}, a choice the seeder's one vault on All items doesn't offer";
        }

        // The menus the seeder opens: the search field's, while it holds the keyboard, and a saved search's rule.
        if (sample.Menus is { Count: > 0 } && !sample.SearchFocus && sample.Sheet?.Conditions is null)
        {
            return "it draws an open menu, which the seeder doesn't open";
        }

        if (sample.Sheet is { Conditions: null } sheet)
        {
            return $"its sheet \"{sheet.Title}\" isn't a saved search's, the one sheet the seeder opens";
        }

        if (sample.Tables?.Any(row => row.StartsWith("Generated ", StringComparison.Ordinal)) == true)
        {
            return "its Generated passwords come from the generator's history, which the sample doesn't record";
        }

        if (sample.Tables?.Select(row => row.Split(" | ", 2)[0]).FirstOrDefault(name => !_seededTables.Contains(name)) is { } table)
        {
            return $"its Details row \"{table}\" isn't one the seeder writes";
        }

        return sample.Fields?.FirstOrDefault(field => _specialFields.Contains(field.Name)) is { } special
            ? $"its {special.Name} field needs a value of that type, which the sample doesn't give"
            : null;
    }

    // A row's item title: a row drawn with a second line holds it after the name, as the list tells same-named items apart.
    private static string Title(DrawnRow row) =>
        row.Sub is { Length: > 0 } sub && row.Name.EndsWith(" " + sub, StringComparison.Ordinal) ? row.Name[..^(sub.Length + 1)] : row.Name;

    // A listed item's folder where an open menu says it, "staging-environment in imports" as the search's menu words it; else the top level.
    private static string DrawnFolder(DrawnSample sample, string title, IReadOnlyList<DrawnPlace> folders) =>
        folders.FirstOrDefault(folder => sample.Menus?.Any(menu => menu.Contains(title + " " + Keypaste.Desktop.Resources.UseText.InFolder(folder.Place))) == true)?.Place ?? string.Empty;

    // The open item's folder, from its Details' Location: "Folders › Host", or "Personal › Host" in the vault's own name; empty at the top.
    private static string OpenFolder(DrawnSample sample) =>
        sample.Table("Location")?.Split(" › ", 2) is [var under, var folder] && (under == "Folders" || under == (sample.Vault ?? "Personal")) ? folder : string.Empty;

    // A row's second line naming the tag a search found it by, as the list words it ("tag env"), or null.
    private static string? FoundByTag(DrawnRow row) =>
        Keypaste.Desktop.Resources.Strings.MatchedTagValue.Split("{0}") is [var before, var after] && row.Sub is { } sub && sub.Length > before.Length + after.Length
            && sub.StartsWith(before, StringComparison.Ordinal) && sub.EndsWith(after, StringComparison.Ordinal)
            ? sub[before.Length..^after.Length]
            : null;

    // A row's second line as the username that tells it from another of its name, unless it gives why a search found it.
    private static string? UsernameOf(DrawnRow row) => FoundByTag(row) is null ? row.Sub : null;

    // The row of the open item: the one drawn selected, or the first with its title.
    private static DrawnRow OpenRow(DrawnSample sample) =>
        sample.List!.Rows!.FirstOrDefault(row => row.Selected) ?? sample.List.Rows!.First(row => Title(row) == sample.Item!.Title);

    // The path an agent names a row's item by: the open item's folder from its Details, every other row at the top.
    private static string EntryPath(DrawnSample sample, DrawnRow row) =>
        row == OpenRow(sample) && OpenFolder(sample) is { Length: > 0 } folder ? folder + "/" + Title(row) : Title(row);

    // An item by its title and, where two share it, its username.
    private static string ItemKey(string title, string? username) => username is { Length: > 0 } ? title + "\n" + username : title;

    private static string? Username(IReadOnlyList<DrawnField>? fields) => fields?.FirstOrDefault(field => field.Name == "Username") is { } field ? ValueOf(field) : null;

    // The part a drawn field's edit opens: the item's own rows by the app's names for them, any other field by its name.
    private static string Part(string field) => field switch
    {
        "Username" => ItemParts.Username,
        "Password" => ItemParts.Password,
        "Website" => ItemParts.Url,
        "Notes" => ItemParts.Notes,
        "Tags" => ItemParts.Tags,
        _ => ItemParts.Field(field),
    };

    private static void DrawSeeded(string id, DrawnSample sample, string output, int width, double scaling, Action<Window, string>? check)
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-drawn-state-").FullName;

        try
        {
            var path = Path.Combine(directory, (sample.Vault ?? "Personal") + ".kdbx");
            FillFromSample(path, sample);

            var clock = new ManualClock(_sampleNow);
#pragma warning disable CA2000 // The authority owns the session it serves and disposes it.
            using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: directory), null, () => new HoldsEveryAsk());
#pragma warning restore CA2000
            var session = authority.Session;

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
            }

            AgentsActed(directory, session, sample, clock);

            // "1 hour ago, by you": the person made the item's last change in the pane, as this run would know.
            if (sample.Table("Changed")?.EndsWith(", by you", StringComparison.Ordinal) == true)
            {
                using var read = session.Read();
                var open = OpenRow(sample);
                var folder = OpenFolder(sample);
                foreach (var entry in read.Vault!.ReadEntries().Where(entry => entry.Title == Title(open) && entry.GroupPath == folder && entry.Uuid is not null))
                {
                    // The person's change is the item's last, as the vault stamped it.
                    session.NotePersonChanged(entry.Uuid!, read.Vault.ReadTimes(new EntryName(entry.GroupPath, entry.Title) { Uuid = entry.Uuid })?.Modified);
                }
            }

            using var shell = new ShellViewModel(session, directory, authority, clipboard: new FakeClipboard(), clock: clock);
            // A waiting request marks the row it asks for, so requests wait only where the drawing marks a row.
            var asking = sample.List!.Rows!.Any(row => row.Agent) ? Count(sample.Sidebar?.FirstOrDefault(place => place.Place == "Agents")?.Count) ?? 0 : 0;
            using var waiting = RequestsWaiting(authority, path, asking, [.. sample.List!.Rows!.Where(row => row.Agent).Select(row => EntryPath(sample, row))], EntryPath(sample, sample.List.Rows!.First(row => sample.List.Rows!.Count(other => Title(other) == Title(row)) == 1)));

            // The shell reads the agents' state on its status tick.
            clock.Advance(TimeSpan.FromSeconds(1));
            shell.EntryActivity?.Refresh();
            var window = new MainWindow { Width = width, Height = _height };
            window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
            window.Show();

            if (scaling != 1)
            {
                window.SetRenderScaling(scaling);
            }

            shell.Current = Destinations.Of(DestinationKind.Entries);
            var entries = Assert.IsType<EntriesViewModel>(shell.Content);
            var chosen = OpenRow(sample);
            // Of rows that share its title, the one at its place among them, as the list keeps the sample's order.
            var sameTitled = sample.List!.Rows!.Where(row => Title(row) == Title(chosen)).ToList();
            entries.Selected = entries.Rows.Where(row => row.Title == Title(chosen) && (UsernameOf(chosen) is not { } named || row.Username == named)).ElementAt(UsernameOf(chosen) is null ? sameTitled.IndexOf(chosen) : 0);

            if (sample.Strip is { } sentence)
            {
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.Sentence), sentence);
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.OffersEnd), true);
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.IsShown), true);
            }

            if (sample.Fields?.FirstOrDefault(field => field.Editing) is { } edited)
            {
                entries.Detail!.EditPartCommand.Press(Part(edited.Name));
            }

            ShowSearch(window, shell, sample);
            WindowInput.Drain();

            if (sample.Fields?.FirstOrDefault(field => field.Hover) is { } hovered)
            {
                WindowInput.Hover(window, window.GetVisualDescendants().OfType<FieldRow>().First(row => row.IsEffectivelyVisible && row.Label == hovered.Name));
            }

            Save(window, output, id);
            check?.Invoke(window, id);
            window.Close();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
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
    /// As many agent requests for the person as Agents counts, each for a row the drawing marks; held until the state is drawn, then
    /// withdrawn. The requests come from <paramref name="asker"/>, the tool's label, or Claude Code by its name unless given.
    /// </summary>
    private static CancellationTokenSource RequestsWaiting(AppAuthority authority, string vault, int count, IReadOnlyList<string> marked, string first, string? asker = null)
    {
        CancellationTokenSource stop = new();

        if (count == 0)
        {
            return stop;
        }

        var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        List<Task<CredentialReply?>> asked = [];

        // One connection carries one exchange at a time, so each waiting request comes over its own. The requests name the rows an
        // agent acted on, first to last, or the first row whose title no other row shares, since the one asked now marks its row as in use and puts it first under Recent.
        var named = marked.Count > 0 ? marked : [first];

        for (var i = 0; i < count; i++)
        {
            var entry = named[i % named.Count];
            var client = Task.Run(async () =>
            {
                var connected = await ApproverClient.TryConnectAsync(serving.Endpoint, TimeSpan.FromSeconds(10), stop.Token).ConfigureAwait(false);
                Assert.NotNull(connected);
                Assert.True((await connected.AttachAsync(new AttachRequest(vault) { Client = new AttachClient("claude-code", "1", asker ?? "Claude Code") }, stop.Token).ConfigureAwait(false))!.Attached);
                return connected;
            }).GetAwaiter().GetResult();
            stop.Token.Register(() => client.DisposeAsync().AsTask().GetAwaiter().GetResult());
            asked.Add(Task.Run(() => client.RequestAsync(
                new CredentialRequest
                {
                    Entry = entry,
                    Field = "password",
                    Reason = "run the newsletter migration",
                    Exposure = ["**"],
                    ClientName = "claude-code",
                    ClientLabel = asker ?? "Claude Code",
                    Vault = vault,
                    Session = serving.Session,
                },
                stop.Token).AsTask()));

            // The first is the one asked now, so the rest come only once it waits, and each joins the line behind the one before.
            InLine(authority, asked, i + 1);
        }

        return stop;
    }

    // The session asks the person on the window's thread, so it runs while the request comes in; the gate asks one request at a time
    // and the rest wait their turn in the line.
    private static void InLine(AppAuthority authority, List<Task<CredentialReply?>> asked, int count)
    {
        var until = DateTime.UtcNow.AddSeconds(10);

        while (authority.Activity.InLine < count && DateTime.UtcNow < until)
        {
            WindowInput.Drain();
            Thread.Sleep(20);
        }

        Assert.True(authority.Activity.InLine == count, $"{authority.Activity.InLine} of {count} agent requests waited: " + string.Join("; ", asked.Where(task => task.IsCompleted).Select(task => task.Exception?.InnerException?.Message ?? "answered " + System.Text.Json.JsonSerializer.Serialize(((Task<CredentialReply?>)task).Result))));
    }

    /// <summary>The person, who answers no request while a state is drawn.</summary>
    private sealed class HoldsEveryAsk : IApprovalChannel
    {
        public async ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return ApprovalAnswer.Denied;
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
        var open = OpenRow(sample);

        // When each marked row was last used in the sample's order, so the agent's use keeps the list where the drawing has it.
        // The open item's releases are the Agents row's own where Details draws one.
        var counted = sample.Table("Agents") is not null;
        List<(DrawnRow Row, DateTimeOffset At)> releases = [.. rows.Where(row => row.Agent && !(counted && row == open)).Select(row => (row, changed.AddMinutes(-rows.IndexOf(row)).AddSeconds(30)))];

        // "Claude Code · 25 minutes ago · 2 times": that many releases, the last that long ago.
        if (sample.Table("Agents")?.Split(" · ") is [_, var ago, var times] && (times == "once" ? 1 : Count(times.Split(' ')[0])) is { } count)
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
                        Client = new AuditClient("claude-code", null, "Claude Code"),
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

    /// <summary>
    /// Fills a new vault with what a sample shows: its listed rows newest first, the open item with its drawn fields, each project's and
    /// folder's count of items, Security's count of weak passwords, and older items up to All items' count.
    /// </summary>
    private static void FillFromSample(string path, DrawnSample sample)
    {
        var places = sample.Sidebar ?? [];
        // A sectioned place's list holds its sections, Agents' its AI tools and Security's its findings, not items.
        IReadOnlyList<DrawnRow> rows = SectionOf(sample) is null && !IsAgents(sample) && !IsSecurity(sample) ? sample.List!.Rows! : [];
        var item = sample.Item!;
        var projects = places.Where(place => place.Section == "Projects" && !_fixedPlaces.Contains(place.Place)).ToList();
        var folders = places.Where(place => place.Section == "Folders" && !_fixedPlaces.Contains(place.Place)).ToList();
        var total = Count(places.FirstOrDefault(place => place.Place == "All items")?.Count) ?? Count(sample.List!.Count) ?? rows.Count;
        var findings = Count(places.FirstOrDefault(place => place.Place == "Security")?.Count) ?? 0;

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
        Dictionary<string, int> inFolder = new(StringComparer.Ordinal);

        using (var vault = ClaimedVault.Create(path, _master))
        {
            foreach (var folder in folders)
            {
                Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, folder.Place, out _));
            }

            var openRow = rows.Count > 0 ? OpenRow(sample) : null;

            foreach (var row in rows)
            {
                var open = row == openRow;
                var title = Title(row);
                var kind = KindOf(row.Icon);
                // A row with the open item's title and no second line is in its folder too, so nothing tells them apart.
                var groupPath = open || (row.Sub is null && title == item.Title) ? itemFolder : DrawnFolder(sample, title, folders);
                order.Add(ItemKey(title, open || (row.Sub is null && title == item.Title) ? Username(sample.Fields) : UsernameOf(row)));

                if (kind == EntryKind.Project)
                {
                    var project = open ? itemProject : projects.FirstOrDefault()?.Place;

                    if (project is null)
                    {
                        throw new InvalidOperationException($"{title} is a project item, but the sample's sidebar has no project");
                    }

                    var fields = open
                        ? (sample.Fields ?? []).Select(field => new FieldWrite(field.Name, ValueOf(field), Protect: field.Hidden, Type: field.Hidden ? FieldType.Secret : FieldType.Text)).ToList()
                        : [new FieldWrite(VariableName(title), "demo-" + order.Count.ToString(CultureInfo.InvariantCulture), Type: FieldType.Secret)];
                    vault.CreateEntry(new VaultEntry { Title = title, GroupPath = groupPath }, fields, [Tag(project)]);
                    inProject[project] = inProject.GetValueOrDefault(project) + 1;
                }
                else
                {
                    // A row with the open item's title and no second line holds what the open item holds, so nothing tells them apart.
                    var username = row.Sub is null ? (title == item.Title ? Username(sample.Fields) : null) : UsernameOf(row);
                    var entry = open ? OpenEntry(title, kind, groupPath, sample.Fields ?? []) : ListedEntry(title, username, kind, order.Count);

                    // A row a search found by its tag carries that tag.
                    if (FoundByTag(row) is { } found && !entry.Tags.Contains(found))
                    {
                        entry.Tags.Add(found);
                    }

                    // The app makes no second item of one name in a folder, so one is made at the top and moved there as another program would.
                    var alike = !open && groupPath.Length > 0;
                    vault.CreateEntry(entry.Entry with { GroupPath = alike ? string.Empty : groupPath }, entry.Fields, entry.Tags);

                    if (alike)
                    {
                        intoFolder.Add((title, groupPath));
                    }

                    // An item a stage tag puts in a project counts in that project's place.
                    foreach (var tagged in entry.Tags.Select(tag => projects.FirstOrDefault(project => tag.StartsWith($"env:{project.Place}:", StringComparison.Ordinal))).OfType<DrawnPlace>())
                    {
                        inProject[tagged.Place] = inProject.GetValueOrDefault(tagged.Place) + 1;
                    }
                }

                inFolder[groupPath] = inFolder.GetValueOrDefault(groupPath) + 1;
            }

            foreach (var project in projects)
            {
                for (var i = inProject.GetValueOrDefault(project.Place); i < (Count(project.Count) ?? 0); i++)
                {
                    var title = $".env.{project.Place}-{i + 1}";
                    vault.CreateEntry(new VaultEntry { Title = title }, [new FieldWrite("PORT", "8080", Protect: false, Type: FieldType.Text)], [Tag(project.Place)]);
                    order.Add(ItemKey(title, null));
                }
            }

            foreach (var folder in folders)
            {
                for (var i = inFolder.GetValueOrDefault(folder.Place); i < (Count(folder.Count) ?? 0); i++)
                {
                    var title = $"{folder.Place} note {i + 1}";
                    vault.AddEntry(new VaultEntry { Title = title, GroupPath = folder.Place, Notes = "Kept for reference.", Kind = ItemKind.SecureNote });
                    order.Add(ItemKey(title, null));
                }
            }

            for (var i = 1; order.Count < total; i++)
            {
                var weak = i <= findings ? _weakPasswords[(i - 1) % _weakPasswords.Length] : null;
                var title = $"site{i}.example";
                vault.AddEntry(new VaultEntry { Title = title, Username = "sam", Password = weak ?? $"Kq{i}-v9!Qe7#Lw2@Rz5$Tn8%Xc{i}", Url = $"https://{title}", Kind = ItemKind.Login });
                order.Add(ItemKey(title, null));
            }

            vault.WriteSmartGroups(SavedSearches(sample));
            vault.Save();
        }

        // Newest first in the sample's order, as the list's Recent sort reads it: the open item changed and was last used when its Details
        // say, each row after it a minute older.
        var changed = _sampleNow.UtcDateTime - Ago(sample.Table("Changed"));
        // Each item's place in the order by its title and username, or its title alone; of items alike, each takes the next place, the vault's
        // own order matching the sample's, the top level's items first.
        HashSet<int> placed = [];
        int Place(string key, string titleOnly)
        {
            var at = Enumerable.Range(0, order.Count).FirstOrDefault(i => !placed.Contains(i) && order[i] == key, -1);
            at = at >= 0 ? at : Enumerable.Range(0, order.Count).FirstOrDefault(i => !placed.Contains(i) && order[i] == titleOnly, -1);
            placed.Add(at);
            return at;
        }

        ForeignEdit.InFile(path, _master, database =>
        {
            foreach (var (title, folder) in intoFolder)
            {
                var moved = database.RootGroup.Entries.First(entry => entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == title);
                database.RootGroup.Entries.Remove(moved);
                database.RootGroup.GetGroups(true).First(group => group.Name == folder).AddEntry(moved, true);
            }

            foreach (var entry in database.RootGroup.GetEntries(true))
            {
                var title = entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField);
                var at = changed.AddMinutes(-Place(ItemKey(title, entry.Strings.ReadSafe(KeePassLib.PwDefs.UserNameField)), ItemKey(title, null)));
                entry.CreationTime = created;
                entry.LastModificationTime = at;
                entry.LastAccessTime = at.AddSeconds(30);
                entry.UsageCount = 1;
                entry.LocationChanged = at;
            }
        });
    }

    // The open item: its standard fields by their drawn names, the rest as fields of their own, its tags from Tags.
    private static (VaultEntry Entry, List<FieldWrite> Fields, List<string> Tags) OpenEntry(string title, EntryKind kind, string groupPath, IReadOnlyList<DrawnField> drawn)
    {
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
        var fields = drawn.Where(field => !standard.Contains(field.Name)).Select(field => new FieldWrite(field.Name, ValueOf(field), Protect: field.Hidden)).ToList();
        var tags = Value("Tags").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        return (entry, fields, tags);
    }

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

    private static ItemKind ItemKindOf(EntryKind kind) => kind switch
    {
        EntryKind.Note => ItemKind.SecureNote,
        EntryKind.None => ItemKind.None,
        _ => Enum.Parse<ItemKind>(kind.ToString()),
    };

    // A hidden value is drawn as the fixed dots, so the seeder gives it a value of its own; a plain one is seeded as drawn, and the words an
    // empty row shows in its place are no value.
    private static string ValueOf(DrawnField field) =>
        field.Hidden ? $"demo-{field.Name.ToLowerInvariant()}-4c8b2f"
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

    // How long ago a Details row's "1 hour ago, by you" was, or an hour when it says no time.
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
                _ => TimeSpan.FromHours(1),
            };
        }

        return TimeSpan.FromHours(1);
    }
}
