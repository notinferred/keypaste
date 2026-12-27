using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>The notice that offers a project's changes back leaves the screen with its vault's lock, which runs on a thread of its own.</summary>
[Trait("Level", "UI")]
public sealed class UndoNoticeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_lock_takes_the_notice_down_on_the_windows_thread(bool saves) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-undo-notice-", ProjectTableSample.Fill);
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        projects.OpenCommand.Execute(ProjectTableSample.Shopfront);
        shell.Settle();
        var table = projects.OpenProject!.Table;
        table.Type("SESSION_SECRET", "dev", "made-up-session-new");

        if (saves)
        {
            Assert.True(await table.SaveAllAsync());
        }
        else
        {
            table.DiscardCommand.Execute(null);
        }

        shell.Settle();
        var notices = shell.Shell.Toasts.Shown;
        Assert.True(Assert.Single(notices).HasOffer);
        var window = Environment.CurrentManagedThreadId;
        List<int> changedOn = [];
        notices.CollectionChanged += (_, _) =>
        {
            lock (changedOn)
            {
                changedOn.Add(Environment.CurrentManagedThreadId);
            }
        };
        shell.PressLock();

        Assert.Empty(notices);
        Assert.NotEmpty(changedOn);
        Assert.All(changedOn, thread => Assert.Equal(window, thread));
    });
}
