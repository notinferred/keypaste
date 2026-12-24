using Avalonia.Controls;
using Avalonia.Headless;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.Views.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Settings;

/// <summary>
/// The person's own runs in the app: the card offers Always allow only where a run's app is known, and Settings lists each Yes by
/// project, stage, app and folder, removes one once confirmed, and turns them all off.
/// </summary>
[Trait("Level", "Integration")]
public sealed class OwnRunsTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly AppVaultSession _session;
    private readonly RunAllowance _dev;
    private readonly RunAllowance _prod;

    public OwnRunsTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            ProjectVariables.Set(vault, "acme-api", "DATABASE_URL", "dev-db");
            ProjectRecords.Ensure(vault, "acme-api");
            vault.Save();
        }

        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));

        using var read = _session.Read();
        var id = ProjectRecords.Find(read.Vault!, "acme-api")!.Id;
        var folder = Directory.CreateDirectory(Path.Combine(_fixture.Home, "code")).FullName;
        _dev = new RunAllowance(folder, id, "dev", "Terminal");
        _prod = _dev with { Stage = "prod" };
    }

    private FolderAllowances Allows => _session.FoldersFor(_session.Lifetime!)!;

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task Each_yes_is_listed_and_one_removed_leaves_the_others()
    {
        Assert.True(Allows.TryAllowRun(_dev, out var problem), problem);
        Assert.True(Allows.TryAllowRun(_prod, out problem), problem);
        var screen = new OwnRunsViewModel(_session);

        Assert.True(screen.IsAvailable);
        Assert.Equal(["acme-api · dev", "acme-api · prod"], screen.Rows.Select(row => row.Name));
        Assert.All(screen.Rows, row => Assert.StartsWith("from Terminal in ", row.Summary, StringComparison.Ordinal));

        screen.AskRemoveCommand.Execute(screen.Rows[0]);
        Assert.True(screen.Rows[0].IsConfirmingRemove);
        Assert.Equal(2, Allows.Runs().Count);
        await screen.RemoveCommand.ExecuteAsync(screen.Rows[0]);

        Assert.Equal("acme-api · prod", Assert.Single(screen.Rows).Name);
        Assert.False(Allows.AllowsRun(_dev));
        Assert.True(Allows.AllowsRun(_prod));
    }

    [Fact]
    public async Task Ask_before_every_run_forgets_each_yes_and_turning_it_off_brings_none_back()
    {
        Assert.True(Allows.TryAllowRun(_dev, out var problem), problem);
        var screen = new OwnRunsViewModel(_session);

        await screen.AskEveryRunCommand.ExecuteAsync(null);
        Assert.True(screen.AsksEveryRun);
        Assert.False(screen.HasRows);
        Assert.False(Allows.TryAllowRun(_dev, out _));

        await screen.AskEveryRunCommand.ExecuteAsync(null);
        Assert.False(screen.AsksEveryRun);
        Assert.Empty(Allows.Runs());
    }

    [Fact]
    public Task The_card_says_what_always_allow_covers_and_offers_it_only_where_the_app_is_known()
    {
        var prompt = EnvReleasePrompt.For(new EnvPreview("acme-api", ["DATABASE_URL"]), ["npm", "start"], "/code");
        Assert.False(new EnvApprovalViewModel(prompt).OffersAlways);

        var offered = new EnvApprovalViewModel(prompt with { RemembersApp = "Terminal" });
        Assert.True(offered.OffersAlways);
        Assert.Contains("dev runs from Terminal in this folder until you remove it in Settings", offered.AlwaysLine, StringComparison.Ordinal);

        return HeadlessSession.On(() =>
        {
            var window = new EnvApprovalWindow(offered);
            window.Show();

            try
            {
                window.CaptureRenderedFrame();
                Assert.True(window.FindControl<Button>("AlwaysAllow")!.IsVisible);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
