using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A reading of every item lets others use a large vault between its turns, and still tells of one state of it.</summary>
[Trait("Level", "Integration")]
public sealed class ReadingInTurnsTests : IDisposable
{
    private const int _items = (4 * Vault.ItemsPerTurn) + 10;
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(30);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-turns-").FullName;
    private readonly Vault _vault;

    public ReadingInTurnsTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), EnvStoreTests.MasterPassword);

        for (var item = 0; item < _items; item++)
        {
            _vault.AddEntry(new VaultEntry { GroupPath = "Many", Title = $"Item {item}", Notes = "a note", Password = "made-up" });
            _vault.AddTag(new EntryName("Many", $"Item {item}"), ProjectTag.Prefix + "shop");
        }
    }

    public static TheoryData<string> Readings => ["items", "notes", "passwords", "reminders", "tags", "projects"];

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [MemberData(nameof(Readings))]
    public void Another_reader_gets_in_before_it_ends(string reading)
    {
        var before = Count(reading);
        var entered = 0;
        _vault.BetweenTurns = () =>
        {
            Assert.True(Task.Run(() => _vault.Find(new EntryName("Many", "Item 0"))).Wait(_wait, TestContext.Current.CancellationToken));
            entered++;
        };

        Assert.Equal(before, Count(reading));
        Assert.NotEqual(0, entered);
    }

    [Theory]
    [MemberData(nameof(Readings))]
    public void A_change_between_two_turns_has_it_start_again(string reading)
    {
        var before = Count(reading);
        var made = 0;
        _vault.BetweenTurns = () =>
        {
            if (made++ == 0)
            {
                // Ahead of what was read, where going on would miss it.
                _vault.AddEntry(new VaultEntry { Title = "Another", Notes = "a note", Password = "made-up" });
                _vault.AddTag(new EntryName(string.Empty, "Another"), ProjectTag.Prefix + "shop");
            }
        };

        Assert.Equal(before + 1, Count(reading));
    }

    [Fact]
    public void A_vault_that_changes_each_time_is_read_all_the_same()
    {
        var made = 0;
        _vault.BetweenTurns = () => _vault.AddEntry(new VaultEntry { Title = $"Another {made++}" });
        var found = _vault.ReadItems().Count(item => item.Name.Title.StartsWith("Another", StringComparison.Ordinal));

        Assert.Equal(2, made);
        Assert.Equal(made, found);
    }

    /// <summary>Folders and records are read after the items, so a folder made meanwhile is never told of without its item.</summary>
    [Fact]
    public void A_projects_items_and_folders_are_of_one_state()
    {
        var made = false;
        _vault.BetweenTurns = () =>
        {
            if (!made)
            {
                made = true;
                _vault.AddEntry(new VaultEntry { GroupPath = "New", Title = "Another" });
            }
        };

        var read = _vault.ReadEnvSnapshot();

        Assert.Contains("New", read.GroupPaths);
        Assert.Contains(read.Entries, entry => entry.Name.Title == "Another");
    }

    /// <summary>A reader that waits is woken only once the vault is free, which a reading that took it back at once would never leave it time for.</summary>
    [Fact]
    public void A_reader_already_waiting_gets_in_before_the_reading_ends()
    {
        // Held from its first item, so the reader is waiting when the first turn ends; each later turn is another chance.
        const int rounds = 20;
        var gotIn = 0;

        for (var round = 0; round < rounds; round++)
        {
            using ManualResetEventSlim waits = new();
            var (turns, turn) = (0, int.MaxValue);
            Thread reader = new(() =>
            {
                waits.Set();
                _ = _vault.ReadGroupPaths();
                Volatile.Write(ref turn, Volatile.Read(ref turns));
            });
            _vault.BetweenTurns = () => turns++;
            _vault.BeforeTurns = () =>
            {
                _vault.BeforeTurns = null;
                reader.Start();
                waits.Wait(_wait);
                Assert.True(SpinWait.SpinUntil(() => reader.ThreadState.HasFlag(ThreadState.WaitSleepJoin), _wait));
            };

            _ = Count("items");
            var all = turns;
            Assert.True(reader.Join(_wait));
            gotIn += turn < all ? 1 : 0;
        }

        Assert.True(gotIn > rounds / 2, $"got in {gotIn} times of {rounds}");
    }

    [Fact]
    public void A_vault_closed_between_two_turns_gives_nothing()
    {
        _vault.BetweenTurns = _vault.Dispose;

        Assert.Throws<ObjectDisposedException>(() => _vault.ReadItems());
    }

    private int Count(string reading) => reading switch
    {
        "items" => _vault.ReadItems().Count(item => item.Name.Title.Length > 0),
        "notes" => _vault.ReadNotes().Count,
        "passwords" => _vault.ReadPasswordHealth().Count(item => item.Digest is not null),
        "reminders" => _vault.ReadReminderFacts().Count,
        "tags" => _vault.ReadTags().Count,
        _ => _vault.ReadEnvSnapshot("shop").Entries.Count,
    };
}
