using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The drawn states of Security: the seeder fills the vault the sidebar counts, writes the activity log's rows the sample lists as
/// the records keypaste would have written for them, and opens the section the list marks: a finding, Shared links or the activity log.
/// </summary>
internal static partial class ScreenDrawing
{
    // What Security's drawings show beyond their samples, which the seeder can't give yet.
    private static readonly Dictionary<string, string> _beyondSecuritySample = new(StringComparer.Ordinal)
    {
    };

    // A drawn log row's sentence, and its result after the last " · ".
    private static readonly Regex _logRow = new(@"^(?<what>.*?)(?: · (?<result>[^·]+))?$", RegexOptions.CultureInvariant);

    /// <summary>Whether a state's list is Security's.</summary>
    private static bool IsSecurity(DrawnSample? sample) => SelectedPlace(sample) == Keypaste.Desktop.Resources.Strings.Security;

    /// <summary>Why the seeder can't show a Security state from its sample, or null when it can.</summary>
    private static string? SecurityUnseeded(string id, DrawnSample sample)
    {
        if (_beyondSecuritySample.TryGetValue(id, out var beyond))
        {
            return beyond;
        }

        if (sample.List?.Kinds is { } scope)
        {
            return $"its findings span {scope}, a second vault the seeder doesn't open";
        }

        return sample.Menus is { Count: > 0 } ? "it draws an open menu, which the seeder doesn't open" : null;
    }

    private static void DrawSecuritySeeded(string id, DrawnSample sample, string output, int width, double scaling, Action<Window, string>? check)
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-drawn-state-").FullName;
        var userProfile = Environment.GetEnvironmentVariable("HOME");
        Environment.SetEnvironmentVariable("HOME", directory);

        try
        {
            var path = Path.Combine(Directory.CreateDirectory(Path.Combine(directory, "Documents")).FullName, (sample.Vault ?? "Personal") + ".kdbx");
            FillFromSample(path, sample);
            var steps = _steps.GetValueOrDefault(id);
            steps?.Vault?.Invoke(path, sample);
            var chosen = sample.List?.Rows?.Concat(sample.Others).FirstOrDefault(row => row.Selected)?.Name;
            using var shares = new FakeShareServer { Now = _sampleNow };

            if (chosen == Keypaste.Desktop.Resources.Strings.SharedLinks)
            {
                KeepLinks(path, shares);
            }

            // The drawing's times are its own clock's, so the log reads them in the same zone.
            var clock = new ManualClock(_sampleNow) { Zone = TimeZoneInfo.Utc };
            using var vaults = VaultsOf(directory, clock);
            var authority = vaults.InView.Authority!;
            var session = vaults.InView.Session;

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
            }

            OpenBeside(vaults, sample, directory);

            WriteLog(directory, session.Identity!.Key, sample.Log ?? []);

            string first;

            using (var read = session.Read())
            {
                first = read.Vault!.ReadEntries()[0].Title;
            }

            var clipboard = new FakeClipboard();
            using var shell = new ShellViewModel(session, directory, authority, clipboard: clipboard, clock: clock, post: UiThread.Post) { ShareTransport = shares, Vaults = sample.Others.Count > 0 ? vaults : null };
            // Agents' count is the requests waiting for the person; with no item list they ask for the vault's first item.
            using var waiting = RequestsWaiting(authority, path, Count(sample.Sidebar?.FirstOrDefault(place => place.Place == Keypaste.Desktop.Resources.Strings.Agents)?.Count) ?? 0, [], first);
            clock.Advance(TimeSpan.FromSeconds(1));
            var window = new MainWindow { Width = width, Height = _height };
            window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
            window.Show();

            if (scaling != 1)
            {
                window.SetRenderScaling(scaling);
            }

            shell.Current = Destinations.Of(
                chosen == Keypaste.Desktop.Resources.Strings.ActivityLog ? DestinationKind.Log
                : chosen == Keypaste.Desktop.Resources.Strings.SharedLinks ? DestinationKind.Sharing
                : DestinationKind.Recommendations);
            WindowInput.Drain();

