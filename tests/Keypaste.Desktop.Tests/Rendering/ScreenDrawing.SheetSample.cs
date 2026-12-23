using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Clients;
using Keypaste.Core.Install;
using Keypaste.Core.Linking;
using Keypaste.Core.Online;
using Keypaste.Core.Removal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;
using Strings = Keypaste.Desktop.Resources.Strings;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The sheets and toasts the seeder brings up over the main window from a drawing's sample: Share's, a received link's, a KeePass
/// database's import and an export's import done, each walked through the app's own flow to the step whose buttons read as drawn; and
/// the toast an action leaves (an item moved to Trash, a field deleted, a value copied), by doing that action.
/// </summary>
/// <remarks>
/// A sheet is told by its title and the words of its buttons, which are the app's own words; anything the sample names that the flow
/// can't reach is reported as missing, never drawn in another state.
/// </remarks>
internal static partial class ScreenDrawing
{
    /// <summary>The sheets the seeder opens over the main window.</summary>
    private enum SeededSheet
    {
        Share,
        Received,
        ImportFile,
        KeePassImport,
        ExportReview,
        ExportImported,
        RemovalUnfinished,
        FieldNote,
    }

    // A demo database's password; a typed one is cut or padded to the dots the drawing shows.
    private const string _importPassword = "keepass-demo-password";

    /// <summary>The sheet a sample draws that the seeder opens, by its title, or null.</summary>
    private static SeededSheet? SheetOf(DrawnSample? sample) => sample?.Sheet switch
    {
        { Title: { } title, NoteText: { Length: > 0 } } when sample.Fields?.Where(field => field.Name == title).ToList()
            is [{ Type: nameof(FieldType.Note), Hidden: true }] => SeededSheet.FieldNote,
        { Title: { } title } when title.StartsWith(Strings.ShareSheetTitle + " ", StringComparison.Ordinal) => SeededSheet.Share,
        { Title: { } title } when title == Strings.SharedWithYou => SeededSheet.Received,
        { Title: { } title } when title == Strings.ImportAKeePassDatabase => SeededSheet.KeePassImport,
        { Title: { } title } when title == Strings.ReviewImport => SeededSheet.ExportReview,
        { Title: { } title, Actions: [_, var go] } when title == Strings.Import && go == Strings.Continue => SeededSheet.ImportFile,
        { Title: { } title, Actions: [var done] } when title == Strings.Import && done == Strings.Done => SeededSheet.ExportImported,
        { Title: { } title } when title.Replace('\u2019', '\'') == Strings.KeypasteCouldntRemoveAllOfIt => SeededSheet.RemovalUnfinished,
        _ => null,
    };

    /// <summary>The share server a drawn Share or received link talks to, or null for a sample that draws neither.</summary>
    private static FakeShareServer? SharesFor(DrawnSample sample, string home)
    {
        if (SheetOf(sample) is not (SeededSheet.Share or SeededSheet.Received))
        {
            return null;
        }

        var server = new FakeShareServer { Now = _sampleNow };

        // Signed in unless the sheet asks for an account first, as Send sign-in link and Send again do.
        if (sample.Sheet!.Actions is not [.., var last] || (last != Strings.SendSignInLink && last != Strings.SendAgain))
        {
            TestAccount.SignIn(home);
        }

        return server;
    }

    /// <summary>Opens the sheet the sample draws and walks it to the drawn step, or says why it can't.</summary>
    private static void ShowSheet(Window window, ShellViewModel shell, AppVaultSession session, DrawnSample sample, FakeShareServer? shares, FakeVaultFilePicker? picker, string home)
    {
        switch (SheetOf(sample))
        {
            case SeededSheet.FieldNote:
                ShowFieldNote(window, sample.Sheet!.Title!);
                break;
            case SeededSheet.Share:
                ShowShare(window, shell, sample, shares!);
                break;
            case SeededSheet.Received:
                ShowReceived(shell, sample, shares!);
                break;
            case SeededSheet.ImportFile:
                ShowImportFile(shell, sample);
                break;
            case SeededSheet.KeePassImport:
                ShowKeePassImport(shell, sample, picker, home);
                break;
            case SeededSheet.ExportReview:
                ShowExportReview(shell, session, sample, picker!, home);
                break;
            case SeededSheet.RemovalUnfinished:
                ShowRemovalUnfinished(shell);
                break;
            case SeededSheet.ExportImported:
                ShowExportImported(shell, sample, home);
                break;
            default:
                return;
        }

        WindowInput.Drain();
    }

