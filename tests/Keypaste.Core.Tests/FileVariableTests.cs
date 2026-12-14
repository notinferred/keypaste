using System.Text;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A File variable is a project item's attachment named like a variable: a run's set carries it as its content, marked to be served,
/// where a listing, an export and every other path that writes a value out never does.
/// </summary>
[Trait("Level", "Integration")]
public sealed class FileVariableTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private static readonly byte[] _content = Encoding.UTF8.GetBytes("-----BEGIN SENTINEL KEY-----\nSENTINEL-FILE-VARIABLE\n-----END SENTINEL KEY-----\n");
    private static readonly EntryName _item = new(string.Empty, "deploy");
    private static readonly DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-file-variable-").FullName;
    private readonly ManualClock _clock = new(_now);
    private readonly Vault _vault;

    public FileVariableTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _master);
        _vault.CreateEntry(
            new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title },
            [new FieldWrite("REGION", "eu-west-1", Protect: false, FieldType.Text)],
            ["env:acme:dev"]);
        Assert.True(_vault.AddAttachment(_item, "DEPLOY_KEY", new MemoryStream(_content), out _));
        Assert.True(_vault.AddAttachment(_item, "notes.pdf", new MemoryStream([1, 2, 3]), out _));
        _vault.Save();
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void A_run_gets_an_attachment_named_like_a_variable_marked_as_a_file()
    {
        var resolved = EnvResolution.Resolve(_vault, "acme", "dev", _clock);

        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        Assert.Equal(["DEPLOY_KEY", "REGION"], resolved.Keys);
        var file = resolved.VariableOf("DEPLOY_KEY")!;
        Assert.True(file.IsFile);
        Assert.Equal(_content, Convert.FromBase64String(file.Value));
        Assert.False(resolved.VariableOf("REGION")!.IsFile);
        Assert.Equal("attachment:DEPLOY_KEY", resolved.SourceOf("DEPLOY_KEY")!.Field);
    }

    /// <summary>A reference file's line naming a File variable gives a File variable under the line's own name, never its content as text.</summary>
    [Fact]
    public void A_reference_to_a_file_variable_is_a_file_variable()
    {
        Assert.True(EnvReferenceFile.TryParse("SIGNING_KEY=kp://acme/dev/DEPLOY_KEY\nAREA=kp://acme/dev/REGION\n"u8.ToArray(), out var document));

        var resolved = EnvReferenceResolution.Resolve(_vault, document, _clock);

        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        Assert.Equal([("SIGNING_KEY", true), ("AREA", false)], resolved.Variables.Select(variable => (variable.Key, variable.IsFile)));
        Assert.Equal(_content, Convert.FromBase64String(resolved.VariableOf("SIGNING_KEY")!.Value));
    }

    /// <summary>A file's content is read only for a release: a listing's or a matrix's read of the vault takes its name and size alone.</summary>
    [Fact]
    public void Only_a_release_reads_a_files_content()
    {
        var file = _vault.ReadEnvSnapshot().Entries.Single(entry => entry.Name == _item).Files.Single(attachment => attachment.Name == "DEPLOY_KEY");

        Assert.Equal((_content.Length, null), (file.Size, file.Base64));
    }

    /// <summary>What a run prints is scrubbed of a file's content as text, as it is of every other value.</summary>
    [Fact]
    public void A_files_content_as_text_is_scrubbed_from_a_runs_output()
    {
        var resolved = EnvResolution.Resolve(_vault, "acme", "dev", _clock);

        Assert.Contains(resolved.ScrubbedFromOutput, scrubbed => scrubbed.Value.Contains("SENTINEL-FILE-VARIABLE", StringComparison.Ordinal));
    }

    [Fact]
    public void A_listing_and_an_export_never_hold_a_files_content()
    {
        var listed = EnvResolution.List(_vault, "acme", "dev");
        var exported = EnvResolution.ListFilled(_vault, "acme", "dev", _clock, out _);

        Assert.Equal(["REGION"], listed.Variables.Select(variable => variable.Key));
        Assert.Equal(["REGION"], exported.Variables.Select(variable => variable.Key));
    }

    [Fact]
    public void An_empty_file_is_refused_by_name()
    {
        Assert.True(_vault.ReplaceAttachment(_item, "DEPLOY_KEY", new MemoryStream(), out _));
        _vault.Save();

        var resolved = EnvResolution.Resolve(_vault, "acme", "dev", _clock);

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.StartsWith("is an empty file", Assert.Single(resolved.Problems).Reason, StringComparison.Ordinal);
    }
}
