using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>Another copy of the vault changed keys of a project: its page names them, never a value, until that is dismissed on this computer.</summary>
[Trait("Level", "UI")]
public sealed class CopyNoticeTests
{
    private const string _older = "zq-made-up-laptop";
    private const string _newer = "zq-made-up-desktop";
    private const string _two = "Another copy of this vault changed 2 keys here: SENTRY_AUTH_TOKEN and SESSION_SECRET. Update keypaste on your other computers.";
    private const string _one = "Another copy of this vault changed 1 key here: SESSION_SECRET. Update keypaste on your other computers.";

    private static readonly DateTime _at = AppClock.Start.UtcDateTime.AddDays(-2);

    [Fact]
    public Task The_page_names_the_changed_keys_and_no_value_until_it_is_dismissed() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-notice-", ProjectTableSample.Fill, written: path =>
            OlderCopy.Reaches(path, RenderedShell.Master, ProjectTableSample.Shopfront, "dev", ("SESSION_SECRET", _older, _at), ("SENTRY_AUTH_TOKEN", _newer, _at)));
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        projects.OpenCommand.Execute(ProjectTableSample.Shopfront);
        shell.Settle();
        var notice = shell.Named<ToastBox>("CopyNotice");

        Assert.True(notice.IsEffectivelyVisible);
        Assert.Equal(_two, notice.Message);
        AutomationSurface.AssertNothingExposes(shell.Window, _older);
        AutomationSurface.AssertNothingExposes(shell.Window, _newer);

        notice.DismissCommand!.Execute(null);
        shell.Settle();
        Assert.False(notice.IsEffectivelyVisible);
    });

    [Fact]
    public void A_dismissed_change_stays_away_after_a_restart_with_its_record_kept_and_a_new_change_is_told()
    {
        using var file = new TempVault();

        using (var vault = ClaimedVault.Open(file.Path_, TempVault.Password))
        {
            ProjectTableSample.Fill(vault);
            vault.Save();
        }

        OlderCopy.Reaches(file.Path_, TempVault.Password, ProjectTableSample.Shopfront, "dev", ("SESSION_SECRET", _older, _at), ("SENTRY_AUTH_TOKEN", _older, _at));
        var records = Records(file);
        Assert.Equal(2, records.Count);

        Started(file, project =>
        {
            Assert.Equal(_two, project.CopyNotice);
            project.DismissCopyNoticeCommand.Execute(null);
            Assert.False(project.HasCopyNotice);
            project.Reload();
            Assert.False(project.HasCopyNotice);
        });
        Started(file, project => Assert.False(project.HasCopyNotice));

        Assert.Equal(records, Records(file));
        Assert.Equal(records.Select(record => record.Record).Order(StringComparer.Ordinal), File.ReadAllLines(KeypasteHome.DismissedEnvChangesPath(file.Home)).Order(StringComparer.Ordinal));

        OlderCopy.Reaches(file.Path_, TempVault.Password, ProjectTableSample.Shopfront, "dev", ("SESSION_SECRET", _newer, _at.AddDays(1)));
        Started(file, project => Assert.Equal(_one, project.CopyNotice));
    }

    [Fact]
    public void A_change_that_came_after_the_notice_was_shown_is_not_dismissed_with_it()
    {
        using var file = new TempVault();

        using (var vault = ClaimedVault.Open(file.Path_, TempVault.Password))
        {
            ProjectTableSample.Fill(vault);
            vault.Save();
        }

        OlderCopy.Reaches(file.Path_, TempVault.Password, ProjectTableSample.Shopfront, "dev", ("SENTRY_AUTH_TOKEN", _older, _at));
        Started(file, shown =>
        {
            OlderCopy.Reaches(file.Path_, TempVault.Password, ProjectTableSample.Shopfront, "staging", ("SESSION_SECRET", _newer, _at.AddDays(1)));
            shown.DismissCopyNoticeCommand.Execute(null);
        });

        Started(file, project => Assert.Equal(_one, project.CopyNotice));
    }

    /// <summary>What a start of the app shows on the project's page, with a session of its own on the same files.</summary>
    private static void Started(TempVault file, Action<EnvProjectViewModel> look)
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: file.Home);

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(file.Path_, master.Value));
        }

        using var countdown = new ClipboardCountdown(new FakeClipboard(), new ManualClock(AppClock.Start));
        using var project = new EnvProjectViewModel(session, countdown, ProjectTableSample.Shopfront, _ => { });
        look(project);
    }

    private static List<(string Record, string Key, string? Value)> Records(TempVault file)
    {
        using var vault = ClaimedVault.Open(file.Path_, TempVault.Password);
        return [.. vault.EnvDifferences().Select(change => (Assert.Single(change.Records), change.Key, change.EnvValue))];
    }
}
