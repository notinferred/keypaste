using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>Values another copy of the vault has for a project's keys: the one in use stays until the person chooses, and a choice waits for Save.</summary>
[Trait("Level", "Integration")]
public sealed class OtherValuesTests
{
    private const string _older = "made-up-session-laptop";
    private const string _inUse = "made-up-session-dev";

    [Fact]
    public void A_key_with_another_value_says_so_and_keeps_its_own()
    {
        using var on = Open(("SESSION_SECRET", _older, Day(12)));
        var cell = on.Cell("SESSION_SECRET", "dev");
        var row = Assert.Single(on.Table.OtherRows);

        Assert.Equal((true, 1, false), (on.Table.HasOthers, on.Table.OtherCount, on.Table.HasChanges));
        Assert.Equal(Strings.OtherValue, cell.OtherSaid);
        Assert.Contains(Strings.OtherValue, cell.Label, StringComparison.Ordinal);
        Assert.Null(on.Cell("SESSION_SECRET", "prod").OtherSaid);
        Assert.Equal(_inUse, cell.Read());
        Assert.Equal("SESSION_SECRET in dev", row.Subject);
        Assert.StartsWith("Set ", row.InUse.When, StringComparison.Ordinal);
        Assert.StartsWith("Set ", row.Others[0].When, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_eye_shows_one_value_and_both_can_show_at_once()
    {
        using var on = Open(("SESSION_SECRET", _older, Day(12)));
        var row = Assert.Single(on.Table.OtherRows);
        Assert.All(row.Sides, side => Assert.True(side.Value.IsMasked && side.HasEye));

        row.Others[0].ToggleRevealCommand.Execute(null);
        Assert.Equal((true, _older), (row.InUse.Value.IsMasked, row.Others[0].Value.Text));

        row.InUse.ToggleRevealCommand.Execute(null);
        Assert.Equal((_inUse, _older), (row.InUse.Value.Text, row.Others[0].Value.Text));

        on.Table.HideOthers();
        Assert.All(row.Sides, side => Assert.True(side.Value.IsMasked));
    }

    [Fact]
    public void Another_copys_value_starts_hidden_for_a_key_marked_not_secret()
    {
        using var on = Open(("EMAIL_FROM", "hello@acme.dev", Day(12)));
        var row = Assert.Single(on.Table.OtherRows);

        Assert.Equal(("shop@acme.dev", false), (row.InUse.Value.Text, row.InUse.HasEye));
        Assert.True(row.Others[0].Value.IsMasked);
        row.Others[0].ChooseCommand.Execute(null);
        Assert.True(on.Cell("EMAIL_FROM", "dev").IsHidden);
        Assert.Null(on.Cell("EMAIL_FROM", "dev").Plain);
    }

    [Fact]
    public async Task Use_waits_for_Save_and_the_value_before_goes_to_the_keys_history()
    {
        using var on = Open(("SESSION_SECRET", _older, Day(12)));
        on.Table.OtherRows[0].Others[0].ChooseCommand.Execute(null);

        Assert.Equal((1, 0), (on.Table.ChangeCount, on.Table.OtherCount));
        Assert.Equal((Strings.OtherCopy, _older), (on.Cell("SESSION_SECRET", "dev").OtherSaid, on.Cell("SESSION_SECRET", "dev").Read()));
        Assert.Equal(_inUse, on.Saved("SESSION_SECRET", "dev"));

        Assert.True(await on.Table.SaveAllAsync());

        Assert.Equal(_older, on.Saved("SESSION_SECRET", "dev"));
        Assert.Equal((false, false), (on.Table.HasOthers, on.Table.HasChanges));
        Assert.Contains(on.Table.EarlierOf(on.Cell("SESSION_SECRET", "dev")), earlier => earlier.Value == _inUse);
        Assert.Equal("Saved 1 change", on.Said[^1].Words);

        await on.UndoAsync(() => on.Cell("SESSION_SECRET", "dev").Read() == _inUse);
        Assert.Equal(_inUse, on.Saved("SESSION_SECRET", "dev"));
        Assert.False(on.Table.HasOthers);
    }

    [Fact]
    public async Task A_saved_Keep_is_final_and_offers_no_undo()
    {
        using var on = Open(("SESSION_SECRET", _older, Day(12)));
        on.Table.OtherRows[0].InUse.ChooseCommand.Execute(null);
        Assert.Equal((1, Strings.Kept), (on.Table.ChangeCount, on.Cell("SESSION_SECRET", "dev").OtherSaid));

        Assert.True(await on.Table.SaveAllAsync());

        Assert.Null(on.Said[^1].Action);
        Assert.Equal((_inUse, false), (on.Saved("SESSION_SECRET", "dev"), on.Table.HasOthers));
        Assert.Empty(on.Session.Read(OtherValues.Read, []));
    }

    [Fact]
    public async Task Taking_a_removal_removes_the_key_there()
    {
        using var on = Open(("SESSION_SECRET", null, Day(12)));
        var other = Assert.Single(Assert.Single(on.Table.OtherRows).Others);
        Assert.Equal((Strings.Remove, string.Empty, false), (other.Act, other.When, other.HasEye));
        Assert.StartsWith("Removed ", other.Value.Text, StringComparison.Ordinal);
        Assert.Equal(Strings.AnotherCopyRemovedTheKey, on.Table.OtherRows[0].Explanation);

        other.ChooseCommand.Execute(null);
        Assert.False(on.Cell("SESSION_SECRET", "dev").HasValue);
        Assert.True(await on.Table.SaveAllAsync());

        Assert.Null(on.Saved("SESSION_SECRET", "dev"));
        Assert.Equal("made-up-session-shared", on.Saved("SESSION_SECRET", "prod"));
        Assert.False(on.Table.HasOthers);

        await on.UndoAsync(() => on.Cell("SESSION_SECRET", "dev").HasValue);
        Assert.Equal(_inUse, on.Saved("SESSION_SECRET", "dev"));
    }

    [Fact]
    public async Task A_key_that_is_not_here_is_only_in_the_list_and_Use_adds_it()
    {
        using var on = Open(("ALGOLIA_API_KEY", "made-up-algolia", Day(12)), ("SESSION_SECRET", _older, Day(12)));
        Assert.Null(on.Table.Find("ALGOLIA_API_KEY"));
        var row = on.Table.OtherRows[0];
        Assert.Equal(("ALGOLIA_API_KEY", Strings.NotHere, false), (row.ShownName, row.InUse.Value.Text, row.InUse.HasEye));

        row.Others[0].ChooseCommand.Execute(null);
        Assert.True(await on.Table.SaveAllAsync());

        Assert.Equal("made-up-algolia", on.Saved("ALGOLIA_API_KEY", "dev"));
        await on.UndoAsync(() => on.Table.Find("ALGOLIA_API_KEY") is null);
        Assert.Null(on.Saved("ALGOLIA_API_KEY", "dev"));
    }

    [Fact]
    public void Discard_and_undo_of_one_change_open_the_question_again()
    {
        using var on = Open(("SESSION_SECRET", _older, Day(12)), ("SENTRY_AUTH_TOKEN", "made-up-other", Day(12)));
        on.Table.UseAll();
        Assert.Equal((2, 0), (on.Table.ChangeCount, on.Table.OtherCount));

        on.Table.ShowsChanges = true;
        Assert.All(on.Table.Changes, change => Assert.All(change.Lines, line => Assert.True(line.Before.IsMasked && line.After.IsMasked)));
        on.Table.Changes.Single(change => change.Name == "SESSION_SECRET").Undo.Execute(null);
        Assert.Equal((1, 1), (on.Table.ChangeCount, on.Table.OtherCount));

        on.Table.Discard();
        Assert.Equal((0, 2), (on.Table.ChangeCount, on.Table.OtherCount));
        Assert.Equal(_inUse, on.Cell("SESSION_SECRET", "dev").Read());

        on.Said[^1].Action!.Run();
        Assert.Equal((1, 1), (on.Table.ChangeCount, on.Table.OtherCount));
        Assert.Equal("made-up-other", on.Cell("SENTRY_AUTH_TOKEN", "dev").Read());
    }

    [Fact]
    public async Task Keep_all_and_Use_all_choose_every_listed_key_but_leave_one_with_two_other_values_to_the_person()
    {
        using var on = Open(
            ("SESSION_SECRET", _older, Day(12)), ("SENTRY_AUTH_TOKEN", "made-up-first", Day(12)), ("SENTRY_AUTH_TOKEN", "made-up-second", Day(14)), ("NODE_ENV", null, Day(12)));
        on.Table.Choose(TableFilter.OtherValue);
        Assert.Equal(["NODE_ENV", "SENTRY_AUTH_TOKEN", "SESSION_SECRET"], on.Table.OtherRows.Select(row => row.ShownName));

        on.Table.UseAll();
        Assert.Equal((2, 1), (on.Table.ChangeCount, on.Table.OtherCount));
        var two = on.Table.OtherRows[1];
        Assert.True(two.IsOpen);

        on.Table.KeepAll();
        Assert.Equal((3, 0), (on.Table.ChangeCount, on.Table.OtherCount));
        Assert.All(on.Table.OtherRows, row => Assert.True(row.InUse.IsChosen));

        two.Others[1].ChooseCommand.Execute(null);
        Assert.True(await on.Table.SaveAllAsync());
        Assert.Equal("made-up-second", on.Saved("SENTRY_AUTH_TOKEN", "dev"));
        Assert.Equal((_inUse, "development"), (on.Saved("SESSION_SECRET", "dev"), on.Saved("NODE_ENV", "dev")));
        Assert.Equal((false, true), (on.Table.HasOthers, on.Table.ShowsAll));
    }

    [Fact]
    public async Task Another_change_saved_leaves_the_question_open_and_a_typed_value_replaces_a_choice()
    {
        using var on = Open(("SESSION_SECRET", _older, Day(12)));
        on.Table.OtherRows[0].Others[0].ChooseCommand.Execute(null);
        on.Table.Type("SESSION_SECRET", "dev", "made-up-typed");

        Assert.Equal((1, 1), (on.Table.ChangeCount, on.Table.OtherCount));
        Assert.True(await on.Table.SaveAllAsync());

        Assert.Equal("made-up-typed", on.Saved("SESSION_SECRET", "dev"));
        Assert.Equal(1, on.Table.OtherCount);

        on.Table.OtherRows[0].Others[0].ChooseCommand.Execute(null);
        Assert.Equal(_older, on.Cell("SESSION_SECRET", "dev").Read());
    }

    [Fact]
    public void A_choice_stays_as_the_table_is_read_again_and_goes_with_a_removed_key()
    {
        using var on = Open(("SESSION_SECRET", _older, Day(12)));
        on.Table.OtherRows[0].Others[0].ChooseCommand.Execute(null);
        on.Table.Reload();
        Assert.Equal((1, Strings.OtherCopy), (on.Table.ChangeCount, on.Cell("SESSION_SECRET", "dev").OtherSaid));

        on.Table.RemoveKey(on.Table.Find("SESSION_SECRET"));
        Assert.Equal((1, null), (on.Table.ChangeCount, on.Cell("SESSION_SECRET", "dev").OtherSaid));
    }

    [Fact]
    public async Task A_choice_another_program_answered_since_is_not_written_and_says_so()
    {
        using var on = Open(("SESSION_SECRET", _older, Day(12)));
        on.Table.OtherRows[0].Others[0].ChooseCommand.Execute(null);
        Assert.Equal(WriteOutcome.Saved, on.Session.Write(vault => OtherValues.Choose(vault, [(Assert.Single(OtherValues.Read(vault)), null)]), chosen => chosen).Outcome);

        Assert.False(await on.Table.SaveAllAsync());

        Assert.Equal((Strings.OtherValuesChanged, _inUse), (on.Problem, on.Saved("SESSION_SECRET", "dev")));
        Assert.Equal((false, false), (on.Table.HasChanges, on.Table.HasOthers));
    }

    [Fact]
    public async Task A_deleted_project_lists_what_waits_and_Keep_leaves_it_deleted()
    {
        using var on = new TableFixture(written: path =>
        {
            OlderCopy.Reaches(path, TempVault.Password, ProjectTableSample.Shopfront, "dev", ("SESSION_SECRET", _older, Day(12)));
            using var vault = ClaimedVault.Open(path, TempVault.Password);
            Assert.True(ProjectDeletion.Preview(vault, ProjectTableSample.Shopfront).TryApply(vault, out var problem), problem);
            vault.Save();
        });
        Assert.True(on.Table is { ShowsTable: true, ShowsOtherRows: true, HasKeys: false });

        on.Table.KeepAll();
        Assert.True(await on.Table.SaveAllAsync());

        Assert.False(on.Table.HasOthers);
        Assert.Null(on.Session.Read(vault => ProjectCatalog.Read(vault).Find(ProjectTableSample.Shopfront), null));
    }

    private static DateTime Day(int day) => new(2026, 3, day, 9, 30, 0, DateTimeKind.Utc);

    private static TableFixture Open(params (string Key, string? Value, DateTime At)[] changes) =>
        new(written: path => OlderCopy.Reaches(path, TempVault.Password, ProjectTableSample.Shopfront, "dev", changes));
}
