using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A reading of every item lets others use a large vault between its turns, and still tells of one state of it.</summary>
[Trait("Level", "Integration")]
public sealed class ReadingInTurnsTests : IDisposable
{
    private const int _items = Vault.ItemsPerTurn + 10;
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(30);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-turns-").FullName;
    private readonly Vault _vault;

    public ReadingInTurnsTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), EnvStoreTests.MasterPassword);

        for (var item = 0; item < _items; item++)
        {
            _vault.AddEntry(new VaultEntry { GroupPath = "Many", Title = $"Item {item}", Notes = "a note", Password = "made-up" });
        }
    }

    public static TheoryData<string> Readings => ["items", "notes", "passwords", "reminders"];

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
        _ => _vault.ReadReminderFacts().Count,
    };
}
