using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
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
/// A state is drawn only when its page is one whose states the seeder shows in full; every other listed state is missing, with the
/// reason, and never stands in another frame.
/// </remarks>
internal static partial class ScreenDrawing
{
    // The design's clock, a Sunday morning, and the day items were created unless a Details row says otherwise.
    private static readonly DateTimeOffset _sampleNow = new(2026, 12, 13, 9, 41, 0, TimeSpan.Zero);

    private static readonly DateTime _sampleCreated = new(2026, 11, 3, 10, 0, 0, DateTimeKind.Utc);

    // The pages whose every state the seeder shows: the main window with one item open.
    private static readonly HashSet<string> _seededPages = new(StringComparer.Ordinal) { "states/main-window.html" };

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
            if (!_seededPages.Contains(file))
            {
                missing[id] = $"the seeder doesn't show {file}'s states yet";
            }
            else if (sample?.List?.Rows is not { Count: > 0 } || sample.Item is null)
            {
                missing[id] = "its sample has no list or open item to seed";
            }
            else
            {
                DrawSeeded(id, sample, output, width, scaling, check);
            }
        }

        return missing;
    }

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

            using var shell = new ShellViewModel(session, directory, authority, clipboard: new FakeClipboard(), clock: clock);
            using var waiting = RequestsWaiting(authority, path, Count(sample.Sidebar?.FirstOrDefault(place => place.Place == "Agents")?.Count) ?? 0, [.. sample.List!.Rows!.Where(row => row.Agent).Select(row => row.Name)], sample.List.Rows![0].Name);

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
            var chosen = sample.List!.Rows!.FirstOrDefault(row => row.Selected)?.Name ?? sample.Item!.Title;
            entries.Selected = entries.Rows.First(row => row.Title == chosen);
            entries.Detail!.IsDetailsOpen = sample.Tables is { Count: > 0 };

            if (sample.Strip is { } sentence)
            {
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.Sentence), sentence);
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.OffersEnd), true);
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.IsShown), true);
            }

            if (sample.Fields?.FirstOrDefault(field => field.Editing) is { } edited)
            {
                entries.Detail.EditPartCommand.Press(ItemParts.Field(edited.Name));
            }

            if (sample.Search is { } typed)
            {
                shell.SearchBar.Run(typed);
            }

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
    /// As many agent requests for the person as Agents counts, each for a row the drawing marks; held until the state is drawn, then
    /// withdrawn.
    /// </summary>
    private static CancellationTokenSource RequestsWaiting(AppAuthority authority, string vault, int count, IReadOnlyList<string> marked, string first)
    {
        CancellationTokenSource stop = new();

        if (count == 0)
        {
            return stop;
        }

        var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        List<Task> asked = [];

        // One connection carries one exchange at a time, so each waiting request comes over its own. The requests name the rows an
        // agent acted on, first to last, or the first row, since the one asked now marks its row as in use and puts it first under Recent.
        var named = marked.Count > 0 ? marked : [first];

        for (var i = 0; i < count; i++)
        {
            var entry = named[i % named.Count];
            var client = Task.Run(async () =>
            {
                var connected = await ApproverClient.TryConnectAsync(serving.Endpoint, TimeSpan.FromSeconds(10), stop.Token).ConfigureAwait(false);
                Assert.NotNull(connected);
                Assert.True((await connected.AttachAsync(new AttachRequest(vault) { Client = new AttachClient("claude-code", "1", "Claude Code") }, stop.Token).ConfigureAwait(false))!.Attached);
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
                    ClientLabel = "Claude Code",
                    Vault = vault,
                    Session = serving.Session,
                },
                stop.Token).AsTask()));

            // The first is the one asked now, so the rest come only once it waits.
            if (i == 0)
            {
                AskedNow(authority, asked);
            }
        }

        return stop;
    }

    // The session asks the person on the window's thread, so it runs while the request comes in. The gate asks one request at a time
    // and the rest wait their turn in the line, which Agents' count doesn't include yet.
    private static void AskedNow(AppAuthority authority, List<Task> asked)
    {
        var until = DateTime.UtcNow.AddSeconds(10);

        while (authority.Activity.Waiting.Count == 0 && DateTime.UtcNow < until)
        {
            WindowInput.Drain();
            Thread.Sleep(20);
        }

        Assert.True(authority.Activity.Waiting.Count > 0, "no agent request waited: " + string.Join("; ", asked.Where(task => task.IsCompleted).Select(task => task.Exception?.InnerException?.Message ?? "answered")));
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

    /// <summary>An agent's release of each row the sample marks, in the vault's audit log, as the list's agent mark reads it.</summary>
    private static void AgentsActed(string home, AppVaultSession session, DrawnSample sample, ManualClock clock)
    {
        var marked = sample.List!.Rows!.Where(row => row.Agent).ToList();

        if (marked.Count == 0)
        {
            return;
        }

        var rows = sample.List.Rows!.Select(row => row.Name).ToList();
        var changed = clock.GetUtcNow() - Ago(sample.Table("Changed"));

        foreach (var row in marked)
        {
            // When the row was last used in the sample's order, so the agent's use keeps the list where the drawing has it.
            Assert.True(AuditLog.TryOpen(KeypasteHome.AuditPath(home), new ManualClock(changed.AddMinutes(-rows.IndexOf(row.Name)).AddSeconds(30)), out var log, out var error), error);

            using (log)
            {
                var field = sample.Item?.Title == row.Name ? sample.Fields?.FirstOrDefault(drawn => drawn.Agent)?.Name ?? "password" : "password";
                Assert.True(log.TryAppend(
                    new AuditRecord
                    {
                        Tool = "request_credential",
                        Client = new AuditClient("claude-code", null, "Claude Code"),
                        Args = AuditArgs.ForCredentialRequest(row.Name, field, "run the newsletter migration"),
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
        var rows = sample.List!.Rows!;
        var item = sample.Item!;
        var projects = places.Where(place => place.Section == "Projects" && !_fixedPlaces.Contains(place.Place)).ToList();
        var folders = places.Where(place => place.Section == "Folders" && !_fixedPlaces.Contains(place.Place)).ToList();
        var total = Count(places.FirstOrDefault(place => place.Place == "All items")?.Count) ?? Count(sample.List.Count) ?? rows.Count;
        var findings = Count(places.FirstOrDefault(place => place.Place == "Security")?.Count) ?? 0;

        // The open item's place, from its Details: "Projects › name" or "Folders › name".
        var location = sample.Table("Location")?.Split(" › ", 2);
        var itemProject = location is ["Projects", var named] ? named : projects.FirstOrDefault()?.Place;
        var itemFolder = location is ["Folders", var folderName] ? folderName : string.Empty;
        var created = DateTime.TryParse(sample.Table("Created"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var day)
            ? day.AddHours(10)
            : _sampleCreated;

        List<string> order = [];
        Dictionary<string, int> inProject = new(StringComparer.Ordinal);
        Dictionary<string, int> inFolder = new(StringComparer.Ordinal);

        using (var vault = ClaimedVault.Create(path, _master))
        {
            foreach (var folder in folders)
            {
                Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, folder.Place, out _));
            }

            foreach (var row in rows)
            {
                var open = row.Name == item.Title;
                var kind = KindOf(row.Icon);
                var groupPath = open ? itemFolder : string.Empty;
                order.Add(row.Name);

                if (kind == EntryKind.Project)
                {
                    var project = open ? itemProject : projects.FirstOrDefault()?.Place;

                    if (project is null)
                    {
                        throw new InvalidOperationException($"{row.Name} is a project item, but the sample's sidebar has no project");
                    }

                    var fields = open
                        ? (sample.Fields ?? []).Select(field => new FieldWrite(field.Name, ValueOf(field), Protect: field.Hidden, Type: field.Hidden ? FieldType.Secret : FieldType.Text)).ToList()
                        : [new FieldWrite(VariableName(row.Name), "demo-" + order.Count.ToString(CultureInfo.InvariantCulture), Type: FieldType.Secret)];
                    vault.CreateEntry(new VaultEntry { Title = row.Name, GroupPath = groupPath }, fields, [Tag(project)]);
                    inProject[project] = inProject.GetValueOrDefault(project) + 1;
                }
                else
                {
                    var entry = open ? OpenEntry(row.Name, kind, groupPath, sample.Fields ?? []) : ListedEntry(row.Name, kind, order.Count);
                    vault.CreateEntry(entry.Entry, entry.Fields, entry.Tags);
                }

                inFolder[groupPath] = inFolder.GetValueOrDefault(groupPath) + 1;
            }

            foreach (var project in projects)
            {
                for (var i = inProject.GetValueOrDefault(project.Place); i < (Count(project.Count) ?? 0); i++)
                {
                    var title = $".env.{project.Place}-{i + 1}";
                    vault.CreateEntry(new VaultEntry { Title = title }, [new FieldWrite("PORT", "8080", Protect: false, Type: FieldType.Text)], [Tag(project.Place)]);
                    order.Add(title);
                }
            }

            foreach (var folder in folders)
            {
                for (var i = inFolder.GetValueOrDefault(folder.Place); i < (Count(folder.Count) ?? 0); i++)
                {
                    var title = $"{folder.Place} note {i + 1}";
                    vault.AddEntry(new VaultEntry { Title = title, GroupPath = folder.Place, Notes = "Kept for reference.", Kind = ItemKind.SecureNote });
                    order.Add(title);
                }
            }

            for (var i = 1; order.Count < total; i++)
            {
                var weak = i <= findings ? _weakPasswords[(i - 1) % _weakPasswords.Length] : null;
                var title = $"site{i}.example";
                vault.AddEntry(new VaultEntry { Title = title, Username = "sam", Password = weak ?? $"Kq{i}-v9!Qe7#Lw2@Rz5$Tn8%Xc{i}", Url = $"https://{title}", Kind = ItemKind.Login });
                order.Add(title);
            }

            vault.Save();
        }

        // Newest first in the sample's order, as the list's Recent sort reads it: the open item changed and was last used when its Details
        // say, each row after it a minute older.
        var changed = _sampleNow.UtcDateTime - Ago(sample.Table("Changed"));
        ForeignEdit.InFile(path, _master, database =>
        {
            foreach (var entry in database.RootGroup.GetEntries(true))
            {
                var at = changed.AddMinutes(-order.IndexOf(entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField)));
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
    private static (VaultEntry Entry, List<FieldWrite> Fields, List<string> Tags) ListedEntry(string title, EntryKind kind, int index)
    {
        var password = $"Kp{index}-v9!Qe7#Lw2@Rz5$Tn8%Xc{index * 7}";
        var entry = kind switch
        {
            EntryKind.Login => new VaultEntry { Title = title, Kind = ItemKind.Login, Username = "sam", Password = password, Url = title.Contains('.', StringComparison.Ordinal) ? "https://" + title : string.Empty },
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

    // A hidden value is drawn as the fixed dots, so the seeder gives it a value of its own; a plain one is seeded as drawn.
    private static string ValueOf(DrawnField field) => field.Hidden ? $"demo-{field.Name.ToLowerInvariant()}-4c8b2f" : field.Value ?? string.Empty;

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
