using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Which group is a project's own: <c>env/&lt;project&gt;</c>, read back as the project's name, and nothing else; and which field names are never variables.</summary>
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

    /// <summary>The item's title names a lower-case variable, wherever the item sits; capitals are variables on any item (founder, 2026-12-14: "Title names it (Rec.)").</summary>
    [Theory]
    [InlineData("api_url", "api_url", true)]
    [InlineData("api_url", "api_url (2)", true)]
    [InlineData("api_url", ".env", false)]
    [InlineData("api_url", "api_url (x)", false)]
    [InlineData("API_URL", "Stripe", true)]
    [InlineData("password", "password", false)]
    public void A_lower_case_name_is_a_variable_on_the_item_titled_with_it(string name, string title, bool variable) =>
        Assert.Equal(variable, EnvConvention.IsVariableField(name, title));

    [Theory]
    [InlineData("URL_1", false)]
    [InlineData("URL_12", false)]
    [InlineData("KP2A_URL_1", false)]
    [InlineData("URL_ADMIN", true)]
    [InlineData("DATABASE_URL_1", true)]
    [InlineData("URL", true)]
    public void A_field_another_app_reads_as_a_website_is_no_variable(string name, bool variable) =>
        Assert.Equal(variable, EnvConvention.IsEnvNamedField(name));

    [Theory]
    [InlineData("url_1")]
    [InlineData("URL_1")]
    [InlineData("kp2a_url_1")]
    public void A_field_another_app_reads_as_a_website_is_no_variable_on_a_projects_own_item_in_any_case(string name) =>
        Assert.False(EnvConvention.IsAnyVariableName(name));

    [Theory]
    [InlineData("URL_1", true)]
    [InlineData("url_3", true)]
    [InlineData("AndroidApp", true)]
    [InlineData("AndroidApp_1", true)]
    [InlineData("AndroidApp Signature_2", true)]
    [InlineData("URL_", false)]
    [InlineData("URL_1a", false)]
    [InlineData("AndroidAppX", false)]
    [InlineData("AndroidApp_", false)]
    [InlineData("MY_URL_1", false)]
    public void KeePassDXs_website_and_app_fields_are_its_own(string name, bool keePassDx) =>
        Assert.Equal(keePassDx, FieldNameRules.IsKeePassDxField(name));
}
