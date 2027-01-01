using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Import;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.Views.Sheets;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Sheets;

/// <summary>
/// The export import dialog, driven through its view model against a Bitwarden export written by hand: the review counts
/// what comes in by kind and names the one folder it goes into, a name the vault has is kept beside it or skipped, the import
/// copies everything or nothing, the report says what it did, everything it left out and to delete the file, which it leaves, and an encrypted
/// export is refused in Bitwarden's words.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ExportImportViewModelTests : IDisposable
{
    // Every value in the export carries this mark, so nothing shown may hold it.
    private const string _valueMark = "bw-";
    private const string _secret = "GEZDGNBVGY3TQOJQ";

    private const string _export = """
        {
          "encrypted": false,
          "folders": [ { "id": "folder-work", "name": "Work" } ],
          "items": [
            {
              "id": "item-github", "folderId": "folder-work", "type": 1, "name": "GitHub",
              "fields": [ { "name": "Password", "value": "bw-field-standard", "type": 0, "linkedId": null } ],
              "login": {
                "username": "bw-user-github", "password": "bw-pw-github", "totp": "GEZDGNBVGY3TQOJQ",
                "uris": [ { "match": null, "uri": "https://github.example/bw-login" } ]
              }
            },
            { "id": "item-bank", "type": 1, "name": "Bank", "login": { "password": "bw-pw-bank" } },
            { "id": "item-bank-two", "type": 1, "name": "Bank", "login": { "password": "bw-pw-bank-two" } },
            { "id": "item-old", "type": 1, "name": "Old", "deletedDate": "2025-01-01T00:00:00.000Z", "login": { "password": "bw-pw-old" } }
          ]
        }
        """;

    private static readonly EntryName _held = new("imports/Work", "GitHub");

    private readonly TempVault _vault = new();
    private readonly AppVaultSession _session;
    private readonly string _path;
    private readonly List<string> _announced = [];

    public ExportImportViewModelTests()
    {
        using (var seeded = ClaimedVault.Open(_vault.Path_, TempVault.Password))
        {
            seeded.AddEntry(new VaultEntry { GroupPath = _held.GroupPath, Title = _held.Title, Password = "vault-pw-github" });
            seeded.Save();
        }

        _path = Path.Combine(_vault.Home, "bitwarden_export.json");
        File.WriteAllText(_path, _export);

        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _vault.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_vault.Path_, master.Value));
    }

    public void Dispose()
    {
        _session.Dispose();
        _vault.Dispose();
    }

    [Fact]
    public async Task The_review_counts_what_comes_in_and_names_its_folder_and_writes_nothing()
    {
        var vaultBefore = File.ReadAllBytes(_vault.Path_);
        using var import = NewImport();
        Assert.True(import.IsReading);
        Assert.True(import.IsReviewing);
        Assert.Equal("Reading…", import.CardDetail);
        Assert.Empty(import.Kinds);

        await import.ReadAsync();

        Assert.True(import.IsPreviewing, import.Message);
        Assert.Equal("bitwarden_export.json", import.FileName);
        Assert.Equal([new ImportCountRow("Logins", "3")], import.Kinds);
        Assert.Equal("All 3 items go into the folder imports.", import.GoesIntoBefore + ExportImportViewModel.Folder + import.GoesIntoAfter);
        Assert.Equal("Import 3 items", import.ConfirmText);
        Assert.True(import.CanConfirm);
        Assert.False(import.HasNotImported);

        Assert.Equal(vaultBefore, File.ReadAllBytes(_vault.Path_));
        Assert.Equal(_export, File.ReadAllText(_path));
        AssertNoValue(import);
    }

    /// <summary>205: each kind the export holds has its count, the most first, under the name the app's kinds have; an item with no kind counts where the app lists it.</summary>
    [Fact]
    public async Task What_comes_in_is_counted_by_kind_the_most_first()
    {
        File.WriteAllText(_path, """
            { "encrypted": false, "folders": [], "items": [
              { "type": 3, "name": "Visa", "card": { "brand": "Visa", "number": "bw-4111" } },
              { "type": 2, "name": "Wi-Fi at home", "notes": "bw-note", "secureNote": { "type": 0 } },
              { "type": 2, "name": "Passport", "notes": "bw-note-two", "secureNote": { "type": 0 } },
              { "type": 4, "name": "Me", "identity": { "firstName": "bw-maya" } },
              { "type": 1, "name": "a", "login": { "username": "bw-a", "password": "bw-pw-a" } },
              { "type": 1, "name": "b", "login": { "username": "bw-b", "password": "bw-pw-b" } },
              { "type": 1, "name": "c", "login": { "password": "bw-pw-c" } }
            ] }
            """);
        using var import = NewImport();

        await import.ReadAsync();

        Assert.Equal([("Logins", "3"), ("Notes", "2"), ("Cards", "1"), ("Other", "1")], import.Kinds.Select(row => (row.Label, row.Count)));
        AssertNoValue(import);
    }

    [Fact]
    public async Task One_item_is_said_as_one()
    {
        File.WriteAllText(_path, """{ "encrypted": false, "folders": [], "items": [ { "type": 1, "name": "a", "login": { "password": "bw-pw-a" } } ] }""");
        using var import = NewImport();

        await import.ReadAsync();

        Assert.Equal("1 item goes into the folder imports.", import.GoesIntoBefore + ExportImportViewModel.Folder + import.GoesIntoAfter);
        Assert.Equal("Import 1 item", import.ConfirmText);
    }

    [Fact]
    public async Task A_name_the_vault_has_is_kept_beside_it_or_skipped_and_one_the_export_holds_twice_is_always_kept()
    {
        using var import = NewImport();

        await import.ReadAsync();

        Assert.True(import.HasHeld);
        Assert.Equal("1", import.HeldText);
        Assert.Equal(["Keep both", "Skip them"], import.HeldChoices);
        Assert.Equal("Keep both", import.HeldChoice);
        Assert.Equal("Import 3 items", import.ConfirmText);

        import.HeldChoice = "Skip them";

        Assert.True(import.SkipHeld);
        Assert.Equal([new ImportCountRow("Logins", "2")], import.Kinds);
        Assert.Equal("All 2 items go into the folder imports.", import.GoesIntoBefore + ExportImportViewModel.Folder + import.GoesIntoAfter);
        Assert.Equal("Import 2 items", import.ConfirmText);

        import.HeldChoice = "Keep both";

        Assert.Equal("Import 3 items", import.ConfirmText);

        import.HeldChoice = "Skip them";
        import.ConfirmCommand.Press();

        Assert.Equal("Imported 2 items into imports", import.ImportedText);
        Assert.Equal($"Delete {import.FileName} now. It holds your passwords unencrypted. Empty the trash too.", import.DeleteWarning);
        Assert.Contains(new ExportLossRow("Work/GitHub", "skipped: 'GitHub' is already an item there"), import.NotImported);
        Assert.Equal("vault-pw-github", _session.Unlocked!.Find(_held)!.Password);
        Assert.Null(_session.Unlocked!.Find(new EntryName("imports/Work", "GitHub (2)")));
        Assert.NotNull(_session.Unlocked!.Find(new EntryName("imports", "Bank (2)")));
    }

    /// <summary>Back leaves the review for the sheet that chose the file: the export is let go and nothing is copied. With no such sheet there is no Back.</summary>
    [Fact]
    public async Task Back_lets_the_export_go_and_copies_nothing()
    {
        var vaultBefore = File.ReadAllBytes(_vault.Path_);
        var back = 0;
        using var import = new ExportImportViewModel(_session, _path, _announced.Add, back: () => back++);
        await import.ReadAsync();
        var source = import.Source!;
        Assert.True(import.CanGoBack);

        import.BackCommand.Press();

        Assert.Equal(1, back);
        Assert.Throws<ObjectDisposedException>(() => source.Plan(null!, null));
        Assert.Empty(_announced);
        Assert.Equal(vaultBefore, File.ReadAllBytes(_vault.Path_));

        using var alone = NewImport();
        await alone.ReadAsync();
        Assert.False(alone.CanGoBack);
        Assert.False(alone.BackCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_import_copies_everything_saves_reports_what_it_did_and_leaves_the_file_to_be_deleted()
    {
        using var import = NewImport();
        await import.ReadAsync();

        import.ConfirmCommand.Press();

        Assert.True(import.IsImported, import.Message);
        Assert.False(import.IsPreviewing);
        Assert.Null(import.Source);
        Assert.Equal("Imported 3 items into imports", import.ImportedText);
        Assert.True(import.HasNotImported);
        Assert.Contains(import.NotImported, loss => loss is { Item: "Work/GitHub" } && loss.What.StartsWith("field Password: ", StringComparison.Ordinal));
        Assert.Contains(import.NotImported, loss => loss is { HasItem: false } && loss.What.StartsWith("item Old: ", StringComparison.Ordinal));
        Assert.Contains(import.NotImported, loss => loss is { HasItem: false } && loss.What.StartsWith("attachments: ", StringComparison.Ordinal));
        Assert.Equal($"Not imported ({import.NotImported.Count})", import.NotImportedLabel);
        Assert.Equal(Path.GetFullPath(_path), import.FilePath);
        Assert.Equal(_export, File.ReadAllText(_path));
        Assert.Empty(_announced);
        Assert.Equal(VaultSaveStatus.Saved, _session.Unlocked!.SaveState().Status);
        AssertNoValue(import);

        import.CancelCommand.Press();

        Assert.Equal(["Imported 3 items from bitwarden_export.json"], _announced);
        Assert.Empty(import.NotImported);
        Assert.True(File.Exists(_path));

        _session.Lock(VaultLockReason.Manual);
        using var reopened = ClaimedVault.Open(_vault.Path_, TempVault.Password);
        var kept = new EntryName("imports/Work", "GitHub (2)");
        Assert.Equal("bw-pw-github", reopened.Find(kept)!.Password);
        Assert.Equal("bw-user-github", reopened.Find(kept)!.Username);
        Assert.Contains(reopened.Fields(kept)!, field => field is { Name: "otp", IsProtected: true });
        Assert.Equal("vault-pw-github", reopened.Find(_held)!.Password);
        Assert.Equal("bw-pw-bank", reopened.Find(new EntryName("imports", "Bank"))!.Password);
        Assert.Equal("bw-pw-bank-two", reopened.Find(new EntryName("imports", "Bank (2)"))!.Password);
    }

    /// <summary>A62: the words to delete the export are drawn only once its items are in, whole, over the file's own path.</summary>
    [Fact]
    public Task The_words_to_delete_the_file_are_drawn_once_it_is_imported_and_not_before() => HeadlessSession.On(async () =>
    {
        using var import = NewImport();
        await import.ReadAsync();
        var window = new Window { Width = 720, Height = 520, Content = new ExportImportView { DataContext = import } };
        window.Show();

        string[] Warning() => [.. window.GetVisualDescendants().OfType<Note>()
            .Where(note => note.IsEffectivelyVisible && note.Classes.Contains("sheets-warning"))
            .SelectMany(note => note.GetVisualDescendants().OfType<TextBlock>().Select(line => line.Text!))];

        try
        {
            WindowInput.Drain();
            Assert.Empty(Warning());

            import.ConfirmCommand.Press();
            WindowInput.Drain();

            Assert.Equal(
                ["Delete bitwarden_export.json now. It holds your passwords unencrypted. Empty the trash too.", "Backups and snapshots may still hold a copy.", Path.GetFullPath(_path)],
                Warning());
            Assert.True(File.Exists(_path));
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>
    /// While the import's write waits its turn, Cancel is refused, and a close lets the export go only once the write has
    /// read it, so the import lands whole and is still announced (D.6).
    /// </summary>
    [Fact]
    public async Task A_close_while_the_import_waits_its_turn_keeps_the_export_until_the_import_lands()
    {
        using var import = NewImport();
        await import.ReadAsync();
        var source = import.Source!;
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holding = _session.WriteAsync(
            _ =>
            {
                held.Set();
                release.Wait(TestContext.Current.CancellationToken);
                return false;
            },
            changed => changed);
        Assert.True(held.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), "the holding write never ran");

        var importing = import.ConfirmCommand.ExecuteAsync(null);

        Assert.True(import.IsImporting);
        Assert.False(import.CancelCommand.CanExecute(null), "Cancel could close the dialog while its import was queued");
        import.Dispose();
        Assert.Same(source, import.Source);
        release.Set();
        await holding;
        await importing;

        Assert.Equal(["Imported 3 items from bitwarden_export.json"], _announced);
        Assert.Null(import.Source);
        Assert.Throws<ObjectDisposedException>(() => source.Plan(null!, null));
        _session.Lock(VaultLockReason.Manual);
        using var reopened = ClaimedVault.Open(_vault.Path_, TempVault.Password);
        Assert.Equal("bw-pw-github", reopened.Find(new EntryName("imports/Work", "GitHub (2)"))!.Password);
    }

    /// <summary>A refused import's reason already says nothing was imported, so the sheet adds nothing to it.</summary>
    [Fact]
    public async Task A_refused_import_says_why_once()
    {
        using var import = NewImport();
        await import.ReadAsync();
        _session.Unlocked!.AddEntry(new VaultEntry { GroupPath = _held.GroupPath, Title = "GitHub (2)", Password = "x" });

        import.ConfirmCommand.Press();

        Assert.Equal("Nothing was imported: the vault changed since the preview. Preview the import again.", import.Message);
    }

    /// <summary>What was thrown decides whether the sheet says that nothing was imported, never how its message reads.</summary>
    [Fact]
    public void The_refusals_type_decides_what_the_sheet_adds_and_its_words_do_not()
    {
        var refused = _session.WriteWhole<int>((_, _) => throw new ImportRefusedException("The plan is old."));
        var failed = _session.WriteWhole<int>((_, _) => throw new VaultException("Nothing was imported, as a refusal starts."));

        Assert.Equal((WriteOutcome.Failed, "The plan is old."), (refused.Outcome, refused.Reason));
        Assert.Equal("The plan is old.", UseText.ImportNotDone(refused.Reason!, refused.Refusal is ImportRefusedException));
        Assert.EndsWith(" Nothing was imported. Correct that, then choose the file again.", UseText.ImportNotDone(failed.Reason!, failed.Refusal is ImportRefusedException), StringComparison.Ordinal);
    }

    /// <summary>The save is the commit's own, so a save another program's write refuses takes every item back out of the open vault.</summary>
    [Fact]
    public async Task A_save_that_fails_takes_everything_back_and_says_nothing_was_imported()
    {
        using var import = NewImport();
        await import.ReadAsync();

        using (var other = ClaimedVault.Open(_vault.Path_, TempVault.Password))
        {
            other.AddEntry(new VaultEntry { GroupPath = "elsewhere", Title = "x", Password = "x" });
            other.Save();
        }

        import.ConfirmCommand.Press();

        Assert.True(import.IsPreviewing);
        Assert.Contains("Reload to see it", import.Message, StringComparison.Ordinal);
        Assert.EndsWith("Nothing was imported.", import.Message, StringComparison.Ordinal);
        Assert.True(import.HasTrailingMessage);
        Assert.DoesNotContain(_session.Unlocked!.Search(string.Empty), match => match.Name.GroupPath == "imports");
        Assert.Empty(_announced);
    }

    /// <summary>The file can't be corrected, so the sheet asks for what helps and not for another file.</summary>
    [Fact]
    public async Task An_import_a_newer_keypastes_save_refuses_says_to_update_and_import_again()
    {
        _session.MergeThrough(_session.CurrentUnlock!.Value.Lifetime, (open, _) => open.MergeAnotherSave());
        using var import = NewImport();
        await import.ReadAsync();
        ForeignEdit.InFile(_vault.Path_, TempVault.Password, database => database.RootGroup.CustomData.Set("keypaste.format", "2"));

        import.ConfirmCommand.Press();

        Assert.Equal("Not saved. A newer keypaste saved this vault, and this version can’t take that in. The file wasn’t changed, and what’s open here stays open. Update keypaste. Nothing was imported. Do that, then import again.", import.Message);
    }

    [Theory]
    [InlineData(
        """{ "encrypted": true, "passwordProtected": true, "salt": "x", "kdfType": 0, "kdfIterations": 600000, "encKeyValidation_DO_NOT_EDIT": "x", "data": "x" }""",
        "This file is not a Bitwarden JSON export keypaste reads: it is password-protected. Export your vault from Bitwarden again with the .json file format, which is not encrypted.")]
    [InlineData(
        """{ "encrypted": true, "encKeyValidation_DO_NOT_EDIT": "x", "folders": [], "items": [] }""",
        "This file is not a Bitwarden JSON export keypaste reads: it is encrypted with your Bitwarden account's key, which only Bitwarden reads. Export your vault again with the .json file format, which is not encrypted.")]
    public async Task An_encrypted_export_is_refused_in_bitwardens_words_and_offers_only_another_file(string export, string refusal)
    {
        await File.WriteAllTextAsync(_path, export, TestContext.Current.CancellationToken);
        var asked = 0;
        using var import = new ExportImportViewModel(_session, _path, _announced.Add, chooseAnother: () => { asked++; return Task.CompletedTask; });

        await import.ReadAsync();

        Assert.True(import.IsUnreadable);
        Assert.Equal(refusal, import.Message);
        Assert.False(import.HasTrailingMessage);
        Assert.Equal(string.Empty, import.CardDetail);
        Assert.False(import.ConfirmCommand.CanExecute(null));
        Assert.True(import.CanChooseAnother);

        await import.ChooseAnotherCommand.PressAsync();
        Assert.Equal(1, asked);
    }

    /// <summary>Skipping every item leaves nothing to bring, so the review names each one and why while Import is unavailable; keeping them again puts it back.</summary>
    [Fact]
    public async Task A_review_where_everything_is_skipped_names_what_is_left_out()
    {
        File.WriteAllText(_path, """
            { "encrypted": false, "folders": [ { "id": "w", "name": "Work" } ], "items": [ { "type": 1, "folderId": "w", "name": "GitHub", "login": { "password": "bw-pw-a" } } ] }
            """);
        using var import = NewImport();
        await import.ReadAsync();
        Assert.False(import.HasNotImported);

        import.HeldChoice = "Skip them";

        Assert.False(import.ConfirmCommand.CanExecute(null));
        Assert.True(import.HasNotImported);
        Assert.Equal(new ExportLossRow("Work/GitHub", "skipped: 'GitHub' is already an item there"), import.NotImported[0]);

        import.HeldChoice = "Keep both";

        Assert.True(import.ConfirmCommand.CanExecute(null));
        Assert.False(import.HasNotImported);
        AssertNoValue(import);
    }

    /// <summary>An export keypaste reads no item from says so, and names each record it leaves out with why.</summary>
    [Theory]
    [InlineData("""[ { "type": 99, "name": "Odd" } ]""", "item Odd: keypaste does not read Bitwarden's item type 99")]
    [InlineData("[]", null)]
    public async Task A_review_of_an_export_with_nothing_to_bring_says_why(string items, string? left)
    {
        File.WriteAllText(_path, $$"""{ "encrypted": false, "folders": [], "items": {{items}} }""");
        using var import = NewImport();

        await import.ReadAsync();

        Assert.True(import.IsPreviewing, import.Message);
        Assert.False(import.ConfirmCommand.CanExecute(null));
        Assert.Equal("This export has no items keypaste can import.", import.Message);
        Assert.False(import.HasCounts);
        Assert.True(import.HasNotImported);
        Assert.Equal(left is not null, import.NotImported.Any(loss => loss.What == left));
    }

    /// <summary>With two folders named imports, neither is the one, so nothing is imported and the sheet says why.</summary>
    [Fact]
    public async Task A_folder_the_vault_has_twice_stops_the_import_and_says_why()
    {
        _session.Unlocked!.AddGroupUnchecked(string.Empty, "imports");
        using var import = NewImport();

        await import.ReadAsync();

        Assert.Equal("Nothing can be imported: this vault has 2 folders named imports. Rename one in KeePassXC.", import.Message);
        Assert.False(import.HasLanding);
        Assert.False(import.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public async Task Locking_drops_the_export_and_closes_saying_nothing()
    {
        using var import = NewImport();
        await import.ReadAsync();
        var source = import.Source!;
        var closed = false;
        import.Closed += (_, _) => closed = true;

        _session.Lock(VaultLockReason.Idle);

        Assert.True(closed);
        Assert.False(import.IsPreviewing);
        Assert.Null(import.Source);
        Assert.Empty(import.Kinds);
        Assert.Empty(import.NotImported);
        Assert.False(import.CanConfirm);
        Assert.Throws<ObjectDisposedException>(() => source.Plan(null!, null));
        Assert.Empty(_announced);
    }

    [Fact]
    public async Task Cancel_drops_the_export_and_copies_nothing()
    {
        var vaultBefore = File.ReadAllBytes(_vault.Path_);
        using var import = NewImport();
        await import.ReadAsync();
        var source = import.Source!;

        import.CancelCommand.Press();

        Assert.Throws<ObjectDisposedException>(() => source.Plan(null!, null));
        Assert.Empty(_announced);
        Assert.Equal(vaultBefore, File.ReadAllBytes(_vault.Path_));
    }

    private ExportImportViewModel NewImport() => new(_session, _path, _announced.Add);

    /// <summary>Nothing the dialog shows holds a value from the export.</summary>
    private static void AssertNoValue(ExportImportViewModel import)
    {
        IEnumerable<string> shown =
        [
            import.FileName, import.CardDetail, import.GoesIntoBefore, import.GoesIntoAfter, import.HeldText, import.Message, import.ConfirmText, import.ImportedText, import.NotImportedLabel,
            .. import.Kinds.SelectMany(row => new[] { row.Label, row.Count }),
            .. import.NotImported.SelectMany(loss => new[] { loss.Item, loss.What }),
        ];

        foreach (var text in shown)
        {
            Assert.DoesNotContain(_valueMark, text, StringComparison.Ordinal);
            Assert.DoesNotContain(_secret, text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
