using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// Attachments from the terminal: <c>show</c> lists them, <c>set --attach</c> adds or replaces one, <c>rm --attachment</c>
/// removes one and <c>get --attachment -o</c> saves one. Names and sizes are printed, never content, and a file that
/// cannot be attached is refused before the master password.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AttachmentVerbTests : IDisposable
{
    private const string _master = "attachment-verb-master";

    private static readonly EntryName _stripe = new("api", "Stripe");

    private readonly CliHarness _harness = new();

    public AttachmentVerbTests()
    {
        _harness.SeedVault(_master, ("api/Stripe", "login-password"));
        _harness.Prompt.PromptsSeen.Clear();
    }

    public void Dispose() => _harness.Dispose();

    private int Run(params string[] args)
    {
        _harness.Prompt.Enqueue(_master);
        return _harness.Run([.. args, "--vault", _harness.VaultPath]);
    }

    private string Written(string name, byte[] bytes)
    {
        var path = Path.Combine(_harness.Directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private Dictionary<string, byte[]> Held()
    {
        var saves = Directory.CreateTempSubdirectory("keypaste-attachment-held-").FullName;

        try
        {
            using var vault = ClaimedVault.Open(_harness.VaultPath, _master);

            return vault.Attachments(_stripe)!.ToDictionary(
                attachment => attachment.Name,
                attachment =>
                {
                    var path = Path.Combine(saves, Guid.NewGuid().ToString("N"));
                    Assert.Equal(AttachmentSaveOutcome.Saved, vault.SaveAttachment(_stripe, attachment.Name, path, out _));
                    return File.ReadAllBytes(path);
                },
                StringComparer.Ordinal);
        }
        finally
        {
            Directory.Delete(saves, recursive: true);
        }
    }

    private int Revisions()
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        return vault.ReadHistory(_stripe)!.Count;
    }

    private byte[] Bytes() => File.ReadAllBytes(_harness.VaultPath);

    [Fact]
    public void Set_attach_adds_a_file_under_its_own_name_in_one_revision_and_show_names_it_with_its_size()
    {
        var bytes = Enumerable.Range(0, 4096).Select(i => (byte)i).ToArray();
        var file = Written("statement.pdf", bytes);

        _harness.AssertExit(CliApp.ExitSuccess, Run("set", "api/Stripe", "--attach", file));

        Assert.Equal(bytes, Held()["statement.pdf"]);
        Assert.Equal(1, Revisions());
        Assert.StartsWith("  ✓ attached statement.pdf to api/Stripe · 4.0 KiB" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);

        _harness.Stdout.GetStringBuilder().Clear();
        _harness.AssertExit(CliApp.ExitSuccess, Run("show", "api/Stripe"));
        Assert.EndsWith("attachments:" + Environment.NewLine + "  statement.pdf  4.0 KiB" + Environment.NewLine, _harness.Out, StringComparison.Ordinal);

        _harness.Stdout.GetStringBuilder().Clear();
        _harness.AssertExit(CliApp.ExitSuccess, Run("show", "api/Stripe", "--json"));
        Assert.EndsWith(""","attachments":[{"name":"statement.pdf","size":4096}]}""" + Environment.NewLine, _harness.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Set_attach_takes_a_name_and_replaces_the_one_of_that_name_keeping_it_in_history()
    {
        _harness.AssertExit(CliApp.ExitSuccess, Run("set", "api/Stripe", "--attach", Written("notes.txt", [1, 2, 3]), "--name", "Recovery codes.txt"));
        Assert.Equal(new byte[] { 1, 2, 3 }, Held()["Recovery codes.txt"]);

        _harness.ResetOutput();
        _harness.AssertExit(CliApp.ExitSuccess, Run("set", "api/Stripe", "--attach", Written("newer.txt", [4, 5]), "--name", "Recovery codes.txt"));

        Assert.Equal(new byte[] { 4, 5 }, Assert.Single(Held()).Value);
        Assert.Equal(2, Revisions());
        Assert.StartsWith("  ✓ replaced Recovery codes.txt on api/Stripe · 2 bytes · what it held stays in history" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a/b.txt")]
    [InlineData("..")]
    [InlineData(" padded")]
    public void Set_attach_refuses_a_name_before_the_master_password(string name)
    {
        var file = Written("notes.txt", [1]);
        var before = Bytes();

        _harness.AssertExit(CliApp.ExitUsageError, Run("set", "api/Stripe", "--attach", file, "--name", name));

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Equal(before, Bytes());
    }

    [Fact]
    public void Set_attach_refuses_a_missing_file_or_one_over_the_cap_before_the_master_password()
    {
        var missing = Path.Combine(_harness.Directory, "absent.bin");
        var large = Written("large.bin", new byte[EntryAttachment.MaximumSize + 1]);
        var before = Bytes();

        _harness.AssertExit(CliApp.ExitNotFound, Run("set", "api/Stripe", "--attach", missing));
        _harness.AssertExit(CliApp.ExitUsageError, Run("set", "api/Stripe", "--attach", large));
        _harness.AssertExit(CliApp.ExitNotFound, Run("set", "api/Stripe", "--attach", missing, "--name", "large.bin"));
        _harness.AssertExit(CliApp.ExitUsageError, Run("set", "api/Stripe", "--attach", large, "--name", "large.bin"));

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Equal(before, Bytes());
        Assert.Contains("is larger than 5 MiB, the most keypaste attaches", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Rm_attachment_removes_one_attachment_in_one_revision_asking_nothing_and_says_it_stays_in_history()
    {
        _harness.AssertExit(CliApp.ExitSuccess, Run("set", "api/Stripe", "--attach", Written("notes.txt", [1, 2, 3])));
        _harness.ResetOutput();

        _harness.AssertExit(CliApp.ExitSuccess, Run("rm", "api/Stripe", "--attachment", "notes.txt"));

        Assert.Empty(Held());
        Assert.Equal(2, Revisions());
        Assert.StartsWith("  ✓ removed notes.txt from api/Stripe · it stays in history" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);

        _harness.AssertExit(CliApp.ExitNotFound, Run("rm", "api/Stripe", "--attachment", "notes.txt"));
        Assert.Contains("keypaste rm: 'api/Stripe' has no attachment 'notes.txt'", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Get_attachment_writes_the_bytes_to_a_new_file_and_says_it_is_not_encrypted()
    {
        var bytes = Enumerable.Range(0, 300).Select(i => (byte)(i * 7)).ToArray();
        _harness.AssertExit(CliApp.ExitSuccess, Run("set", "api/Stripe", "--attach", Written("statement.pdf", bytes)));
        var destination = Path.Combine(_harness.Directory, "saved.pdf");
        _harness.ResetOutput();

        _harness.AssertExit(CliApp.ExitSuccess, Run("get", "api/Stripe", "--attachment", "statement.pdf", "-o", destination));

        Assert.Equal(bytes, File.ReadAllBytes(destination));
        Assert.StartsWith($"  ✓ saved statement.pdf from api/Stripe to {destination}" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Out);
        Assert.Equal(0, _harness.Clipboard.SetCount);
        Assert.Contains("note: the file is not encrypted", _harness.Err, StringComparison.Ordinal);

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(destination));
        }
    }

    [Fact]
    public void Get_attachment_refuses_an_occupied_path_before_the_master_password_and_an_absent_attachment_writes_nothing()
    {
        _harness.AssertExit(CliApp.ExitSuccess, Run("set", "api/Stripe", "--attach", Written("statement.pdf", [1, 2])));
        var occupied = Written("occupied.pdf", [9]);
        _harness.Prompt.PromptsSeen.Clear();

        _harness.AssertExit(CliApp.ExitUsageError, Run("get", "api/Stripe", "--attachment", "statement.pdf", "-o", occupied));
        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(occupied));

        var absent = Path.Combine(_harness.Directory, "absent.pdf");
        _harness.AssertExit(CliApp.ExitNotFound, Run("get", "api/Stripe", "--attachment", "absent.pdf", "-o", absent));
        Assert.False(File.Exists(absent));
    }

    [Theory]
    [InlineData("get", "api/Stripe", "--attachment", "statement.pdf")]
    [InlineData("get", "api/Stripe", "-o", "out.pdf")]
    [InlineData("get", "api/Stripe", "--attachment", "statement.pdf", "-o", "out.pdf", "--reveal")]
    [InlineData("get", "api/Stripe", "--attachment", "statement.pdf", "-o", "out.pdf", "--field", "notes")]
    [InlineData("get", "api/Stripe", "totp", "--attachment", "statement.pdf", "-o", "out.pdf")]
    public void Get_attachment_without_its_file_or_with_a_flag_that_reads_a_value_is_a_usage_error(params string[] args)
    {
        _harness.AssertExit(CliApp.ExitUsageError, Run(args));

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Empty(_harness.Out);
    }

    [Fact]
    public void Show_of_an_item_without_attachments_lists_none()
    {
        _harness.AssertExit(CliApp.ExitSuccess, Run("show", "api/Stripe"));

        Assert.DoesNotContain("attachments:", _harness.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("set")]
    [InlineData("get")]
    [InlineData("rm")]
    [InlineData("show")]
    public void The_usage_fits_eighty_columns(string verb)
    {
        _harness.AssertExit(CliApp.ExitSuccess, _harness.Run(verb, "--help"));

        Assert.All(_harness.Out.Split(Environment.NewLine), line => Assert.True(line.Length <= 80, $"{line.Length} columns: {line}"));
    }
}