            if (shell.Content is LogViewModel log)
            {
                ShowLog(log, sample);
            }

            // The finding the list marks, once the check has found it.
            if (shell.Content is RecommendationsViewModel security)
            {
                Settle(security.Checking);
                WindowInput.Drain();

                // Another vault's findings join the list once its own check is done.
                if (sample.Others.Count > 0)
                {
                    Until(() => security.Sections.Any(section => section.Finding is not null && section.Title == chosen));
                }

                security.ChosenSection = security.Sections.FirstOrDefault(section => section.Finding is not null && section.Title == chosen) ?? security.ChosenSection;
                WindowInput.Drain();
            }

            Settle(Task.Delay(200));

            var drawing = new Drawing(sample, window, shell, session, clipboard, clock, directory);
            steps?.Show?.Invoke(drawing);
            ShowStrip(shell, session, sample);
            ShowSampleCounts(window, shell, sample);
            var over = drawing.Over;

            if (DrawnMenu(sample) is { } lines)
            {
                over.Add(OpenMenuOf(window, lines) ?? throw new UnseededException($"its menu \"{lines[0]}\" is none the window's buttons open"));
            }

            Save(window, output, id, over: over);
            drawing.Ended.ForEach(end => end());
            check?.Invoke(window, id);
            window.Close();
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", userProfile);
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// The items behind the findings Security's list draws, by the heading each is under: a password the drawn number of logins share, named
    /// as its page names them; a weak password on a login named as its row; a key left in an item's notes. A kind keypaste doesn't check,
    /// such as Old or Exposed in a breach, has none. Returns each item's key in the order written.
    /// </summary>
    private static List<string> AddFindings(Vault vault, DrawnSample sample)
    {
        List<string> written = [];
        var weak = 0;

        foreach (var row in sample.List?.Rows ?? [])
        {
            if (row.Heading == Keypaste.Desktop.Resources.Strings.Reused && Regex.Match(row.Name, @"^Password used by (?<logins>\d+) logins$") is { Success: true } reused)
            {
                var logins = int.Parse(reused.Groups["logins"].Value, CultureInfo.InvariantCulture);
                var names = row.Selected && sample.Item?.Logins is { } drawn ? drawn : [];

                for (var i = 0; i < logins; i++)
                {
                    var title = i < names.Count ? names[i] : $"shared{i + 1}.example";
                    vault.AddEntry(new VaultEntry { Title = title, Username = "sam", Password = "Kq-shared-v9!Qe7#Lw2@Rz5$Tn8%Xc", Url = $"https://{title}", Kind = ItemKind.Login });
                    written.Add(ItemKey(title, null));
                }
            }
            else if (row.Heading == Keypaste.Desktop.Resources.Strings.Weak)
            {
                vault.AddEntry(new VaultEntry { Title = row.Name, Username = "sam", Password = _weakPasswords[weak++ % _weakPasswords.Length], Url = $"https://{row.Name}", Kind = ItemKind.Login });
                written.Add(ItemKey(row.Name, null));
            }
            else if (row.Heading == Keypaste.Desktop.Resources.Strings.KeysLeftInNotes)
            {
                var title = row.Selected && sample.Text.Select(run => Regex.Match(run, "^in the notes of (.+)$")).FirstOrDefault(found => found.Success) is { } noted
                    ? noted.Groups[1].Value
                    : $"{row.Name.ToLowerInvariant()} notes";
                vault.AddEntry(new VaultEntry { Title = title, Notes = $"{row.Name}=lin_api_drawn4f6a9c2e7b", Kind = ItemKind.SecureNote });
                written.Add(ItemKey(title, null));
            }
        }

        return written;
    }

    /// <summary>The log as the drawing has it: its menus' choices, by their words, and Check history's verdict once the log is read.</summary>
    private static void ShowLog(LogViewModel log, DrawnSample sample)
    {
        var until = DateTime.UtcNow.AddSeconds(10);

        while (log.IsReading && DateTime.UtcNow < until)
        {
            WindowInput.Drain();
            Thread.Sleep(10);
        }

        if (sample.LogFilters is [var who, _, var events])
        {
            log.Who = log.WhoChoices.Single(choice => choice.Label == who);
            log.Event = log.EventChoices.Single(choice => choice.Label == events);
        }

        if (sample.Verdict)
        {
            log.VerifyCommand.Execute(null);
        }

        WindowInput.Drain();
    }

