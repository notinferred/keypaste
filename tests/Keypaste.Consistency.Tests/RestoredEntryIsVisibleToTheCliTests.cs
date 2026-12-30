using Keypaste.Cli;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Model;
using Xunit;

namespace Keypaste.Consistency.Tests;

/// <summary>
/// An entry deleted in the desktop app and restored from its Trash screen is a credential the
/// shipped CLI hands back and injects again.
/// </summary>
/// <remarks>
/// <para>
/// The claim here is not that <c>RestoreRecycled</c> works — <c>VaultRecycleBinTests</c> establishes
/// that — but that a person can delete something by mistake in the app and get it back, and that
/// what they get back is the credential every other keypaste surface then uses. Only a test holding
/// both front ends can ask that: the deletion and the restore are GUI actions, and
/// <c>keypaste get --reveal</c> and <c>keypaste project export</c> are the readers.
/// </para>
/// <para>
/// <b>The mutations that must make this file fail:</b> a restore that never saves; one that
/// re-creates the entry instead of moving the recycled one back, which loses its history and its
/// UUID; a trash view that lists rows the CLI can still see, which would mean the deletion never
/// hid anything; and a restore addressed by title, which would put back whichever of two
/// same-named rows came first.
/// </para>
/// </remarks>
[Trait("Level", "Integration")]
public sealed class RestoredEntryIsVisibleToTheCliTests
{
    private const string _password = "v1-current/9c41ba";

    [Fact]
    public async Task An_entry_deleted_in_the_gui_is_gone_from_the_cli_and_comes_back_from_the_trash()
    {
        using var fixture = new VaultFixture(("github", _password));
        using var screen = Entries(fixture);

        await DeleteAsync(screen, "github");

        // The deletion is real from the CLI's side, which is what makes the recovery below worth
        // anything: a trash that listed a live entry would pass every assertion after this one.
        Assert.NotEqual(ExitCode.Success, fixture.Run("get", "github", "--reveal"));

        using var trash = Trash(fixture);
        var row = Assert.Single(trash.Model.Rows);
        Assert.Equal("github", row.DisplayTitle, StringComparer.Ordinal);

        trash.Model.Selected = row;
        await trash.Model.RestoreCommand.ExecuteAsync(null);

        Assert.Null(trash.Model.Error);
        Assert.Equal(ExitCode.Success, fixture.Run("get", "github", "--reveal"));
        Assert.Equal(_password, fixture.Cli.Out.Trim());
    }

    /// <summary>
    /// The restore moves the recycled entry back rather than making a new one, so its history and
    /// its identity survive the round trip.
    /// </summary>
    /// <remarks>
    /// The UUID is read through <c>Vault.EntryUuid</c> because no CLI verb prints one, with a
    /// second entry to compare against so a regressed constant cannot satisfy it.
    /// </remarks>
    [Fact]
    public async Task A_restored_entry_keeps_its_history_and_its_identity()
    {
        using var fixture = new VaultFixture(("seed", "seed-password"));

        Assert.Equal(ExitCode.Success, fixture.RunAnswering(["v1-first"], "set", "env/billing/ROTATED"));
        Assert.Equal(ExitCode.Success, fixture.RunAnswering(["v2-current"], "set", "env/billing/ROTATED"));

        using var screen = Entries(fixture);

        var before = UuidOf(fixture, "ROTATED");
        Assert.Single(HistoryOf(fixture, "ROTATED"));

        await DeleteAsync(screen, "ROTATED");

        using var trash = Trash(fixture);
        trash.Model.Selected = Assert.Single(trash.Model.Rows);
        await trash.Model.RestoreCommand.ExecuteAsync(null);

        Assert.Equal(before, UuidOf(fixture, "ROTATED"));

        // The anti-vacuity half: a UUID that had regressed to a constant would pass the line above
        // for every entry in every vault.
        Assert.NotEqual(before, UuidOf(fixture, "seed"));

        Assert.Equal(
            "v1-first",
            Assert.Single(HistoryOf(fixture, "ROTATED")).Fields.Password,
            StringComparer.Ordinal);

        Assert.Equal(ExitCode.Success, fixture.Run("get", "env/billing/ROTATED", "--reveal"));
        Assert.Equal("v2-current", fixture.Cli.Out.Trim());
    }

