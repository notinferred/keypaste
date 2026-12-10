using Keypaste.Core.Approval;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a person reads before a run gets a set: the command as it will start, whole, and nothing drawn that was not sent.</summary>
[Trait("Level", "Unit")]
public sealed class EnvReleasePromptTests
{
    private static readonly EnvPreview _preview = new("dev", ["A", "B"]);

    [Fact]
    public void Arguments_with_spaces_or_quotes_are_quoted_and_an_ordinary_command_is_not_marked_altered()
    {
        var prompt = EnvReleasePrompt.For(_preview, ["C:\\Tools\\run.exe", "a b", "say \"hi\"", string.Empty, "--x=|>"], "C:\\work");

        Assert.Equal("C:\\Tools\\run.exe \"a b\" \"say \\\"hi\\\"\" \"\" --x=|>", prompt.Command);
        Assert.False(prompt.CommandWasAltered);
        Assert.Equal("C:\\work", prompt.Directory);
        Assert.False(prompt.DirectoryWasAltered);
    }

    [Fact]
    public void A_control_or_bidi_character_is_scrubbed_and_said_to_be()
    {
        var prompt = EnvReleasePrompt.For(_preview, ["echo", "safe\u202Eexe.txt", "line\nbreak"], "/tmp/\u200Bwork");

        Assert.DoesNotContain('\u202E', prompt.Command);
        Assert.DoesNotContain('\n', prompt.Command);
        Assert.True(prompt.CommandWasAltered);
        Assert.True(prompt.DirectoryWasAltered);
    }

    [Theory]
    [InlineData("", "echo", "/d")]
    [InlineData("a/b", "echo", "/d")]
    [InlineData("dev", "", "/d")]
    [InlineData("dev", "echo", "")]
    public void A_request_that_cannot_be_shown_has_a_problem(string project, string program, string directory)
    {
        Assert.NotNull(EnvRequestRules.Problem(project, program.Length == 0 ? [] : [program], directory));
    }

    [Fact]
    public void A_command_one_character_over_the_limit_has_a_problem_and_one_at_it_does_not()
    {
        var atLimit = new string('a', EnvRequestRules.MaximumCommandLength - 5);

        Assert.Null(EnvRequestRules.Problem("dev", ["echo", atLimit], "/d"));
        Assert.NotNull(EnvRequestRules.Problem("dev", ["echo", atLimit + "a"], "/d"));
    }

    /// <summary>
    /// Each key names the item its value lives in, and a key with none, a literal or a preview read without a vault, names nothing
    /// rather than an <c>env/&lt;project&gt;/&lt;stage&gt;</c> group no vault holds (F.156b).
    /// </summary>
    [Fact]
    public void A_key_names_its_item_or_nothing()
    {
        var item = new EntryName("services", "billing");
        var preview = new EnvPreview("acme-api", ["A", "B"]) { Profile = "staging", Sources = [new EnvSource("A", item, "A")] };

        var env = EnvReleasePrompt.For(preview, ["make"], "/d");
        var shell = ShellLoadPrompt.For(preview, "/d", "zsh", null);

        Assert.Equal([EntryName.Shown(item), string.Empty], env.Entries);
        Assert.Equal([EntryName.Shown(item), string.Empty], shell.Entries);
    }

    /// <summary>A key whose reference's ID released a variable under another name shows that variable, since its value is what leaves.</summary>
    [Fact]
    public void A_key_released_from_another_variable_shows_that_variable_and_the_name_the_file_says()
    {
        var item = new EntryName("services", "billing");
        var preview = new EnvPreview("acme-api", ["DATABASE_URL", "TOKEN"])
        {
            Sources = [new EnvSource("DATABASE_URL", item, "STRIPE_KEY"), new EnvSource("TOKEN", item, "TOKEN")],
        };

        Assert.Equal(["STRIPE_KEY (file says DATABASE_URL)", "TOKEN"], EnvReleasePrompt.For(preview, ["make"], "/d").Keys);
    }

    /// <summary>The requester line names the run, or the token that asks for it, and outside a connection no app.</summary>
    [Fact]
    public void The_requester_is_the_run_or_its_token_and_names_no_app_outside_a_connection()
    {
        var prompt = EnvReleasePrompt.For(_preview, ["make"], "/d");

        Assert.Equal(new RequesterIdentity(EnvReleasePrompt.RunnerName, null), prompt.Identity);
        Assert.Equal("token 'ci' (kp_ab)", (prompt with { Requester = "token 'ci' (kp_ab)" }).Identity.Agent);
    }
}