    /// <summary>The uninstall a drawing shows unfinished: this computer's keypaste command, which the administrator dialog's cancel leaves.</summary>
    private static ComputerRemovalViewModel UnfinishedRemoval(string home) => new(
        () => new ComputerRemoval(McpClientMachine.From(name => name is "HOME" or "USERPROFILE" ? home : null, McpClientMachine.CurrentPlatform), new NothingRuns())
        {
            TerminalLink = FakeCliLink.At(CliLinkState.ThisCopy, location: "/usr/local/bin/keypaste", answer: new CliLinkResult(CliLinkOutcome.Cancelled)),
        },
        home,
        new InstallRoute(InstalledBy.Unknown, null, null),
        TimeProvider.System,
        () => { },
        () => { },
        () => { });

    private static void ShowRemovalUnfinished(ShellViewModel shell)
    {
        shell.AskRemoval();
        Until(() => shell.Removal?.Stage == RemovalStage.Confirming);
        Wait(shell.Removal!.RemoveCommand.ExecuteAsync(null));
    }

    private static void ShowFieldNote(Window window, string name)
    {
        WindowInput.Drain();
        var row = window.GetVisualDescendants().OfType<CopyableValue>()
            .SingleOrDefault(cell => cell.IsEffectivelyVisible && cell.DataContext is EntryFieldRow { Type: FieldType.Note } field
                && field.Name == name && ReferenceEquals(cell.CommandClick, field.OpenNoteCommand));

        if (row?.OpenButton is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } open)
        {
            window.Close();
            throw new UnseededException("the item has no Note row with the drawn Open action");
        }

        WindowInput.Reveal(window, row);
        WindowInput.Hover(window, row);
        WindowInput.Tap(window, open);
        WindowInput.Leave(window);

