using System.Collections.Concurrent;
using System.Globalization;
using Keypaste.Core;
using Keypaste.Core.Internal;
using Keypaste.Core.Recommendations;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A key moved from an item's notes into a field, read from the file by a second reader as the command line reads it: at every moment the
/// file holds the key in the notes or in the field, never in neither.
/// </summary>
[Trait("Level", "Integration")]
public sealed class MovedNoteOnDiskTests
{
    private const string _key = "ACTS_NOTE_KEY";
    private const int _times = 150;

    private static readonly EntryName _field = new(string.Empty, "acts-field");
    private static readonly EntryName _notes = new(string.Empty, "acts-notes");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The app edits another item's field, records its type and moves the key, while a reader opens the file over and over.</summary>
    [Fact]
    public async Task With_the_app_open_a_reader_finds_the_key_in_the_notes_or_in_the_field_every_time()
    {
        using var fixture = new TempVault();
        Seed(fixture);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, TimeProvider.System, home: fixture.Home);
        Unlock(session, fixture);

        var states = new ConcurrentDictionary<string, int>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var reader = Task.Run(
            () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    states.AddOrUpdate(State(VaultFiles.ReadAllBytes(fixture.Path_), fixture), 1, (_, seen) => seen + 1);
                }
            },
            Token);

        for (var time = 0; time < _times; time++)
        {
            var value = Value(time);
            await PutBack(session, value);
            var edited = session.WritingAsync(() =>
            {
                session.Write(vault => vault.SetFields(_field, [new FieldWrite("ACTS_TOKEN", value, Type: FieldType.Secret)]), changed => changed);
                return session.ConfirmTypes(_field, [("ACTS_TOKEN", time % 2 == 0 ? FieldType.Secret : FieldType.PrivateKey)]);
            });
            var moved = Move(session);

            Assert.Null(await edited);
            Assert.Equal(WriteOutcome.Saved, (await moved).Outcome);
            AssertMoved(fixture, value);
        }

        await stop.CancelAsync();
        await reader;
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join(", ", states.Select(state => $"{state.Key}: {state.Value}")));
        Assert.DoesNotContain("neither", states.Keys);
        Assert.DoesNotContain("both", states.Keys);
    }

    [Fact]
    public async Task A_lock_after_or_during_the_move_leaves_the_key_in_the_field_or_in_the_notes()
    {
        using var fixture = new TempVault();
        Seed(fixture);
        var saved = 0;

        for (var time = 0; time < _times; time++)
        {
            saved += await MoveThenLock(fixture, time) ? 1 : 0;
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{saved} of {_times} moves saved, the others refused by the lock");
    }

    [Fact]
    public void With_the_app_closed_the_file_holds_the_moved_key()
    {
        using var fixture = new TempVault();
        Seed(fixture);

        for (var time = 0; time < _times; time++)
        {
            using (var vault = ClaimedVault.Open(fixture.Path_, TempVault.Password))
            {
                PutBack(vault, Value(time));
                vault.Save();
            }

            using (var vault = ClaimedVault.Open(fixture.Path_, TempVault.Password))
            using (var check = new NoteKeyCheck())
            {
                Assert.True(vault.MoveNoteKeys(check, check.Scan(vault)).Moved);
                vault.Save();
            }

            AssertMoved(fixture, Value(time));
        }
    }

    private static async Task<bool> MoveThenLock(TempVault fixture, int time)
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, TimeProvider.System, home: fixture.Home);
        Unlock(session, fixture);
        await PutBack(session, Value(time));
        var moved = Move(session);

        if (time % 2 == 0)
        {
            Assert.Equal(WriteOutcome.Saved, (await moved).Outcome);
            session.Lock(VaultLockReason.Manual);
            AssertMoved(fixture, Value(time));
            return true;
        }

        session.Lock(VaultLockReason.Shutdown);

        if ((await moved).Outcome == WriteOutcome.Saved)
        {
            AssertMoved(fixture, Value(time));
            return true;
        }

        // Refused, as the person is told, so the notes still hold the key.
        Assert.Equal(WriteOutcome.Locked, (await moved).Outcome);
        using var vault = Vault.OpenReadOnly(fixture.Path_, TempVault.Password);
        Assert.Equal($"before\n{_key}={Value(time)}\nafter", vault.Find(_notes)!.Notes);
        return false;
    }

    private static string Value(int time) => $"acts-note-{time.ToString(CultureInfo.InvariantCulture)}";

    private static void Seed(TempVault fixture)
    {
        using var vault = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        vault.AddEntry(new VaultEntry { Title = _field.Title, Username = "acts", Password = "p" });
        vault.AddEntry(new VaultEntry { Title = _notes.Title, Password = string.Empty, Notes = $"{_key}=first" });
        vault.Save();
    }

    private static async Task PutBack(AppVaultSession session, string value) =>
        Assert.Equal(WriteOutcome.Saved, (await session.WriteAsync(vault => PutBack(vault, value), changed => changed)).Outcome);

    /// <summary>Puts the key's line back in the notes and takes its field away, in one edit.</summary>
    private static bool PutBack(Vault vault, string value)
    {
        var held = vault.Fields(_notes)!.Any(field => field.Name == _key);
        return vault.EditItem(_notes, new ItemEdit { Notes = $"before\n{_key}={value}\nafter", Fields = held ? [new FieldEdit(_key, null)] : [] }).Outcome == ItemEditOutcome.Edited;
    }

    /// <summary>Finds the key as Findings does, on this thread, then moves it as its button does.</summary>
    private static Task<WriteResult<NoteKeyMove>> Move(AppVaultSession session)
    {
        NoteKeyCheck check = new();
        IReadOnlyList<NoteKeyFinding> found;

        using (var read = session.Read())
        {
            found = check.Scan(read.Vault!);
        }

        return Finish();

        async Task<WriteResult<NoteKeyMove>> Finish()
        {
            using (check)
            {
                return await session.WriteAsync(vault => vault.MoveNoteKeys(check, found), move => move.Moved);
            }
        }
    }

    private static void AssertMoved(TempVault fixture, string value)
    {
        using var vault = Vault.OpenReadOnly(fixture.Path_, TempVault.Password);
        Assert.Equal(value, vault.ReadField(_notes, _key));
        Assert.Equal("before\nafter", vault.Find(_notes)!.Notes);
        Assert.Equal($"before\n{_key}={value}\nafter", vault.ReadHistory(_notes)![0].Fields.Notes);
    }

    /// <summary>Where a file's bytes hold the key.</summary>
    private static string State(byte[] bytes, TempVault fixture)
    {
        var copy = Path.Combine(fixture.Home, Guid.NewGuid().ToString("N") + ".read");
        File.WriteAllBytes(copy, bytes);

        try
        {
            using var vault = Vault.OpenReadOnly(copy, TempVault.Password);
            var inNotes = vault.Find(_notes)!.Notes.Contains(_key + "=", StringComparison.Ordinal);
            var inField = vault.Fields(_notes)!.Any(field => field.Name == _key);
            return (inNotes, inField) switch { (true, true) => "both", (true, false) => "notes", (false, true) => "field", _ => "neither" };
        }
        finally
        {
            File.Delete(copy);
        }
    }

    private static void Unlock(AppVaultSession session, TempVault fixture)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
    }
}
