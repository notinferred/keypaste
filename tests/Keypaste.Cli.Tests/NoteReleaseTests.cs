using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>What the terminal prints of a note, an item's own or a custom one, is the same whether the file protects it and whether keypaste only guessed its type.</summary>
[Trait("Level", "Integration")]
public sealed class NoteReleaseTests : IDisposable
{
    private const string _master = "note-release-master";
    private const string _own = "own first line";
    private const string _value = "custom first line";

    private static readonly EntryName _item = new("work", "stripe");

    private readonly CliHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void Show_and_get_mask_a_note_until_reveal_and_then_print_it_whole(bool isProtected, bool savedSince, bool isGuessed)
    {
        Seed(isProtected, savedSince, isGuessed);

        var masked = Run("show", "work/stripe");
        Assert.DoesNotContain(_own, masked, StringComparison.Ordinal);
        Assert.DoesNotContain(_value, masked, StringComparison.Ordinal);
        Assert.Contains("notes     ********", masked, StringComparison.Ordinal);
        Assert.Contains("Runbook   ********  note", masked, StringComparison.Ordinal);

        var revealed = Run("show", "work/stripe", "--reveal");
        Assert.Contains($"notes     {_own}", revealed, StringComparison.Ordinal);
        Assert.Contains($"Runbook   {_value}  note{(isGuessed ? ", guessed" : string.Empty)}", revealed, StringComparison.Ordinal);

        using (var document = JsonDocument.Parse(Run("show", "work/stripe", "--reveal", "--json")))
        {
            Assert.Equal(
                [("password", "secret", "p"), ("notes", "note", _own), ("Runbook", "note", _value)],
                document.RootElement.GetProperty("fields").EnumerateArray().Select(field => (field.GetProperty("name").GetString(), field.GetProperty("type").GetString(), field.GetProperty("value").GetString())));
        }

        Assert.Equal(_own, Run("get", "work/stripe", "--field", "notes", "--reveal").TrimEnd());
        Assert.Equal(_value, Run("get", "work/stripe", "--field", "Runbook", "--reveal").TrimEnd());
    }

    private string Run(params string[] args)
    {
        var before = _harness.Out.Length;
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, _harness.Run([.. args, "--vault", _harness.VaultPath]));
        return _harness.Out[before..];
    }

    private void Seed(bool isProtected, bool savedSince, bool isGuessed)
    {
        _harness.SeedVault(_master);

        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title, Password = "p", Notes = _own });
            Assert.True(vault.SetFields(_item, [new FieldWrite("Runbook", _value, Protect: isProtected, Type: FieldType.Note, TypeGuessed: isGuessed)]));
            vault.Save();
        }

        if (isProtected)
        {
            ForeignEdit.ProtectNotes(_harness.VaultPath, _master);
        }

        using var opened = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Equal((isProtected, isProtected), (opened.NotesField(_item)!.IsProtected, opened.Fields(_item)!.Single().IsProtected));

        if (savedSince)
        {
            opened.AddEntry(new VaultEntry { GroupPath = "work", Title = "other" });
            opened.Save();
        }
    }
}