        if (!window.GetVisualDescendants().OfType<RevealedValue>().Any(value => value is { IsEffectivelyVisible: true, IsRevealed: true, DataContext: OpenedNote note } && note.Name == name))
        {
            window.Close();
            throw new UnseededException("the requested Note did not open in the item pane");
        }
    }

    // Share… on the open item, walked to the step the sheet's last button names: an account asked for, its link sent, a link being made,
    // or the server refusing it.
    private static void ShowShare(Window window, ShellViewModel shell, DrawnSample sample, FakeShareServer shares)
    {
        var sheet = sample.Sheet!;
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        shell.ShareCommand.Press(entries.Selected!.Name);
        var share = shell.Share ?? throw new UnseededException("Share… opened no sheet");
        var last = sheet.Actions is [.., var final] ? final : null;

        if (last == Strings.SendSignInLink)
        {
            // The address is being typed: the field holds the keyboard, empty but for its placeholder.
            if (sheet.Typing && window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.IsEffectivelyVisible && box.DataContext == share.SignIn) is { } email)
            {
                email.Focus(Avalonia.Input.NavigationMethod.Tab);
            }

            return;
        }

        if (last == Strings.SendAgain)
        {
            // The address the link went to, as the sheet's words name it.
            var address = sample.Text.LastOrDefault(run => Regex.IsMatch(run, @"^[^@\s]+@[^@\s]+\.[a-z]+$")) ?? throw new UnseededException("its sheet names no address the link went to");
            share.SignIn!.Email = address;
            Wait(share.SignIn.SendCommand.PressAsync());
            return;
        }

        // What the form holds, as its rows read.
        if (sample.Table("Expires") is { } expires)
        {
            share.Ttl = SharingViewModel.TtlOptions.First(option => UseText.ShareLifetime(option) == expires);
        }

        if (sample.Table("Views") is { } views)
        {
            share.Views = int.Parse(views, CultureInfo.InvariantCulture);
        }

        if (sheet.Busy)
        {
            var creating = new TaskCompletionSource();
            shares.Held = creating.Task;
            _ = share.CreateCommand.PressAsync();
            WindowInput.Drain();
            return;
        }

        if (sheet.Note is { Length: > 0 })
        {
            shares.Answer = _ => FakeShareServer.Json(System.Net.HttpStatusCode.NotFound, "{\"error\":\"not found\"}");
            Wait(share.CreateCommand.PressAsync());
            return;
        }

        throw new UnseededException($"its Share sheet's step \"{last}\" isn't one the seeder walks to");
    }

    // A link someone sent, of the item the sheet names, from the address it names: before it is opened, or opened and asking before it closes.
    private static void ShowReceived(ShellViewModel shell, DrawnSample sample, FakeShareServer shares)
    {
        var sheet = sample.Sheet!;
        var sender = sample.Text.Select(run => Regex.Match(run, @"^From ([^@\s]+@[^@\s.]+\.[a-z]+)")).FirstOrDefault(found => found.Success)?.Groups[1].Value
            ?? throw new UnseededException("its sheet names no sender");
        var (title, fields) = SharedItem(sample);

        var payload = new SharePayload(title, fields, shares.Now);
        var sealedShare = ShareCrypto.Seal(payload, ReadOnlySpan<char>.Empty);
        var id = System.Buffers.Text.Base64Url.EncodeToString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        var account = Guid.NewGuid().ToString();
        shares.Accounts[account] = new FakeShareServer.Account(sender, shares.Now);
        // A day's link, made a moment ago, as the sheet counts the hours it has left.
        shares.Shares[id] = new FakeShareServer.Share(sealedShare.Envelope, 1, shares.Now.AddDays(1).AddMinutes(1), new string('0', 64), account);
        Assert.True(ShareAddress.TryRead(ShareLink.Format(ShareEndpoint.Default, id, sealedShare.Key), out var address));
        shell.OpenReceived(address);
        Wait(shell.ReceivedOpening!);

        if (sheet.Actions is [_, var open] && open == Strings.Open)
        {
            return;
        }

        if (sheet.Actions is [_, var close] && close == Strings.Close)
        {
            Wait(shell.Received!.OpenCommand.PressAsync());
            shell.Received.CloseCommand.Press();
            return;
        }

        throw new UnseededException("its received link's step isn't one the seeder walks to");
    }

    // The item a received link holds, from the sheet's words: its title over its kind, then each field's label and value.
    private static (string Title, IReadOnlyList<ShareField> Fields) SharedItem(DrawnSample sample)
    {
        var text = sample.Text;
        var labels = new Dictionary<string, (string Key, FieldType Type)>(StringComparer.Ordinal)
        {
            [Strings.Username] = ("username", FieldType.Text),
            [Strings.Password] = ("password", FieldType.Secret),
            [Strings.Website] = ("url", FieldType.Url),
        };
        var first = text.ToList().FindIndex(run => labels.ContainsKey(run));

        if (first < 2)
        {
            return ("shared item", [new ShareField("password", "demo-shared", FieldType.Secret)]);
        }

        List<ShareField> fields = [];

        for (var at = first; at + 1 < text.Count && labels.TryGetValue(text[at], out var field); at += 2)
        {
            var value = text[at + 1];
            fields.Add(new ShareField(field.Key, value.All(character => character == '•') ? "demo-shared-" + value.Length.ToString(CultureInfo.InvariantCulture) : value, field.Type));

            // A hidden value's Reveal follows it.
            if (at + 2 < text.Count && text[at + 2] == Strings.Reveal)
            {
                at++;
            }
        }

        return (text[first - 2], fields);
    }

    // A KeePass database's import, of the file the sheet names, walked to the step its buttons name.
    private static void ShowKeePassImport(ShellViewModel shell, DrawnSample sample, FakeVaultFilePicker? picker, string home)
    {
        var sheet = sample.Sheet!;
        var file = sample.Text.FirstOrDefault(run => run.EndsWith(".kdbx", StringComparison.Ordinal)) ?? throw new UnseededException("its sheet names no KeePass file");
        // Apart from the vault's own file, which a file of the same name beside it would be on a disk that ignores case.
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "import")).FullName, file);
        var last = sheet.Actions is [.., var final] ? final : string.Empty;

        if (last == Strings.ChooseAnotherFile)
        {
            File.WriteAllText(path, "not a vault");
            shell.OpenImport(path);
            Assert.True(shell.Import!.IsUnreadable);
            return;
        }

        WriteImportSource(path, sample);
        shell.OpenImport(path);
        var import = shell.Import!;

        if (sheet.Actions?.Contains(Strings.OpenAsItsOwnVault) == true)
        {
            return;
        }

        import.ChooseCopyCommand.Execute(null);

        // The password typed: as many characters as the drawing's dots.
        var typed = sheet.Name is { } dots && dots.All(character => character == '•') ? dots.Length : 0;

        if (last == Strings.Unlock || sheet.Busy)
        {
            var wrong = !sheet.Typing && !sheet.Busy;

            foreach (var c in (wrong ? new string('x', typed) : _importPassword).PadRight(typed, '-')[..typed])
            {
                import.TypePassword(c);
            }

            if (sheet.Busy)
            {
                SetDrawnState(import, nameof(import.Busy), true);
            }
            else if (wrong)
            {
                Wait(import.UnlockAsync());
                Assert.True(import.HasMessage);
            }

            return;
        }

        foreach (var c in _importPassword)
        {
            import.TypePassword(c);
        }

        Wait(import.UnlockAsync());
        Assert.True(import.IsDecrypted, import.Message);

        // A group's destination typed as drawn, where the sheet lists the groups.
        if (sheet.Name is { } destination && sample.Tables?.FirstOrDefault(row => row.Split(" | ")[1] == destination) is { } blocked)
        {
            var group = blocked.Split(' ')[0];
            import.Rows.First(row => row.SourceGroup == group).Destination = destination;
        }
        else if (last != import.ConfirmText)
        {
            // Opening the file in its place, the one other step whose button names the file.
            import.KeepEditingInPlace = true;

            if (last != import.ConfirmText)
            {
                throw new UnseededException($"its import's step \"{last}\" isn't one the seeder walks to");
            }
        }
    }

    // A KeePass database as the sheet lists it: each group with its count of items where it maps groups, else its count of items in one;
    // and the items its Recycle Bin holds, which aren't copied.
    private static void WriteImportSource(string path, DrawnSample sample)
    {
        int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);

        List<(string Group, int Count)> groups = [];

        foreach (var row in sample.Tables ?? [])
        {
            if (Regex.Match(row, @"^(\S+) (\d+) \| ") is { Success: true } group)
            {
                groups.Add((group.Groups[1].Value, Number(group.Groups[2].Value)));
            }
        }

        if (groups.Count == 0)
        {
            var count = sample.Text.Select(run => Regex.Match(run, @"^(\d+) items?$")).FirstOrDefault(found => found.Success) is { } counted ? Number(counted.Groups[1].Value) : 1;
            groups.Add(("Imported", count));
        }

        var recycled = sample.Text.Select(run => Regex.Match(run, @"\((\d+) items?\)")).FirstOrDefault(found => found.Success) is { } bin ? Number(bin.Groups[1].Value) : 0;

        using var source = ClaimedVault.Create(path, _importPassword);

        foreach (var (group, count) in groups)
        {
            for (var at = 1; at <= count; at++)
            {
                source.AddEntry(new VaultEntry { Title = $"{group} {at}", Username = "demo", Password = $"demo-{group}-{at}", GroupPath = group });
            }
        }

        for (var at = 1; at <= recycled; at++)
        {
            source.AddEntry(new VaultEntry { Title = $"old {at}", Password = $"demo-old-{at}", GroupPath = groups[0].Group });
            source.RemoveEntry(new EntryName(groups[0].Group, $"old {at}"));
        }

        source.Save();
    }

    // Another app's export in review, reached from the import sheet: a Bitwarden export of the drawn kinds and counts, of which as many as the
    // sheet says the vault has are named after items of the folder it goes into.
    private static void ShowExportReview(ShellViewModel shell, AppVaultSession session, DrawnSample sample, FakeVaultFilePicker picker, string home)
    {
        var file = sample.Text.FirstOrDefault(run => run.EndsWith(".json", StringComparison.Ordinal)) ?? throw new UnseededException("its sheet names no export file");
        int Count(string row) => sample.Table(row) is { } drawn ? int.Parse(drawn.Split(" | ")[0], CultureInfo.InvariantCulture) : 0;

        // The seeder draws the folder's count without its items, so the names the vault is said to have already are put there now.
        foreach (var at in Enumerable.Range(0, Count(Strings.AlreadyInYourVault)))
        {
            session.Unlocked!.AddEntry(new VaultEntry { Title = $"{Strings.Logins} {at}", GroupPath = ExportImportViewModel.Folder });
        }

        IEnumerable<string> Items(string kind, int type, string holds) => Enumerable.Range(0, Count(kind)).Select(at =>
            $$"""{ "type": {{type}}, "name": "{{kind}} {{at}}", {{holds}} }""");
        var path = Path.Combine(home, file);
        File.WriteAllText(path, $$"""{ "encrypted": false, "folders": [], "items": [ {{string.Join(",\n", [
            .. Items(Strings.Logins, 1, "\"login\": { \"username\": \"demo\", \"password\": \"demo-bw\" }"),
            .. Items(Strings.Notes, 2, "\"notes\": \"demo note\", \"secureNote\": { \"type\": 0 }"),
            .. Items(Strings.Cards, 3, "\"card\": { \"brand\": \"Visa\" }")])}} ] }""");

        // Through the import sheet, which the review's Back returns to.
        picker.ExistingPath = path;
        Wait(shell.ImportCommand.ExecuteAsync(null));
        Wait(shell.ImportSheet!.ChooseCommand.ExecuteAsync(null));
        shell.ImportSheet.ContinueCommand.Execute(null);
        var export = shell.ExportImport ?? throw new UnseededException($"{file} opened no export's import");
        Wait(export.ReadAsync());
        Assert.True(export.IsPreviewing, export.Message);
    }

    // The import sheet on an export, with the file the drawing names; nothing is read before Continue.
    private static void ShowImportFile(ShellViewModel shell, DrawnSample sample)
    {
        shell.ImportCommand.Execute(null);
        var import = shell.ImportSheet ?? throw new UnseededException("Import opened no sheet");
        import.IsExport = true;
        import.File = sample.Sheet!.Name?.Split(' ')[0] ?? throw new UnseededException("its sheet names no file");
    }

    // Another app's export, imported: a Bitwarden export with as many items as the sheet says it held, of which the ones it says weren't
    // imported are of a kind the import leaves out, imported into the folder it names.
    private static void ShowExportImported(ShellViewModel shell, DrawnSample sample, string home)
    {
        int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);

        var file = sample.Text.FirstOrDefault(run => run.EndsWith(".json", StringComparison.Ordinal) && !run.Contains('/', StringComparison.Ordinal))
            ?? throw new UnseededException("its sheet names no export file");
        var imported = sample.Text.Select(run => Regex.Match(run, @"^Imported (\d+) items? into")).FirstOrDefault(found => found.Success) is { } done ? Number(done.Groups[1].Value) : 1;
        var left = sample.Text.Select(run => Regex.Match(run, @"\((\d+)\)$")).FirstOrDefault(found => found.Success) is { } notImported ? Number(notImported.Groups[1].Value) : 0;

        var items = Enumerable.Range(1, imported).Select(at => $$"""{ "id": "item-{{at}}", "type": 1, "name": "login {{at}}", "login": { "username": "demo", "password": "demo-bw-{{at}}" } }""")
            .Concat(Enumerable.Range(1, left).Select(at => $$"""{ "id": "other-{{at}}", "type": 9, "name": "other {{at}}" }"""));
        var path = Path.Combine(home, file);
        File.WriteAllText(path, $$"""{ "encrypted": false, "folders": [], "items": [ {{string.Join(",\n", items)}} ] }""");

        shell.OpenImport(path);
        var export = shell.ExportImport ?? throw new UnseededException($"{file} opened no export's import");
        Wait(export.ReadAsync());

        export.ConfirmCommand.Press();
        Assert.True(export.IsImported, export.Message);
    }

    /// <summary>
    /// Opens the popover a drawn menu is when no button's menu is it: Move's, which the item's ⋯ › Move to… opens over the item, headed by
    /// its folders; the window it is drawn in, or null.
    /// </summary>
    private static TopLevel? OpenPopoverOf(Window window, EntriesViewModel entries, IReadOnlyList<string> lines)
    {
        if (lines is not [var heading, ..] || heading != Strings.Folders || !entries.BeginMoveCommand.CanExecute(null))
        {
            return null;
        }

        entries.BeginMoveCommand.Execute(null);
        WindowInput.Drain();
        var popover = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().FirstOrDefault(popup => popup.Name == "MovePopover");
        return popover is { IsOpen: true, Child: { } child } ? TopLevel.GetTopLevel(child) : null;
    }

    /// <summary>
    /// Opens the choice in place the drawing shows open, such as a Details mark's: of the window's choices, the one whose rows' words are the
    /// drawn lines; the window its list is drawn in, or null when none matches.
    /// </summary>
    private static TopLevel? OpenChoiceOf(Window window, IReadOnlyList<string> lines)
    {
        foreach (var choice in window.GetVisualDescendants().OfType<ComboBox>().Where(box => box.IsEffectivelyVisible && box.IsEffectivelyEnabled).ToList())
        {
            choice.IsDropDownOpen = true;
            WindowInput.Drain();
            var rows = choice.GetLogicalDescendants().OfType<ComboBoxItem>()
                .Select(row => string.Join(' ', row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text)))
                .ToList();

            if (rows.SequenceEqual(lines))
            {
                return choice.GetLogicalDescendants().OfType<ComboBoxItem>().FirstOrDefault() is { } first ? TopLevel.GetTopLevel(first) : null;
            }

            choice.IsDropDownOpen = false;
            WindowInput.Drain();
        }

        return null;
    }

    // The extra username on a Trash report identifies the other login with the same title and folder.
    private static (string Title, string Username)? DeletedNamesake(DrawnSample sample)
    {
        if (sample.Toast is { Icon: "other", Words: var words } && sample.Item is { Title: var title }
            && OpenFolder(sample).Length > 0 && words.StartsWith(title + " (", StringComparison.Ordinal)
            && words.EndsWith(") moved to Trash", StringComparison.Ordinal))
        {
            var username = words[(title.Length + 2)..^") moved to Trash".Length];
            if (username.Length > 0 && username != Username(sample.Fields))
            {
                return (title, username);
            }
        }

        return null;
    }

    /// <summary>
    /// Does what leaves the toast a sample draws after an event: moves the named item to Trash, deletes the named field of the open item, or
    /// copies the named field; each item or field the toast names is put in the vault first, since the sample lists what remains.
    /// </summary>
    private static string? ToastBefore(DrawnSample sample, out Func<ShellViewModel, EntriesViewModel, bool>? act)
    {
        act = null;

        if (sample.Toast is not { Icon: "other", Words: { } words })
        {
            return null;
        }

        if (words.EndsWith(" moved to Trash", StringComparison.Ordinal))
        {
            var title = words[..^" moved to Trash".Length];
            act = (shell, entries) =>
            {
                var open = entries.Selected;
                entries.Selected = entries.Rows.Single(row => row.DisplayName == title);
                Wait(entries.DeleteCommand.PressAsync());

                if (entries.ConfirmDeleteCommand.CanExecute(null))
                {
                    Wait(entries.ConfirmDeleteCommand.PressAsync());
                }

                entries.Selected = entries.Rows.Single(row => row.Uuid == open!.Uuid);
                return true;
            };
            return title;
        }

        if (Regex.Match(words, @"^(\S+) deleted\b") is { Success: true } deleted)
        {
            var field = deleted.Groups[1].Value;
            act = (shell, entries) =>
            {
                var detail = entries.Detail!;
                detail.BeginRemoveField(detail.Fields.First(row => row.Name == field));
                Wait(detail.ConfirmRemoveFieldCommand.PressAsync());
                return true;
            };
            return field;
        }

        if (sample.Toast.Action == Strings.ClearNow && words.EndsWith(" copied", StringComparison.Ordinal))
        {
            var field = words[..^" copied".Length];
            act = (shell, entries) =>
            {
                var detail = entries.Detail!;

                // The item's own one-time code copies through its row; any other field through its own.
                Wait(field == Strings.TOTP && detail.Totp is { } code ? code.CopyCommand.PressAsync() : detail.Fields.First(row => row.Name == field).CopyValueCommand.PressAsync());
                return true;
            };
        }

        return null;
    }
}
