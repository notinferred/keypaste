using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>--json</c> on the commands a script reads, writes included, on a vault the CLI opens itself: one object on standard output
/// saying what was done, by name, with a value only under <c>--reveal</c>; the done line stays on standard error.
/// </summary>
[Trait("Level", "Integration")]
public sealed class WriteJsonTests : IDisposable
{
    private const string _master = "write-json-master";

    private readonly CliHarness _cli = new();

    public WriteJsonTests()
    {
        _cli.SeedVault(_master, ("Work/github", "gh-secret"));

        using (var vault = ClaimedVault.Open(_cli.VaultPath, _master))
        {
            vault.SetFields(new EntryName("Work", "github"), [new FieldWrite("KEY", "field-secret")]);
            ProjectVariables.Set(vault, "ci", "DEPLOY_KEY", "deploy-secret");
            vault.Save();
        }

        _cli.ResetOutput();
        _cli.Prompt.PromptsSeen.Clear();
    }

    public void Dispose() => _cli.Dispose();

    private JsonElement Run(int expected, params string[] args)
    {
        _cli.ResetOutput();
        _cli.AssertExit(expected, _cli.Run([.. args, "--json", "--vault", _cli.VaultPath]));

        using var document = JsonDocument.Parse(_cli.Out);
        return document.RootElement.Clone();
    }

    [Fact]
    public void Set_prints_what_it_created_and_never_the_password()
    {
        _cli.Prompt.Enqueue(_master, "new-secret");

        var done = Run(ExitCode.Success, "set", "Work/new");

        Assert.Equal("set", done.GetProperty("action").GetString());
        Assert.Equal("created", done.GetProperty("outcome").GetString());
        Assert.Equal("Work/new", done.GetProperty("item").GetString());
        Assert.DoesNotContain("new-secret", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("✓ created Work/new", _cli.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Rm_field_prints_the_field_it_removed()
    {
        _cli.Prompt.Enqueue(_master);

        var done = Run(ExitCode.Success, "rm", "Work/github", "--field", "KEY");

        Assert.Equal("rm --field", done.GetProperty("action").GetString());
        Assert.Equal("field_removed", done.GetProperty("outcome").GetString());
        Assert.Equal(["KEY"], done.GetProperty("names").EnumerateArray().Select(name => name.GetString()));
    }

    [Fact]
    public void A_refused_write_prints_no_object()
    {
        _cli.Prompt.Enqueue(_master);

        _cli.AssertExit(ExitCode.NotFound, _cli.Run("rm", "Work/absent", "--field", "KEY", "--json", "--vault", _cli.VaultPath));

        Assert.Empty(_cli.Out);
    }

    [Fact]
    public void Project_set_prints_the_variable_and_where_never_its_value()
    {
        _cli.Prompt.Enqueue(_master, "deploy-after");

        var done = Run(ExitCode.Success, "project", "set", "ci", "DEPLOY_KEY");

        Assert.Equal("project set", done.GetProperty("action").GetString());
        Assert.Equal("ci", done.GetProperty("project").GetString());
        Assert.Equal("dev", done.GetProperty("stage").GetString());
        var variable = Assert.Single(done.GetProperty("variables").EnumerateArray());
        Assert.Equal("DEPLOY_KEY", variable.GetProperty("name").GetString());
        Assert.Equal("replaces", variable.GetProperty("change").GetString());
        Assert.DoesNotContain("deploy-", _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_import_prints_each_variable_it_wrote()
    {
        var file = Path.Combine(_cli.Directory, "ci.env");
        File.WriteAllText(file, "NEW_KEY=new-value\n");
        _cli.Prompt.Enqueue(_master);

        var done = Run(ExitCode.Success, "project", "import", "ci", file, "--yes", "--keep");

        Assert.Equal("imported", done.GetProperty("outcome").GetString());
        Assert.Contains(done.GetProperty("variables").EnumerateArray(), row => row.GetProperty("name").GetString() == "NEW_KEY" && row.GetProperty("change").GetString() == "new");
        Assert.DoesNotContain("new-value", _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_tag_prints_the_tag_it_added()
    {
        _cli.Prompt.Enqueue(_master);

        var done = Run(ExitCode.Success, "project", "tag", "ci", "Work/github", "--yes");

        Assert.Equal("project tag", done.GetProperty("action").GetString());
        Assert.Equal("tagged", done.GetProperty("outcome").GetString());
        Assert.Equal("Work/github", done.GetProperty("item").GetString());
    }

    [Fact]
    public void Get_json_says_it_copied_and_prints_the_value_only_with_reveal()
    {
        string? onClipboard = null;
        string? printedBeforeTheWait = null;
        _cli.ClearStrategy.DuringWait = () => (onClipboard, printedBeforeTheWait) = (_cli.Clipboard.Content, _cli.Out);
        _cli.Prompt.Enqueue(_master);

        var copied = Run(ExitCode.Success, "get", "Work/github");

        Assert.Equal(("password", "secret", "value"), Field(copied));
        Assert.True(copied.GetProperty("copied").GetBoolean());
        Assert.False(copied.TryGetProperty("value", out _), $"a copied value must not be printed; stdout was {_cli.Out}");
        Assert.Equal("gh-secret", onClipboard);
        Assert.Equal(_cli.Out, printedBeforeTheWait);

        _cli.Prompt.Enqueue(_master);

        var revealed = Run(ExitCode.Success, "get", "Work/github", "--field", "KEY", "--reveal");

        Assert.Equal("Work/github", revealed.GetProperty("item").GetString());
        Assert.Equal(("KEY", "secret", "value"), Field(revealed));
        Assert.Equal("field-secret", revealed.GetProperty("value").GetString());
    }

    /// <summary>A field a <c>--json</c> names is <c>{name, type, release}</c>.</summary>
    private static (string?, string?, string?) Field(JsonElement result)
    {
        var field = result.GetProperty("field");
        return (field.GetProperty("name").GetString(), field.GetProperty("type").GetString(), field.GetProperty("release").GetString());
    }

    [Fact]
    public void Project_export_json_names_the_file_and_holds_no_value()
    {
        var file = Path.Combine(_cli.Directory, "ci.env");
        _cli.Prompt.Enqueue(_master);

        var done = Run(ExitCode.Success, "project", "export", "ci", file, "--reveal", "--yes");

        Assert.Equal("project export", done.GetProperty("action").GetString());
        Assert.Equal(file, done.GetProperty("file").GetString());
        Assert.True(done.GetProperty("values").GetBoolean());
        Assert.Equal(1, done.GetProperty("variables").GetInt32());
        Assert.DoesNotContain("deploy-secret", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("DEPLOY_KEY=", File.ReadAllText(file), StringComparison.Ordinal);
    }

    [Fact]
    public void Project_export_json_to_stdout_carries_the_text_in_the_object()
    {
        _cli.Prompt.Enqueue(_master);

        var done = Run(ExitCode.Success, "project", "export", "ci", "--reveal", "--stdout");

        Assert.Contains("DEPLOY_KEY=", done.GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.False(done.TryGetProperty("file", out _));
    }
}
