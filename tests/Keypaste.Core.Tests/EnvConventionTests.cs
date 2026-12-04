using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Which group is a project's own: <c>env/&lt;project&gt;</c>, read back as the project's name, and nothing else.</summary>
[Trait("Level", "Unit")]
public sealed class EnvConventionTests
{
    [Theory]
    [InlineData("env/acme-api", "acme-api")]
    [InlineData("env/billing", "billing")]
    [InlineData("env", null)]
    [InlineData("env/acme-api/old", null)]
    [InlineData("Work/env/acme-api", null)]
    [InlineData("Env/acme-api", null)]
    [InlineData("", null)]
    public void A_projects_group_names_its_project(string groupPath, string? project) =>
        Assert.Equal(project, EnvConvention.ProjectOf(groupPath));

    [Fact]
    public void A_project_read_back_from_its_group_is_the_one_it_was_made_for() =>
        Assert.Equal("acme-api", EnvConvention.ProjectOf(EnvConvention.GroupPath("acme-api")));
}
