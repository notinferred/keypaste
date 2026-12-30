using Keypaste.Core;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>Values copied from one environment to another: an unsaved change each, a login's as its link, and never a kind that would show what it hides.</summary>
[Trait("Level", "Integration")]
public sealed class CopyValuesTests : IDisposable
{
    private const string _setupKey = "JBSWY3DPEHPK3PXP";

    private readonly TableFixture _on = new();

    private ProjectTableViewModel Table => _on.Table;

    public void Dispose() => _on.Dispose();

    [Fact]
    public async Task One_value_is_copied_unsaved_as_its_own_or_as_the_login_it_comes_from()
    {
        var missing = _on.Cell("STRIPE_SECRET_KEY", "prod");
        Assert.Equal(["dev", "staging"], ProjectTableViewModel.SourcesOf(missing).Select(source => source.Environment));
        Table.CopyFrom(missing, _on.Cell("STRIPE_SECRET_KEY", "dev"));
        Table.CopyFrom(_on.Cell("STRIPE_WEBHOOK_SECRET", "staging"), _on.Cell("STRIPE_WEBHOOK_SECRET", "prod"));

        Assert.Equal((2, "1 in staging, 1 in prod"), (Table.ChangeCount, Table.ChangesWhere));
        Assert.Null(_on.Saved("STRIPE_SECRET_KEY", "prod"));
        Assert.True(await Table.SaveAllAsync());
        Assert.Equal("Stripe", _on.Cell("STRIPE_SECRET_KEY", "prod").LoginName);
        Assert.Equal(("made-up-stripe-webhook-prod", null), (_on.Saved("STRIPE_WEBHOOK_SECRET", "staging"), _on.Cell("STRIPE_WEBHOOK_SECRET", "staging").LoginName));
    }

    /// <summary>A copied one-time code still gives its current code and a private key nothing, before Save and after, whether the key had a value there or not.</summary>
    [Theory]
    [InlineData(FieldType.OneTimeCode, false)]
    [InlineData(FieldType.OneTimeCode, true)]
    [InlineData(FieldType.PrivateKey, false)]
    [InlineData(FieldType.PrivateKey, true)]
    public async Task A_copy_is_of_the_kind_its_value_is(FieldType type, bool replaces)
    {
        Assert.Equal(WriteOutcome.Saved, _on.Session.Write(
            vault =>
            {
                Assert.Null(new EnvStore(vault).Set(ProjectTableSample.Shopfront, "dev", "SPECIAL", _setupKey, type: type).Refusal);

                if (replaces)
                {
                    ProjectTableSample.Apply(vault, ProjectTableSample.Shopfront, [.. ProjectTableSample.Key(["staging"], "SPECIAL", "made-up-plain")]);
                }

                return true;
            },
            changed => changed).Outcome);
        Table.Reload();
        var source = _on.Cell("SPECIAL", "dev");
        Assert.Equal(type, source.Type);

        Table.CopyFrom(_on.Cell("SPECIAL", "staging"), source);
        Holds();
        Assert.True(await Table.SaveAllAsync());
        Holds();
        Assert.Equal(_setupKey, _on.Saved("SPECIAL", "staging"));

        void Holds()
        {
            var copy = _on.Cell("SPECIAL", "staging");
            Assert.Equal((type, source.Gives), (copy.Type, copy.Gives));
            Assert.NotEqual(_setupKey, copy.Reveal());
        }
    }

    [Fact]
    public void Several_are_chosen_by_name_with_those_missing_ticked_and_prod_warned_about()
    {
        var closed = false;
        var copying = new CopyValuesViewModel(Table, "staging", () => closed = true);
        Assert.Equal(("dev", null), (copying.From, copying.Warning));

        copying.Choices.Single(choice => choice.Name == "prod").Choose.Execute(null);
        Assert.StartsWith("staging will use prod’s real secrets.", copying.Warning, StringComparison.Ordinal);
        Assert.Equal(("STRIPE_WEBHOOK_SECRET", true, "Missing in staging"), (copying.Rows[0].Name, copying.Rows[0].IsTicked, copying.Rows[0].Note));
        Assert.All(copying.Rows.Skip(1), row => Assert.False(row.IsTicked));
        Assert.Contains(copying.Rows, row => row is { Name: "RESEND_API_KEY", Note: "Replaces staging’s link to Resend" });
        Assert.DoesNotContain(copying.Rows, row => row.Name == "SESSION_SECRET");
        Assert.NotNull(copying.Same);
        Assert.Equal("Copy 1 value", copying.Action);

        copying.Rows.Single(row => row.Name == "SENTRY_AUTH_TOKEN").IsTicked = true;
        copying.ConfirmCommand.Execute(null);
        Assert.True(closed);
        Assert.Equal((2, "in staging"), (Table.ChangeCount, Table.ChangesWhere));
        Assert.Equal("made-up-sentry-prod", _on.Cell("SENTRY_AUTH_TOKEN", "staging").Read());

        Assert.Equal("prod will use the same secrets as staging.", new CopyValuesViewModel(Table, "prod", () => { }).Choices.Count == 2 ? Table.CopyWarning("staging", "prod") : null);
    }

    [Fact]
    public async Task A_new_environment_is_filled_from_another_in_one_go()
    {
        Assert.Null(await Table.CreateAsync("qa"));
        Assert.NotNull(Table.NoValuesYet);
        _on.Project.BeginCopyValuesCommand.Execute(null);
        var copying = _on.Project.CopyingValues!;
        Assert.All(copying.Rows, row => Assert.True(row.IsTicked));
        copying.ConfirmCommand.Execute(null);

        Assert.False(_on.Project.IsCopyingValues);
        Assert.Null(Table.NoValuesYet);
        Assert.Equal(Table.MissingIn("dev"), Table.MissingIn("qa"));
        Assert.True(await Table.SaveAllAsync());
        Assert.Equal("made-up-session-dev", _on.Saved("SESSION_SECRET", "qa"));
        Assert.Equal("Resend", _on.Cell("RESEND_API_KEY", "qa").LoginName);
    }
}