    /// <summary>
    /// The records keypaste writes for each drawn row it records, oldest first: an agent's request for a value, used or refused, its browser's
    /// fill and listing, and a run. The person's own unlocking, locking, deleting and importing aren't records keypaste keeps, so those rows
    /// aren't written.
    /// </summary>
    private static void WriteLog(string home, string vault, IReadOnlyList<DrawnLogRow> rows)
    {
        var path = KeypasteHome.AuditPath(home);
        List<int> edited = [];

        // The value a row names by its field alone is the one another row names by its field and item.
        var named = rows.Select(row => Regex.Match(row.What, @"^Used (?<field>\S+) from (?<item>\S+)")).Where(used => used.Success)
            .Select(used => (Field: used.Groups["field"].Value, Item: used.Groups["item"].Value)).ToList();

        foreach (var row in rows.Reverse())
        {
            if (LogRecord(row, vault, LoggedAt(row.When), named) is not { } record)
            {
                continue;
            }

            Assert.True(AuditLog.TryOpen(path, new ManualClock(LoggedAt(row.When)), out var log, out var error), error);

            using (log)
            {
                Assert.True(log.TryAppend(record, out var failure), failure);
            }

            if (row.Edited)
            {
                edited.Add(File.ReadLines(path).Count() - 1);
            }
        }

        // A row the drawing marks edited was changed in the file after keypaste wrote it, as another program would, so its chain breaks there.
        if (edited.Count > 0)
        {
            var lines = File.ReadAllLines(path);

            foreach (var at in edited)
            {
                Assert.Contains("\"reason\":\"drawn\"", lines[at], StringComparison.Ordinal);
                lines[at] = lines[at].Replace("\"reason\":\"drawn\"", "\"reason\":\"drawn, then edited\"", StringComparison.Ordinal);
            }

            File.WriteAllLines(path, lines);
        }
    }