    /// <summary>
    /// An entry tagged into a project, deleted in the app and restored from the trash, is injected
    /// again by <c>keypaste project export</c>, in the project its tag names.
    /// </summary>
    [Fact]
    public async Task A_tagged_entry_restored_from_the_trash_is_exported_by_the_cli()
    {
        using var fixture = new VaultFixture(("seed", "seed-password"), ("services/Stripe", "stripe-login"));

        Assert.Equal(ExitCode.Success, fixture.RunAnswering(["sk-live"], "set", "services/Stripe", "--field", "STRIPE_KEY"));
        Assert.Equal(ExitCode.Success, fixture.Run("project", "tag", "billing", "services/Stripe", "--yes"));

        using (var screen = Entries(fixture))
        {
            await DeleteAsync(screen, "Stripe");
        }

        Assert.Equal(ExitCode.NotFound, fixture.Run("project", "export", "billing", "--reveal", "--stdout"));

        using var trash = Trash(fixture);
        trash.Model.Selected = Assert.Single(trash.Model.Rows);
        await trash.Model.RestoreCommand.ExecuteAsync(null);

        Assert.Null(trash.Model.Error);
        Assert.Equal(ExitCode.Success, fixture.Run("project", "export", "billing", "--reveal", "--stdout"));
        Assert.Equal("sk-live", fixture.Cli.Exported()["STRIPE_KEY"], StringComparer.Ordinal);
    }

    /// <summary>
    /// The undo beside the deletion reaches the same recovery, by the identity core handed back
    /// with the deletion rather than by the name on the row.
    /// </summary>
    [Fact]
    public async Task The_undo_on_the_entry_screen_restores_what_the_cli_then_reads()
    {
        using var fixture = new VaultFixture(("github", _password));
        using var screen = Entries(fixture);

        await DeleteAsync(screen, "github");
        Assert.True(screen.Model.CanUndo);

        await screen.Model.UndoCommand.ExecuteAsync(null);

        Assert.Null(screen.Model.Error);
        Assert.Equal(ExitCode.Success, fixture.Run("get", "github", "--reveal"));
        Assert.Equal(_password, fixture.Cli.Out.Trim());
    }

    private static async Task DeleteAsync(Screen screen, string title)
    {
        screen.Model.Selected = screen.Model.Rows.Single(row => row.Title == title);
        await screen.Model.DeleteCommand.ExecuteAsync(null);

        Assert.Null(screen.Model.Error);
    }

    /// <summary>One entry's history, read from the file rather than from the open session.</summary>
    private static IReadOnlyList<EntryRevision> HistoryOf(VaultFixture fixture, string title)
    {
        using var vault = ClaimedVault.Open(fixture.VaultPath, VaultFixture.Master);
        var found = vault.ReadEntries().Single(entry => entry.Title == title);

        return vault.ReadHistory(EntryName.Of(found))!;
    }

    private static string? UuidOf(VaultFixture fixture, string title)
    {
        using var vault = ClaimedVault.Open(fixture.VaultPath, VaultFixture.Master);
        var found = vault.ReadEntries().Single(entry => entry.Title == title);

        return vault.EntryUuid(EntryName.Of(found));
    }

    private static Screen Entries(VaultFixture fixture)
    {
        Assert.Equal(UnlockOutcome.Opened, fixture.Unlock());

        return Screen.For(fixture);
    }

    private static TrashScreen Trash(VaultFixture fixture) => new(fixture);

    /// <summary>The Entries screen, over a clipboard nothing here reads.</summary>
    private sealed class Screen : IDisposable
    {
        private readonly ClipboardCountdown _countdown;

        private Screen(ClipboardCountdown countdown, EntriesViewModel model)
        {
            _countdown = countdown;
            Model = model;
        }

        internal EntriesViewModel Model { get; }

        internal static Screen For(VaultFixture fixture)
        {
            var countdown = new ClipboardCountdown(new FakeClipboard(), TimeProvider.System);

            try
            {
                return new Screen(countdown, new EntriesViewModel(fixture.Session, countdown));
            }
            catch
            {
                countdown.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            Model.Dispose();
            _countdown.Dispose();
        }
    }

    /// <summary>The Trash screen, over a clipboard nothing here reads.</summary>
    private sealed class TrashScreen : IDisposable
    {
        private readonly ClipboardCountdown _countdown = new(new FakeClipboard(), TimeProvider.System);

        internal TrashScreen(VaultFixture fixture) => Model = new(fixture.Session, _countdown);

        internal TrashViewModel Model { get; }

        public void Dispose()
        {
            Model.Dispose();
            _countdown.Dispose();
        }
    }
}
