using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>The drawings' projects in an unlocked vault, one of them open, with what it says and copies kept to look at.</summary>
internal sealed class TableFixture : IDisposable
{
    private readonly TempVault _vault = new();
    private readonly ClipboardCountdown _countdown;

    internal TableFixture(string project = ProjectTableSample.Shopfront, Action<Vault>? seed = null, Action<string>? written = null)
    {
        using (var vault = ClaimedVault.Open(_vault.Path_, TempVault.Password))
        {
            ProjectTableSample.Fill(vault);
            seed?.Invoke(vault);
            vault.Save();
        }

        written?.Invoke(_vault.Path_);
        _countdown = new ClipboardCountdown(Clipboard, new ManualClock(AppClock.Start));
        Session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _vault.Home);

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, Session.TryUnlock(_vault.Path_, master.Value));
        }

        Project = new EnvProjectViewModel(Session, _countdown, project, problem => Problem = problem, connections: new ProjectConnections
        {
            Files = Files,
            Say = (words, details, action) => Said.Add((words, details, action)),
            Withdraw = TakenBack.Add,
            Warn = (words, details, action) => Warned.Add((words, details, action)),
        });
    }

    internal AppVaultSession Session { get; }

    internal FakeClipboard Clipboard { get; } = new();

    internal MadeUpProjectFiles Files { get; } = new();

    internal EnvProjectViewModel Project { get; }

    internal ProjectTableViewModel Table => Project.Table;

    internal string Home => _vault.Home;

    internal string? Problem { get; private set; }

    internal List<(string Words, string? Details, ToastAction? Action)> Said { get; } = [];

    internal List<ToastAction> TakenBack { get; } = [];

    internal List<(string Words, string? Details, ToastAction? Action)> Warned { get; } = [];

    internal TableCell Cell(string key, string environment) => Table.Find(key)![environment];

    /// <summary>What the file on the disk holds, read by itself.</summary>
    internal string? Saved(string key, string environment, string project = ProjectTableSample.Shopfront)
    {
        using var vault = ClaimedVault.Open(_vault.Path_, TempVault.Password);
        return ProjectTable.ReadValue(vault, project, key, environment);
    }

    internal DateTime Written => File.GetLastWriteTimeUtc(_vault.Path_);

    /// <summary>Takes the last thing said back, and waits until it is.</summary>
    internal async Task UndoAsync(Func<bool> done)
    {
        Said[^1].Action!.Run();
        await Eventually.HoldsAsync(done, TimeSpan.FromSeconds(10), "it was not taken back");
    }

    public void Dispose()
    {
        Project.Dispose();
        Session.Dispose();
        _countdown.Dispose();
        _vault.Dispose();
    }
}
