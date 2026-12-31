using System.Globalization;
using KeePassLib.Security;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Two copies of a vault changed apart: a mark stays unless the other copy touched it or the field's protection, and in doubt the value is hidden.</summary>
[Trait("Level", "Integration")]
public sealed class NotSecretKeyMergeTests : IDisposable
{
    private const string _project = "shop";
    private const string _master = EnvStoreTests.MasterPassword;

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-mark-merge-").FullName;
    private readonly ManualClock _clock = new();
    private readonly ValueMarks _marks = new();
    private int _copies;

    public NotSecretKeyMergeTests()
    {
        using var vault = ClaimedVault.Create(Mine, _master, _clock);
        Apply(vault, Set("PORT", "3000"), Set("HOST", "localhost"));
        vault.Save();
        File.Copy(Mine, Theirs);
    }

    private string Mine => Path.Combine(_directory, "mine.kdbx");

    private string Theirs => Path.Combine(_directory, "theirs.kdbx");

    public void Dispose()
    {
        _marks.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>A changed value alone doesn't drop the mark, whichever copy changed last.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_mark_made_in_one_copy_stays_beside_the_others_new_value(bool markedLast)
    {
        void MarkIt() => Edit(Mine, vault => NotSecretKeys.Mark(vault, _project, "PORT"));
        void ChangeIt() => Edit(Theirs, vault => Apply(vault, Set("PORT", "8080"), Set("HOST", "example")));

        InOrder(markedLast, ChangeIt, MarkIt);

        InBothOrders(merged =>
        {
            Assert.Equal("8080", Shown(merged, "PORT"));
            Assert.Null(Shown(merged, "HOST"));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_mark_one_copy_took_off_is_gone_though_the_other_changed_the_value(bool takenOffLast)
    {
        MarkInBoth();
        InOrder(
            takenOffLast,
            () => Edit(Theirs, vault => Apply(vault, Set("PORT", "8080"))),
            () => Edit(Mine, vault => NotSecretKeys.MakeSecret(vault, _project, "PORT")));

        InBothOrders(merged =>
        {
            Assert.False(NotSecretKeys.Has(merged, _project, "PORT"));
            Assert.Null(Shown(merged, "PORT"));
        });
    }

    /// <summary>A key both copies added to one item is there once with the later value: it shows only when both marked it, and the mark stays either way.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void A_key_both_copies_added_to_one_item_shows_only_when_both_marked_it(bool bothMark, bool markedLast)
    {
        var item = EnvStore.VariableItem(_project, "PORT");
        InOrder(markedLast, () => Edit(Theirs, vault => Add(vault, "blue", bothMark)), () => Edit(Mine, vault => Add(vault, "green", marks: true)));

        InBothOrders(merged =>
        {
            var fields = merged.Fields(item)!;
            Assert.Equal(["PORT", "EXTRA", "LAST"], fields.Select(field => field.Name));
            Assert.Equal(markedLast ? "green" : "blue", merged.ReadField(item, "EXTRA"));
            Assert.Equal((!bothMark, bothMark), (fields[1].IsProtected, fields[1].Type != FieldType.Secret));
            Assert.True(NotSecretKeys.Has(merged, _project, "EXTRA"));
            Assert.False(NotSecretKeys.Has(merged, _project, "LAST"));
            Assert.True(fields[2].IsProtected);
        });

        void Add(Vault vault, string value, bool marks)
        {
            Assert.True(vault.SetFields(item, [new FieldWrite("EXTRA", value, Protect: true, Type: FieldType.Secret), new FieldWrite("LAST", "made-up", Protect: true, Type: FieldType.Secret)]));

            if (marks)
            {
                NotSecretKeys.Mark(vault, _project, "EXTRA");
            }
        }
    }

    /// <summary>One copy took the mark off and put it back, the other took it off: the two disagree, so it is hidden.</summary>
    [Fact]
    public void A_mark_put_back_in_one_copy_does_not_undo_the_other_taking_it_off()
    {
        MarkInBoth();
        Edit(Theirs, vault => NotSecretKeys.MakeSecret(vault, _project, "PORT"));
        Edit(Mine, vault =>
        {
            NotSecretKeys.MakeSecret(vault, _project, "PORT");
            NotSecretKeys.Mark(vault, _project, "PORT");
        });

        InBothOrders(merged => Assert.Null(Shown(merged, "PORT")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_value_the_other_copys_app_protected_is_hidden(bool protectedLast)
    {
        MarkInBoth();
        InOrder(
            protectedLast,
            () => Edit(Mine, vault => Apply(vault, Set("PORT", "8080"))),
            () =>
            {
                _clock.Advance(TimeSpan.FromMinutes(1));
                ForeignEdit.Apply(Theirs, _master, "PORT", _clock.GetUtcNow().UtcDateTime, entry => entry.Strings.Set("PORT", new ProtectedString(true, "3000")));
            });

        InBothOrders(merged => Assert.Null(Shown(merged, "PORT")));
    }

    /// <summary>Two copies whose record of the project shares no version say nothing of who changed the mark, so one only one holds is hidden and one both hold stays.</summary>
    [Fact]
    public void With_no_shared_version_only_a_key_both_copies_mark_shows()
    {
        MarkInBoth();
        Edit(Mine, vault => NotSecretKeys.Mark(vault, _project, "HOST"));
        Edit(Theirs, vault => Apply(vault, Set("LATER", "made-up")));
        ForgetVersions(Mine);
        ForgetVersions(Theirs);

        InBothOrders(merged =>
        {
            Assert.Equal("3000", Shown(merged, "PORT"));
            Assert.Null(Shown(merged, "HOST"));
        });

        // Marked again, it shows, and a later merge of an old copy doesn't undo that.
        Edit(Mine, vault => NotSecretKeys.Mark(vault, _project, "HOST"));
        Merge(Mine, Theirs);
        using var again = ClaimedVault.Open(Mine, _master, _clock);
        Assert.Equal("localhost", Shown(again, "HOST"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void With_no_shared_version_a_value_either_copy_protects_is_hidden(bool protectedLast)
    {
        MarkInBoth();
        InOrder(protectedLast, () => EditAlone(Mine, isProtected: false), () => EditAlone(Theirs, isProtected: true));

        InBothOrders(merged => Assert.Null(Shown(merged, "PORT")));

        void EditAlone(string path, bool isProtected)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            ForeignEdit.Apply(path, _master, "PORT", _clock.GetUtcNow().UtcDateTime, entry =>
            {
                entry.History.Clear();
                entry.Strings.Set("PORT", new ProtectedString(isProtected, isProtected ? "3000" : "8080"));
            });
        }
    }

    private void MarkInBoth()
    {
        Edit(Mine, vault => NotSecretKeys.Mark(vault, _project, "PORT"));
        File.Copy(Mine, Theirs, overwrite: true);
    }

    private static void InOrder(bool secondLast, Action first, Action second)
    {
        (secondLast ? first : second)();
        (secondLast ? second : first)();
    }

    private void ForgetVersions(string path)
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        ForeignEdit.InFile(path, _master, database =>
        {
            foreach (var record in database.RootGroup.GetEntries(true).Where(entry => entry.Strings.Exists(ProjectRecordText.IdField)))
            {
                record.History.Clear();
            }
        });
    }

    private void Edit(string path, Action<Vault> edit)
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        using var vault = ClaimedVault.Open(path, _master, _clock);
        edit(vault);
        vault.Save();
    }

    private void InBothOrders(Action<Vault> check)
    {
        var second = Copied(Theirs);
        var mine = Copied(Mine);
        Merge(Mine, Theirs);
        Merge(second, mine);
        Check(Mine);
        Check(second);
        Merge(Mine, second);
        Check(Mine);

        void Check(string path)
        {
            using var vault = ClaimedVault.Open(path, _master, _clock);
            check(vault);
        }
    }

    private void Merge(string into, string from)
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        using var vault = ClaimedVault.Open(into, _master, _clock);
        var merged = vault.MergeConflictedCopy(Copied(from), save: true);
        Assert.True(merged.Outcome == VaultMergeSaveOutcome.Saved, merged.Reason);
    }

    private string Copied(string path)
    {
        var copy = Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"copy-{++_copies}.kdbx"));
        File.Copy(path, copy);
        return copy;
    }

    private static ProjectTableChange Set(string key, string value) => new(ProjectTableChangeKind.SetValue, key, "dev", value);

    private static void Apply(Vault vault, params ProjectTableChange[] changes) => ProjectTableEdit.Apply(vault, _project, changes);

    private string? Shown(Vault vault, string key)
    {
        var plain = ProjectTable.Read(vault, _project, _marks, TimeProvider.System).Keys.Single(each => each.Name == key).Cells.Single(cell => cell.HasValue).Plain;
        Assert.Equal(plain is null, vault.Fields(EnvStore.VariableItem(_project, key))!.Single().IsProtected);
        return plain;
    }
}
