using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste set</c> creates an item or changes one part of it, keeps the old value in history, never prints a value
/// and never writes keypaste's own groups. A held vault is <c>HeldVaultRefusalTests</c>'s and <c>RoutedEditTests</c>'.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SetVerbTests : IDisposable
{
    private const string _master = "set-verb-master";
    private const string _value = "SET-SENTINEL-6e1d";

    private readonly CliHarness _harness = new();

    public SetVerbTests()
    {
        _harness.SeedVault(_master);
        _harness.Prompt.PromptsSeen.Clear();
    }

    public void Dispose() => _harness.Dispose();

    private int Set(params string[] args) => _harness.Run(["set", .. args, "--vault", _harness.VaultPath]);

    private VaultEntry? Read(string group, string title)
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        return vault.Find(new EntryName(group, title));
    }

    [Fact]
    public void Set_Creates()
    {
        _harness.Prompt.Enqueue(_master, _value);

        _harness.AssertExit(ExitCode.Success, Set("Banking/Chase"));

        Assert.Equal(_value, Read("Banking", "Chase")?.Password);
        Assert.Contains("  ✓ created Banking/Chase" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Out);
    }

    [Fact]
    public void Set_UpdatesOnlyThePassword_KeepingHistory()
    {
        _harness.Prompt.Enqueue(_master, "old-value");
        _harness.AssertExit(ExitCode.Success, Set("Banking/Chase"));
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Set("Banking/Chase", "--username", "alex", "--url", "https://chase.example", "--notes", "n"));
        _harness.Stderr.GetStringBuilder().Clear();

        _harness.Prompt.Enqueue(_master, _value);
        _harness.AssertExit(ExitCode.Success, Set("Banking/Chase"));

        var entry = Read("Banking", "Chase");
        Assert.NotNull(entry);
        Assert.Equal(_value, entry.Password);
        Assert.Equal("alex", entry.Username);
        Assert.Equal("https://chase.example", entry.Url);
        Assert.Equal("n", entry.Notes);
        Assert.Contains("  ✓ updated Banking/Chase · the old value stays in history" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Contains(vault.ReadHistory(new EntryName("Banking", "Chase"))!, revision => revision.Fields.Password == "old-value");
    }

    /// <summary>A missing item is created, and the line says how much was generated.</summary>
    [Fact]
    public void Set_Generate_OnAMissingItem_CreatesIt_AndSaysItsSize()
    {
        _harness.Prompt.Enqueue(_master);

        _harness.AssertExit(ExitCode.Success, Set("api/token", "--generate", "--length", "40"));

        var password = Read("api", "token")?.Password;
        Assert.NotNull(password);
        Assert.Equal(40, password.Length);
        Assert.DoesNotContain(password, _harness.Out + _harness.Err, StringComparison.Ordinal);
        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Contains("  ✓ created api/token · 40-character password generated" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Set_Generate_ReplacesThePassword_KeepingTheRestAndHistory()
    {
        _harness.Prompt.Enqueue(_master, "old-value");
        _harness.AssertExit(ExitCode.Success, Set("Banking/Chase"));
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Set("Banking/Chase", "--username", "alex"));
        _harness.ResetOutput();

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Set("Banking/Chase", "--generate"));

        var entry = Read("Banking", "Chase")!;
        Assert.Equal(PasswordGenerator.DefaultLength, entry.Password.Length);
        Assert.Equal("alex", entry.Username);
        Assert.StartsWith(
            $"  ✓ updated Banking/Chase · {PasswordGenerator.DefaultLength}-character password generated · the old value stays in history" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(entry.Password, _harness.Out + _harness.Err, StringComparison.Ordinal);

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Contains(vault.ReadHistory(new EntryName("Banking", "Chase"))!, revision => revision.Fields.Password == "old-value");
    }

    [Fact]
    public void Set_Generate_Words_SaysThePassphrasesSize()
    {
        _harness.Prompt.Enqueue(_master);

        _harness.AssertExit(ExitCode.Success, Set("api/phrase", "--generate", "--words", "6", "--separator", "."));

        Assert.Equal(6, Read("api", "phrase")!.Password.Split('.').Length);
        Assert.Contains("  ✓ created api/phrase · 6-word passphrase generated", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>The help says generating changes the vault only, not the password at the site.</summary>
    [Fact]
    public void Set_Help_SaysGeneratingChangesTheVaultOnly()
    {
        _harness.AssertExit(ExitCode.Success, _harness.Run("set", "--help"));

        Assert.Contains("changes the vault only; change the password at the site or provider too", _harness.Out.ReplaceLineEndings(" "), StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>--username</c>, <c>--url</c> and <c>--notes</c> on an item that is not there create it with them and its password,
    /// asked for once from a pipe and twice when typed. A new item is never made without one.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Set_Details_OnANewItem_AskForItsPassword(bool typed)
    {
        string[] asked = typed ? [CliHarness.MasterPasswordPrompt, "Value: ", "Confirm value: "] : [CliHarness.MasterPasswordPrompt, "Value: "];
        _harness.Prompt.Interactive = typed;
        _harness.Prompt.Enqueue([_master, .. Enumerable.Repeat(_value, asked.Length - 1)]);

        _harness.AssertExit(ExitCode.Success, Set("Work/github", "--username", "alex", "--url", "https://github.example"));

        var entry = Read("Work", "github")!;
        Assert.Equal(("alex", "https://github.example", _value), (entry.Username, entry.Url, entry.Password));
        Assert.Equal(asked, _harness.Prompt.PromptsSeen);
        Assert.Contains("keypaste set: 'Work/github' is a new item, so it needs a password too; --generate makes one" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
        Assert.Contains("  ✓ created Work/github" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_value, _harness.Out + _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>With no password given, a new item is not made: nothing is written.</summary>
    [Fact]
    public void Set_Details_OnANewItem_WithNoPasswordGiven_WriteNothing()
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        _harness.Prompt.Interactive = false;
        _harness.Prompt.Enqueue(_master);

        _harness.AssertExit(ExitCode.UsageError, Set("Work/github", "--username", "alex"));

        Assert.Contains("keypaste set: No value given. Type it at the prompt or pipe it in.", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Fact]
    public void Set_Details_UpdateOnlyWhatIsNamed_KeepingThePasswordAndHistory()
    {
        _harness.Prompt.Enqueue(_master, _value);
        _harness.AssertExit(ExitCode.Success, Set("Work/github"));
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Set("Work/github", "--username", "old", "--notes", "kept"));
        _harness.ResetOutput();

        _harness.Prompt.PromptsSeen.Clear();
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Set("Work/github", "--username", "alex", "--url", "https://github.example"));

        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        var entry = Read("Work", "github")!;
        Assert.Equal(_value, entry.Password);
        Assert.Equal("alex", entry.Username);
        Assert.Equal("https://github.example", entry.Url);
        Assert.Equal("kept", entry.Notes);
        Assert.StartsWith("  ✓ set username and URL on Work/github · the item's earlier state stays in history" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Contains(vault.ReadHistory(new EntryName("Work", "github"))!, revision => revision.Fields.Username == "old");
    }

    [Fact]
    public void Set_Details_WithGenerate_ReplaceThePasswordInTheSameEdit()
    {
        _harness.Prompt.Enqueue(_master, _value);
        _harness.AssertExit(ExitCode.Success, Set("Work/github"));
        _harness.ResetOutput();

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Set("Work/github", "--notes", "rotated", "--generate", "--length", "32"));

        var entry = Read("Work", "github")!;
        Assert.Equal(32, entry.Password.Length);
        Assert.Equal("rotated", entry.Notes);
        Assert.StartsWith("  ✓ set notes and password on Work/github · 32-character password generated · the item's earlier state stays in history" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
    }

    /// <summary><c>--password</c> asks for the password, once from a pipe, and sends it with the details as one edit.</summary>
    [Fact]
    public void Set_Details_WithPassword_CreateTheItemWithAPipedPassword()
    {
        _harness.Prompt.Interactive = false;
        _harness.Prompt.Enqueue(_master, _value);

        _harness.AssertExit(ExitCode.Success, Set("Work/github", "--username", "alex", "--url", "https://github.example", "--password"));

        var entry = Read("Work", "github")!;
        Assert.Equal((_value, "alex", "https://github.example"), (entry.Password, entry.Username, entry.Url));
        Assert.Equal([CliHarness.MasterPasswordPrompt, "Value: "], _harness.Prompt.PromptsSeen);
        Assert.StartsWith("  ✓ created Work/github" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_value, _harness.Out + _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Set_Details_WithPassword_UpdateBothInOneRevision_AskingTwiceWhenTyped()
    {
        _harness.Prompt.Enqueue(_master, "old-value");
        _harness.AssertExit(ExitCode.Success, Set("Work/github"));
        int revisions;
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            revisions = vault.ReadHistory(new EntryName("Work", "github"))!.Count;
        }

        _harness.ResetOutput();
        _harness.Prompt.PromptsSeen.Clear();
        _harness.Prompt.Interactive = true;
        _harness.Prompt.Enqueue(_master, _value, _value);

        _harness.AssertExit(ExitCode.Success, Set("Work/github", "--username", "alex", "--url", "https://github.example", "--password"));

        var entry = Read("Work", "github")!;
        Assert.Equal((_value, "alex", "https://github.example"), (entry.Password, entry.Username, entry.Url));
        Assert.Equal([CliHarness.MasterPasswordPrompt, "Value: ", "Confirm value: "], _harness.Prompt.PromptsSeen);
        Assert.StartsWith("  ✓ set username, URL and password on Work/github · the item's earlier state stays in history" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_value, _harness.Out + _harness.Err, StringComparison.Ordinal);

        using var after = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Equal(revisions + 1, after.ReadHistory(new EntryName("Work", "github"))!.Count);
        Assert.Contains(after.ReadHistory(new EntryName("Work", "github"))!, revision => revision.Fields.Password == "old-value");
    }

    /// <summary><c>--password</c> alone is plain <c>set</c>, so a script may always write it.</summary>
    [Fact]
    public void Set_PasswordAlone_IsPlainSet()
    {
        _harness.Prompt.Interactive = false;
        _harness.Prompt.Enqueue(_master, _value);

        _harness.AssertExit(ExitCode.Success, Set("solo", "--password"));

        Assert.Equal(_value, Read(string.Empty, "solo")?.Password);
        Assert.Equal([CliHarness.MasterPasswordPrompt, "Value: "], _harness.Prompt.PromptsSeen);
        Assert.StartsWith("  ✓ created solo" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A path two items answer to is refused rather than written to whichever the vault lists first.</summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData("--generate", null)]
    [InlineData("--username", "alex")]
    public void Set_APathTwoItemsAnswerTo_IsRefused_AndWritesNothing(string? flag, string? value)
    {
        string[] part = [.. new[] { flag, value }.OfType<string>()];

        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "a", Title = "b/c", Password = "slashed" });
            vault.AddEntry(new VaultEntry { GroupPath = "a/b", Title = "c", Password = "nested" });
            vault.Save();
        }

        var before = File.ReadAllBytes(_harness.VaultPath);
        _harness.Prompt.Enqueue(_master, _value);

        _harness.AssertExit(ExitCode.InternalError, Set(["a/b/c", .. part]));

        Assert.Contains("'a/b/c' names more than one item", _harness.Err, StringComparison.Ordinal);
        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Theory]
    [InlineData("--type applies to --field", "--type", "secret")]
    [InlineData("--field values are typed, piped or read from a file, not generated", "--field", "KEY", "--generate")]
    [InlineData("--field is given on its own; set --username, --url and --notes in another run", "--field", "KEY", "--url", "u")]
    [InlineData("--attach is given on its own; set the item's other parts in another run", "--attach", "f.txt", "--username", "u")]
    [InlineData("--attach is given on its own; set the item's other parts in another run", "--attach", "f.txt", "--generate")]
    [InlineData("--name applies to --attach", "--name", "n")]
    [InlineData("--password and --generate both give the password; use one", "--password", "--generate")]
    [InlineData("--password and --generate both give the password; use one", "--username", "u", "--password", "--generate")]
    [InlineData("--field is given on its own; set the password in another run", "--field", "KEY", "--password")]
    [InlineData("--attach is given on its own; set the item's other parts in another run", "--attach", "f.txt", "--password")]
    public void Set_PartsThatDoNotGoTogether_AreRefused_BeforeAnything(string refusal, params string[] parts)
    {
        _harness.AssertExit(ExitCode.UsageError, Set(["solo", .. parts]));

        Assert.StartsWith($"keypaste set: {refusal}" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Prompt.PromptsSeen);
    }

    [Fact]
    public void Set_Attach_AddsAFile_ThenReplacesTheOneOfThatName()
    {
        _harness.Prompt.Enqueue(_master, _value);
        _harness.AssertExit(ExitCode.Success, Set("Work/github"));
        var file = Path.Combine(_harness.Directory, "notes.txt");
        File.WriteAllText(file, "first");
        _harness.ResetOutput();

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Set("Work/github", "--attach", file));
        Assert.StartsWith("  ✓ attached notes.txt to Work/github · ", _harness.Err, StringComparison.Ordinal);

        File.WriteAllText(file, "second, longer");
        _harness.ResetOutput();
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Set("Work/github", "--attach", file, "--name", "renamed.txt"));
        Assert.StartsWith("  ✓ attached renamed.txt to Work/github · ", _harness.Err, StringComparison.Ordinal);

        _harness.ResetOutput();
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Set("Work/github", "--attach", file));
        Assert.StartsWith("  ✓ replaced notes.txt on Work/github · ", _harness.Err, StringComparison.Ordinal);
        Assert.EndsWith(" · what it held stays in history" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        var attachments = vault.Attachments(new EntryName("Work", "github"))!;
        Assert.Equal(["notes.txt", "renamed.txt"], attachments.Select(attachment => attachment.Name).Order(StringComparer.Ordinal));
        Assert.Equal("second, longer".Length, attachments.Single(attachment => attachment.Name == "notes.txt").Size);
    }

    [Fact]
    public void Set_Attach_ToAMissingItem_CreatesIt_AndAMissingFileExits3BeforeThePassword()
    {
        var file = Path.Combine(_harness.Directory, "notes.txt");

        _harness.AssertExit(ExitCode.NotFound, Set("Work/github", "--attach", file));
        Assert.Contains($"keypaste set: no file at '{file}'", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Prompt.PromptsSeen);

        File.WriteAllText(file, "content");
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Set("Work/github", "--attach", file));
        Assert.Contains("created Work/github holding notes.txt", _harness.Err, StringComparison.Ordinal);
        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Equal([new EntryAttachment("notes.txt", 7)], vault.Attachments(new EntryName("Work", "github")));
        Assert.Empty(vault.ReadHistory(new EntryName("Work", "github"))!);
    }

    [Fact]
    public void Set_PipedValue()
    {
        _harness.Prompt.Interactive = false;
        _harness.Prompt.Enqueue(_master, _value);

        _harness.AssertExit(ExitCode.Success, Set("solo"));

        Assert.Equal(_value, Read(string.Empty, "solo")?.Password);
        Assert.Equal([CliHarness.MasterPasswordPrompt, "Value: "], _harness.Prompt.PromptsSeen);
    }

    [Fact]
    public void Set_Interactive_AsksTwice_AndAMismatchSavesNothing()
    {
        _harness.Prompt.Interactive = true;
        _harness.Prompt.Enqueue(_master, _value, "something else");

        _harness.AssertExit(ExitCode.UsageError, Set("solo"));

        Assert.Null(Read(string.Empty, "solo"));
        Assert.Equal([CliHarness.MasterPasswordPrompt, "Value: ", "Confirm value: "], _harness.Prompt.PromptsSeen);
        Assert.Contains("did not match; nothing was saved", _harness.Err, StringComparison.Ordinal);

        _harness.Prompt.Enqueue(_master, _value, _value);
        _harness.AssertExit(ExitCode.Success, Set("solo"));
        Assert.Equal(_value, Read(string.Empty, "solo")?.Password);
    }

    [Theory]
    [InlineData(".keypaste/tokens/t1", ".keypaste/tokens/t1")]
    [InlineData(".keypaste/x", ".keypaste/x")]
    [InlineData(".KEYPASTE/x", ".KEYPASTE/x")]
    [InlineData("/.keypaste/tokens/x", ".keypaste/tokens/x")]
    [InlineData(".keypaste//x", ".keypaste/x")]
    [InlineData("//.keypaste/x", ".keypaste/x")]
    public void Set_Reserved_IsRefused(string path, string shown)
    {
        _harness.AssertExit(ExitCode.UsageError, Set(path));

        Assert.Contains($"keypaste set: {shown} is keypaste's own group; it cannot be written here", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Prompt.PromptsSeen);
    }

    [Theory]
    [InlineData("/Banking/Chase")]
    [InlineData("Banking//Chase")]
    [InlineData("//Banking/Chase")]
    public void Set_WithEmptySegments_UpdatesTheExistingEntry(string path)
    {
        _harness.Prompt.Enqueue(_master, "old-value");
        _harness.AssertExit(ExitCode.Success, Set("Banking/Chase"));
        _harness.Stderr.GetStringBuilder().Clear();

        _harness.Prompt.Enqueue(_master, _value);
        _harness.AssertExit(ExitCode.Success, Set(path));

        Assert.Contains("  ✓ updated Banking/Chase", _harness.Err, StringComparison.Ordinal);
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Equal(_value, vault.Find(new EntryName("Banking", "Chase"))?.Password);
        Assert.Single(vault.ReadEntries(), entry => entry.Title == "Chase");
    }

    public static TheoryData<string> NewItemParts => ["", "--username alex", "--username alex --password"];

    /// <summary>A new item's title is refused before its password is asked for, whichever parts the run sets.</summary>
    [Theory]
    [MemberData(nameof(NewItemParts))]
    public void Set_ANewEntryWithATitleCoreRefuses_IsRefused_BeforeTheValue(string parts)
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        _harness.Prompt.Enqueue(_master, _value, _value);

        _harness.AssertExit(ExitCode.UsageError, Set(["Banking/Chase ", .. parts.Split(' ', StringSplitOptions.RemoveEmptyEntries)]));

        Assert.Contains("keypaste set: The item title cannot begin or end with whitespace.", _harness.Err, StringComparison.Ordinal);
        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Set_NeverEchoesTheValue(bool update)
    {
        if (update)
        {
            _harness.Prompt.Enqueue(_master, "first");
            _harness.AssertExit(ExitCode.Success, Set("secrets/target"));
        }

        _harness.Prompt.Enqueue(_master, _value);
        _harness.AssertExit(ExitCode.Success, Set("secrets/target"));

        Assert.DoesNotContain(_value, _harness.Out + _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("first", _harness.Out + _harness.Err, StringComparison.Ordinal);
    }
}
