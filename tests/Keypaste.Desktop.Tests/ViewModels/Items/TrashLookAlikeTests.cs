using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>Deleted items that share a name are told apart by what a person can see, acted on by identity, and named without it once the vault locks.</summary>
[Trait("Level", "Integration")]
public sealed class TrashLookAlikeTests : IDisposable
{
    private static readonly DateTime _noon = new(2026, 3, 4, 12, 0, 0, DateTimeKind.Utc);

    private readonly TempVault _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private void Seed(params (string Folder, string Title, string Username, string Url, string Password)[] items)
    {
        using var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password);

        foreach (var (folder, title, username, url, password) in items)
        {
            Recycle(vault, folder, title, username, url, password);
        }

        vault.Save();
    }

    private static DeletionOutcome Recycle(Vault vault, string folder, string title, string username, string url, string password)
    {
        vault.AddEntry(new VaultEntry { GroupPath = folder, Title = title, Username = username, Url = url, Password = password });
        return vault.RemoveEntry(new EntryName(folder, title));
    }

    private UnlockedScreens Open() => new(_fixture.Path_, TempVault.Password);

    private static IEnumerable<string?> Passwords(UnlockedScreens context, IEnumerable<TrashRow> rows) =>
        rows.Select(row => context.Session.Read(vault => vault.ReadRecycledField(row.Id, "Password"), null)).Order(StringComparer.Ordinal);

    private static RecycledEntry Deleted(int id, int changedMinutesBefore, int deletedMinutesLater = 0) =>
        new(RecycledEntryId.FromUuidHex(id.ToString("X32", System.Globalization.CultureInfo.InvariantCulture)), "github.com", "Work", _noon.AddMinutes(deletedMinutesLater))
        {
            Tell = string.Empty,
            ModifiedUtc = _noon.AddMinutes(-changedMinutesBefore),
        };

    [Fact]
    public void Folder_and_time_then_the_last_change_tell_rows_apart_and_the_rest_look_alike()
    {
        var rows = TrashRow.Of([Deleted(1, 60), Deleted(2, 90), Deleted(3, 90), Deleted(4, 60, deletedMinutesLater: 5)], new DateTimeOffset(_noon));

        Assert.All(rows.Take(3), row => Assert.StartsWith(row.Summary + " \u00b7 changed ", row.Tell, StringComparison.Ordinal));
        Assert.Equal(rows[3].Summary, rows[3].Tell);
        Assert.NotEqual(rows[0].Tell, rows[1].Tell);
        Assert.Equal(rows[1].Tell, rows[2].Tell);
        Assert.True(rows[1].LooksLike(rows[2]));
        Assert.False(rows[1].LooksLike(rows[1]));
        Assert.False(rows[0].LooksLike(rows[1]));
        Assert.Contains(", changed ", rows[0].ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Rows_nothing_tells_apart_say_no_change()
    {
        var rows = TrashRow.Of([Deleted(1, 60), Deleted(2, 60)], new DateTimeOffset(_noon));

        Assert.All(rows, row => Assert.Equal(row.Summary, row.Tell));
        Assert.True(rows[0].LooksLike(rows[1]));
    }

    [Theory]
    [InlineData("sam", "sam\u200b")]
    [InlineData("sam", "sam ")]
    [InlineData("jos\u00e9", "jose\u0301")]
    public void Usernames_drawn_alike_give_way_to_the_folder(string first, string second)
    {
        Seed(("Work", "github.com", first, "", "a"), ("Home", "github.com", second, "", "b"));
        using var context = Open();
        using var trash = new TrashViewModel(context.Session, context.Countdown);

        Assert.All(trash.Rows, row => Assert.Equal(row.Summary, row.Tell));
        Assert.Equal(2, trash.Rows.Select(row => row.Tell).Distinct().Count());
    }

    [Fact]
    public void The_question_counts_a_look_alike_deleted_since_the_list_was_read()
    {
        Seed(("Work", "github.com", "sam", "", "a"));
        using var context = Open();
        using var trash = new TrashViewModel(context.Session, context.Countdown);
        trash.Selected = Assert.Single(trash.Rows);
        trash.PurgeCommand.Press();
        Assert.False(trash.LeavesLookAlike);
        trash.CancelPurgeCommand.Execute(null);

        // Read as the question reads it, since a minute that turned between the two tells them apart.
        context.Session.Write(vault => Recycle(vault, "Work", "github.com", "sam", "", "b"), _ => true);
        var fresh = context.Session.Read(vault => TrashRow.Of(vault.ReadRecycled(), context.Session.Clock.GetUtcNow()), [])!;
        trash.PurgeCommand.Press();

        Assert.Single(trash.Rows);
        Assert.Equal(fresh[0].LooksLike(fresh[1]), trash.LeavesLookAlike);
    }

    [Fact]
    public void What_is_named_is_what_goes_after_a_sort_and_a_later_delete()
    {
        Seed(("Work", "github.com", "sam", "", "pw-sam"), ("Home", "github.com", "ann", "", "pw-ann"), ("Home", "github.com", "bob", "", "pw-bob"), ("Home", "router", "bob", "", "pw-router"));
        using var context = Open();
        using var trash = new TrashViewModel(context.Session, context.Countdown);

        trash.SelectedRows.Add(trash.Rows.Single(row => row.Tell == "sam"));
        trash.SelectedRows.Add(trash.Rows.Single(row => row.Tell == "bob"));
        trash.Selected = (TrashRow)trash.SelectedRows[0]!;
        trash.PurgeCommand.Press();
        trash.SortByCommand.Execute(TableStates.DeletedFrom);
        trash.SortByCommand.Execute(TableStates.Title);
        Assert.Equal(["bob", "sam"], trash.ConfirmRows.Select(row => row.Tell!).Order(StringComparer.Ordinal));
        trash.ConfirmPurgeCommand.Press();
        Assert.Equal(["pw-ann", "pw-router"], Passwords(context, trash.Rows));

        trash.Selected = trash.Rows.Single(row => row.Title == "github.com");
        trash.PurgeCommand.Press();
        context.Session.Write(vault => Recycle(vault, "Work", "github.com", "new", "", "pw-new"), _ => true);
        trash.ConfirmPurgeCommand.Press();
        Assert.Equal(["pw-new", "pw-router"], Passwords(context, trash.Rows));
    }

    /// <summary>A lock drops everything read from the vault, so the change it lost is named by its title alone.</summary>
    [Theory]
    [InlineData("sam@northwind.example", true)]
    [InlineData("two.example", true)]
    [InlineData("sam@northwind.example", false)]
    [InlineData("two.example", false)]
    public async Task A_lock_keeps_only_the_title_of_a_deleted_item(string tell, bool restores)
    {
        Seed(("Work", "github.com", "sam@northwind.example", "", "a"), ("Work", "github.com", "", "https://two.example/x", "b"));
        List<string?> kept = [];
        using var context = Open();
        using var trash = new TrashViewModel(context.Session, context.Countdown);
        context.Session.NotSavedAtLock += (_, lost) => kept.Add(lost.Item);
        using var gate = new ManualResetEventSlim();
        var first = context.Session.WriteAsync(_ => { gate.Wait(TimeSpan.FromSeconds(20)); return false; }, _ => false, DroppedEdit.Nothing);
        trash.Selected = trash.Rows.Single(row => row.Tell == tell);

        if (!restores)
        {
            trash.PurgeCommand.Press();
        }

        var acting = restores ? trash.RestoreCommand.ExecuteAsync(null) : trash.ConfirmPurgeCommand.ExecuteAsync(null);
        var locking = Task.Run(() => context.Session.Lock(VaultLockReason.Manual), TestContext.Current.CancellationToken);
        await Eventually.HoldsAsync(() => !context.Session.IsUnlocked, TimeSpan.FromSeconds(10), "the lock never closed the vault");
        gate.Set();
        await first;
        await acting;
        await locking;

        Assert.Equal(["github.com"], kept);
    }
}
