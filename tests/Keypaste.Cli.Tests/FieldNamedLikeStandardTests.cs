using KeePassLib.Security;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>A terminal never prints a custom field another program called like a standard one, whatever type that program loosened it to.</summary>
[Trait("Level", "Integration")]
public sealed class FieldNamedLikeStandardTests : IDisposable
{
    private const string _master = "named-like-standard-master";
    private const string _held = "SENTINEL-CLI-LIKE-STANDARD";
    private const string _standard = "the-standard-value";

    private readonly CliHarness _harness = new();

    public static TheoryData<string> Names => [.. CredentialFields.All];

    public void Dispose() => _harness.Dispose();

    [Theory]
    [MemberData(nameof(Names))]
    public void Get_and_show_give_the_standard_field_alone(string name)
    {
        Seed(name);

        _harness.AssertExit(ExitCode.Success, Run("get", "Mail", "--field", name, "--reveal"));
        Assert.Equal(_standard + Environment.NewLine, _harness.Out);

        foreach (var form in new[] { "--reveal", "--json" })
        {
            _harness.AssertExit(ExitCode.Success, Run([.. new[] { "show", "Mail", "--reveal", form }.Distinct()]));
            Assert.Contains(_standard, _harness.Out, StringComparison.Ordinal);
            Assert.DoesNotContain(_held, _harness.Out + _harness.Err, StringComparison.Ordinal);
        }
    }

    private void Seed(string name)
    {
        _harness.SeedVault(_master);

        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = string.Empty, Title = "Mail", Username = _standard, Password = _standard, Url = _standard, Notes = _standard });
            vault.Save();
        }

        foreach (var type in new[] { "private-key", "secret" })
        {
            ForeignEdit.Apply(_harness.VaultPath, _master, "Mail", DateTime.UtcNow, entry =>
            {
                entry.Strings.Set(name, new ProtectedString(true, _held));
                entry.CustomData.Set("keypaste.fields", $$"""[{"name":"{{name}}","type":"{{type}}"}]""");
            });
        }

        _harness.Prompt.PromptsSeen.Clear();
    }

    private int Run(params string[] args)
    {
        _harness.Prompt.Enqueue(_master);
        return _harness.Run([.. args, "--vault", _harness.VaultPath]);
    }
}