    // The record behind a drawn row, by its sentence's form, or null for a row keypaste keeps no record of.
    private static AuditRecord? LogRecord(DrawnLogRow row, string vault, DateTimeOffset at, List<(string Field, string Item)> named)
    {
        var parts = _logRow.Match(row.What);
        var what = parts.Groups["what"].Value.Trim();
        var result = parts.Groups["result"].Success ? parts.Groups["result"].Value.Trim() : string.Empty;
        var client = Tool(row.Who) is { } tool ? new AuditClient(AuditActor.Agent, tool.Id, null, tool.Id) : new AuditClient(row.Agent ? AuditActor.Agent : AuditActor.Person, row.Who, null, row.Who);

        AuditRecord Asked(string entry, string? field, AuditDecision decision, AuditMethod method, string reason = "drawn") => new()
        {
            Tool = "request_credential",
            Client = client,
            Args = AuditArgs.ForCredentialRequest(entry, field, "run the newsletter migration"),
            Decision = decision,
            Method = method,
            Reason = reason,
            Exposure = ["**"],
            Vault = vault,
        };

        (string Field, string Item) Named(string field) => named.FirstOrDefault(pair => pair.Field == field) is { Item.Length: > 0 } pair ? pair : (field, field);

        // An agent's value the person approved saving into a field it names.
        if (Regex.Match(what, @"^Changed (?<field>\S+?)(?: in (?<item>\S+))?$") is { Success: true } changed && Tool(row.Who) is not null)
        {
            var (field, item) = changed.Groups["item"].Success ? (changed.Groups["field"].Value, changed.Groups["item"].Value) : Named(changed.Groups["field"].Value);
            return RequestRecords.Save(
                client,
                new SaveRequest { Item = item, Field = field, Reason = "rotate the database password", Exposure = ["**"], Value = "drawn" },
                AuditDecision.Granted,
                AuditMethod.Prompt,
                "drawn",
                null,
                vault);
        }

        // The person's Always allow until the vault locks, which keypaste records with the release it answered.
        if (Regex.Match(what, @"^Allowed (?<agent>.+) until lock$") is { Success: true } allowed && Tool(allowed.Groups["agent"].Value) is { } holder)
        {
            var (field, item) = named.Count > 0 ? named[0] : ("password", "drawn");
            client = new AuditClient(AuditActor.Agent, holder.Id, null, holder.Id);
            return Asked(item, field, AuditDecision.Granted, AuditMethod.Prompt, Keypaste.Core.Approval.UntilLockedAnswers.ApprovedUntilLocked);
        }

        if (Regex.Match(what, @"^Used (?<field>\S+) from (?<item>\S+)$") is { Success: true } used)
        {
            return Asked(used.Groups["item"].Value, used.Groups["field"].Value, AuditDecision.Granted, result switch
            {
                "Always allowed" => AuditMethod.AlwaysAllowed,
                "Allowed by rule" => AuditMethod.Automatic,
                _ => AuditMethod.Prompt,
            }, result == "Allowed until lock" ? Keypaste.Core.Approval.UntilLockedAnswers.ApprovedUntilLocked : "drawn");
        }

        if (Regex.Match(what, @"^(?:Asked for|Was denied) (?<field>\S+)$") is { Success: true } asked)
        {
            return Asked(asked.Groups["field"].Value, "password", AuditDecision.Denied, result == "No answer" ? AuditMethod.TimedOut : AuditMethod.Prompt);
        }

        // The person's browser, named by its pairing: a login it filled, picked in the page, or the logins it listed by name.
        if (Regex.Match(what, @"^Filled the login for (?<site>\S+)$") is { Success: true } filled)
        {
            var site = filled.Groups["site"].Value;
            return RequestRecords.BrowserFill(BrowserIdentity.ChromeWebStore, row.Who, new EntryName(string.Empty, site), "https://" + site, AuditDecision.Granted, AuditMethod.Picked, "drawn", null, vault);
        }

        if (what == "Listed logins by name")
        {
            return RequestRecords.Browser(BrowserIdentity.ChromeWebStore, row.Who, BrowserAct.List, AuditDecision.Granted, AuditMethod.Automatic, "drawn", null, vault);
        }

        // A share the person made as a link, lasting as long as its result says.
        if (Regex.Match(what, @"^Shared (?<item>\S+) as a link$") is { Success: true } shared && Regex.Match(result, @"^(?<hours>\d+) hours$") is { Success: true } lasting)
        {
            var info = new ShareInfo("drawn", shared.Groups["item"].Value, "password", null, at, at.AddHours(int.Parse(lasting.Groups["hours"].Value, CultureInfo.InvariantCulture)), 1, Passphrase: false, "https://api.keypaste.com");
            return new AuditRecord
            {
                Tool = "share",
                Client = new AuditClient(AuditActor.Person, "keypaste", null, "keypaste"),
                Args = AuditArgs.ForCredentialRequest(info.What, "password", "drawn"),
                Decision = AuditDecision.Granted,
                Method = AuditMethod.ShareCreated,
                Reason = ShareAuditReason.Created(info),
                Vault = vault,
            };
        }

        return null;
    }

    // When a drawn row's "Today 09:38", "Yesterday 16:20" or "10 Dec 18:30" was, on the design's clock.
    private static DateTimeOffset LoggedAt(string when)
    {
        var words = when.Split(' ');
        var clock = TimeSpan.ParseExact(words[^1], @"hh\:mm", CultureInfo.InvariantCulture);
        var day = words[0] switch
        {
            "Today" => _sampleNow.Date,
            "Yesterday" => _sampleNow.Date.AddDays(-1),
            _ => DateTime.ParseExact($"{words[0]} {words[1]} {_sampleNow.Year}", "d MMM yyyy", CultureInfo.InvariantCulture),
        };
        return new DateTimeOffset(day + clock, TimeSpan.Zero);
    }
}
