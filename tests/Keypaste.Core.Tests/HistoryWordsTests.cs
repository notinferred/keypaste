using System.Security.Cryptography;
using Keypaste.Core.Editing;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Whether an edit leaves an item without an earlier version, and what each kind of edit says of it before and after.</summary>
[Trait("Level", "Integration")]
public sealed class HistoryWordsTests : IDisposable
{
    private static readonly EntryName _stripe = new("api", "Stripe");
    private static readonly EntryName _token = new("env/billing", "TOKEN");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-history-words-").FullName;
    private readonly string _path;
    private readonly EditScene _scene = new(DateTimeOffset.UnixEpoch);

    public HistoryWordsTests()
    {
        _path = Path.Combine(_directory, "vault.kdbx");
        using var vault = ClaimedVault.Create(_path, HistoryOverLimitFile.Password);
        vault.AddEntry(new VaultEntry { GroupPath = _stripe.GroupPath, Title = _stripe.Title, Password = "first" });
        vault.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Only_an_item_that_is_there_and_doesnt_fit_loses_its_version()
    {
        using var vault = Open();
        EntryName missing = new("api", "Nothing");
        var fits = ReplacedVersions.Of(vault, _stripe, missing);
        Assert.False(fits.AreLostFrom(vault));

        TooLargeForHistory.Make(vault, _stripe);
        Assert.False(fits.AreLostFrom(vault));
        var tooLarge = ReplacedVersions.Of(vault, missing, _stripe);
        Assert.False(tooLarge.AreLostFrom(vault));

        Apply(vault, new SetPassword(_stripe, NewSecret.Of("second")));

        Assert.True(tooLarge.AreLostFrom(vault));
        Assert.False(ReplacedVersions.Of(vault, missing).AreLostFrom(vault));
    }

    public static TheoryData<string> Edits => ["password", "details", "field", "rotate", "remove field", "attach", "remove attachment"];

    /// <summary>Every edit of an item over the size limit is told apart, and its preview promised nothing.</summary>
    [Theory]
    [MemberData(nameof(Edits))]
    public void An_edit_of_an_item_over_the_size_limit_says_no_earlier_version_was_kept(string kind)
    {
        using var vault = Open();
        Assert.True(vault.SetFields(_stripe, [new FieldWrite("Region", "eu")]));
        TooLargeForHistory.Make(vault, _stripe);
        TerminalEdit edit = kind switch
        {
            "password" => new SetPassword(_stripe, NewSecret.Of("second")),
            "details" => new SetDetails(_stripe, "alex", null, null, null),
            "field" => new SetFields(_stripe, [new FieldWrite("Region", "us")]),
            "rotate" => new RotatePassword(_stripe, SecretRecipe.Default),
            "remove field" => new RemoveField("api/Stripe", "Region"),
            "attach" => new AttachFile(_stripe, "1.bin", 2, Convert.ToHexStringLower(SHA256.HashData([1, 2]))) { Content = [1, 2] },
            _ => new RemoveAttachment("api/Stripe", "1.bin"),
        };

        var preview = TerminalEdits.Check(vault, edit, _scene).Preview!;
        var done = TerminalEdits.Apply(vault, edit, _scene, preview).Done!;

        Assert.Empty(vault.ReadHistory(_stripe)!);
        Assert.True(done.HistoryDropped);
        Assert.Equal(HistoryWords.NotKept, done.HistoryNote);
        Assert.DoesNotContain(preview.Changes, line => line.Contains("in history", StringComparison.Ordinal) || line.Contains("its history", StringComparison.Ordinal) || line.Contains("item's history", StringComparison.Ordinal));
        Assert.Equal(1, preview.Changes.Count(line => line.Contains("no earlier version is kept, since the item doesn't fit", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>A vault that keeps no history drops a small item's version too, and the same sentence is true of it.</summary>
    [Fact]
    public void A_vault_that_keeps_no_history_drops_every_edits_version_but_a_new_item_loses_nothing()
    {
        ForeignXml.Edit(_path, HistoryOverLimitFile.Password, xml => xml.Replace("<HistoryMaxItems>10<", "<HistoryMaxItems>0<", StringComparison.Ordinal));
        using var vault = Open();

        Assert.True(Apply(vault, new SetPassword(_stripe, NewSecret.Of("second"))).HistoryDropped);

        var created = Apply(vault, new EnvSetKey("billing", "dev", "TOKEN", null, NewSecret.Of("one")));
        Assert.False(created.HistoryDropped);
        Assert.True(Apply(vault, new EnvSetKey("billing", "dev", "TOKEN", null, NewSecret.Of("two"))).HistoryDropped);
        Assert.Empty(vault.ReadHistory(_token)!);
    }

    [Fact]
    public void A_variable_removed_from_an_item_that_stays_says_no_earlier_version_was_kept()
    {
        using var vault = Open();
        Apply(vault, new EnvSetKey("billing", "dev", "TOKEN", null, NewSecret.Of("one")));
        TooLargeForHistory.Make(vault, _token);

        Assert.True(Apply(vault, new EnvRemoveKey("billing", "dev", "TOKEN", null)).HistoryDropped);

        Assert.NotNull(vault.Find(_token));
    }

    /// <summary>An item that goes to Trash with its last variable is whole there, so nothing is lost even where the vault keeps no history.</summary>
    [Fact]
    public void A_variable_that_takes_its_item_to_trash_is_not_lost()
    {
        ForeignXml.Edit(_path, HistoryOverLimitFile.Password, xml => xml.Replace("<HistoryMaxItems>10<", "<HistoryMaxItems>0<", StringComparison.Ordinal));
        using var vault = Open();
        Apply(vault, new EnvSetKey("billing", "dev", "TOKEN", null, NewSecret.Of("one")));
        Apply(vault, new EnvSetKey("billing", "dev", "REGION", null, NewSecret.Of("eu")));

        Assert.False(Apply(vault, new EnvRemoveKey("billing", "dev", "TOKEN", null)).HistoryDropped);

        Assert.Null(vault.Find(_token));
    }

    [Fact]
    public void An_import_that_updates_several_items_speaks_of_some()
    {
        using var vault = Open();
        Apply(vault, new EnvSetKey("billing", "dev", "TOKEN", null, NewSecret.Of("one")));
        Apply(vault, new EnvSetKey("billing", "dev", "REGION", null, NewSecret.Of("eu")));
        TooLargeForHistory.Make(vault, _token);

        var done = Apply(vault, new EnvPullFile("billing", "dev", null, "TOKEN=two\nREGION=us\nNEW=three\n"));

        Assert.Equal(HistoryWords.SomeNotKept, done.HistoryNote);
        Assert.Single(vault.ReadHistory(new EntryName("env/billing", "REGION"))!);
    }

    /// <summary>A variable an import adds to an item that is there edits that item too.</summary>
    [Fact]
    public void An_import_that_only_adds_to_an_item_over_the_size_limit_says_so()
    {
        using var vault = Open();
        Apply(vault, new EnvSetKey("billing", "dev", "TOKEN", null, NewSecret.Of("one")));
        TooLargeForHistory.Make(vault, _token);

        var done = Apply(vault, new EnvPullFile("billing", "dev", "env/billing/TOKEN", "REGION=eu\n"));

        Assert.Empty(vault.ReadHistory(_token)!);
        Assert.Equal(HistoryWords.NotKept, done.HistoryNote);
    }

    private EditDone Apply(Vault vault, TerminalEdit edit) => TerminalEdits.Apply(vault, edit, _scene, shown: null).Done!;

    private Vault Open() => ClaimedVault.Open(_path, HistoryOverLimitFile.Password);
}
