using Keypaste.Core.Launch;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a command an agent starts finds in its environment: the parent's, the project's over it, and never a name it was left without.</summary>
[Trait("Level", "Unit")]
public sealed class EnvironmentMergeTests
{
    [Fact]
    public void A_name_left_out_is_absent_whichever_side_holds_it()
    {
        var merged = EnvironmentMerge.Build(
            new Dictionary<string, string> { ["SIGNING_KEY"] = "parent", ["HOME"] = "/home/me" },
            [new EnvVariable("DEPLOY_KEY", "project"), new EnvVariable("REGION", "eu")],
            ["SIGNING_KEY", "DEPLOY_KEY", "NOBODY_HAS_IT"]);

        Assert.Equal(["HOME", "REGION"], merged.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Another_case_of_a_name_left_out_is_the_same_variable_only_on_Windows()
    {
        var merged = EnvironmentMerge.Build(new Dictionary<string, string> { ["signing_key"] = "parent" }, [], ["SIGNING_KEY"]);

        Assert.Equal(OperatingSystem.IsWindows(), merged.Count == 0);
    }

    [Fact]
    public void The_projects_value_replaces_the_parents_even_when_empty_and_the_rest_is_inherited()
    {
        var merged = EnvironmentMerge.Build(
            new Dictionary<string, string> { ["TOKEN"] = "parent", ["REGION"] = "parent", ["HOME"] = "/home/me" },
            [new EnvVariable("TOKEN", string.Empty), new EnvVariable("REGION", "eu")],
            ["SIGNING_KEY"]);

        Assert.Equal((string.Empty, "eu", "/home/me"), (merged["TOKEN"], merged["REGION"], merged["HOME"]));
    }
}
