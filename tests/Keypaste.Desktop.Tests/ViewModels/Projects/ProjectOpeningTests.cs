using KeePassLib.Security;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>A project's page keeps its table and its record's notice right when the vault changes or locks as it opens and while it is open.</summary>
[Trait("Level", "Integration")]
public sealed class ProjectOpeningTests : IDisposable
{
    private const string _key = "SENTRY_AUTH_TOKEN";

    private readonly TempVault _file = new();
    private readonly MadeUpProjectFiles _files = new();
    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _countdown = new(new FakeClipboard(), new ManualClock(AppClock.Start));

    public ProjectOpeningTests()
    {
        using (var vault = ClaimedVault.Open(_file.Path_, TempVault.Password))
        {
            ProjectTableSample.Fill(vault);
            vault.Save();
        }

        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _file.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_file.Path_, master.Value));
    }

    [Fact]
    public void A_page_opens_with_its_keys_and_the_key_its_record_cannot_match()
    {
        ChangeElsewhere();
        using var project = Open();
        AssertShowsTheChange(project);
    }

    [Fact]
    public void A_change_made_elsewhere_while_the_page_is_open_shows_in_its_table_and_its_notice()
    {
        using var project = Open();
        Assert.NotNull(project.Table.Find(_key));
        Assert.Null(project.RecordNotice);

        ChangeElsewhere();
        project.Reload();
        AssertShowsTheChange(project);

        ChangeElsewhere(back: true);
        project.Reload();
        Assert.NotNull(project.Table.Find(_key));
        Assert.Null(project.Table.Find("SENTRY_ONE"));
        Assert.Null(project.RecordNotice);
    }

    [Fact]
    public void A_change_that_lands_as_the_page_opens_shows_once_the_screen_reads_the_vault_again()
    {
        _files.Asked = () =>
        {
            _files.Asked = () => { };
            ChangeElsewhere();
        };
        using var project = Open();
        AssertNotice(project);

        project.Reload();
        AssertShowsTheChange(project);
    }

    [Fact]
    public void A_vault_that_locks_as_the_page_opens_leaves_no_notice_and_nothing_once_the_page_is_left()
    {
        ChangeElsewhere();
        _files.Asked = () => _session.Lock(VaultLockReason.Manual);
        var project = Open();

        Assert.True(project.IsLockedOut);
        Assert.Null(project.RecordNotice);
        Assert.Null(project.CopyNotice);

        project.Reload();
        Assert.Null(project.RecordNotice);
        project.Dispose();
        Assert.Empty(project.Table.Rows);
    }

    public void Dispose()
    {
        _session.Dispose();
        _countdown.Dispose();
        _file.Dispose();
    }

    private EnvProjectViewModel Open() => new(_session, _countdown, ProjectTableSample.Shopfront, _ => { }, connections: new ProjectConnections { Files = _files });

    private static void AssertShowsTheChange(EnvProjectViewModel project)
    {
        Assert.NotNull(project.Table.Find("SENTRY_ONE"));
        Assert.NotNull(project.Table.Find("SENTRY_TWO"));
        AssertNotice(project);
    }

    private static void AssertNotice(EnvProjectViewModel project)
    {
        Assert.Contains(_key, project.RecordNotice, StringComparison.Ordinal);
        Assert.EndsWith(Strings.ProjectRecordUnmatchedFix, project.RecordNotice, StringComparison.Ordinal);
    }

    /// <summary>Another app puts two fields where one item held the key, which leaves the record unable to say which it became, or puts the key back.</summary>
    private void ChangeElsewhere(bool back = false)
    {
        ForeignEdit.InFile(_file.Path_, TempVault.Password, database =>
        {
            foreach (var item in database.RootGroup.GetEntries(true).Where(item => item.Strings.Exists(back ? "SENTRY_ONE" : _key)).ToList())
            {
                foreach (var name in new[] { _key, "SENTRY_ONE", "SENTRY_TWO" })
                {
                    item.Strings.Remove(name);
                }

                foreach (var name in back ? [_key] : new[] { "SENTRY_ONE", "SENTRY_TWO" })
                {
                    item.Strings.Set(name, new ProtectedString(true, "made-up-sentry"));
                }
            }
        });
        Assert.Equal(ReloadOutcome.Reloaded, _session.Reload().Outcome);
    }
}
