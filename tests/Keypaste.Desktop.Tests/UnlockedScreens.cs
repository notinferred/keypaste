using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>A vault unlocked in its own session, with the Items screen over it and, when asked for, the env screen beside it.</summary>
internal sealed class UnlockedScreens : IDisposable
{
    private static readonly TimeSpan _longestLock = TimeSpan.FromSeconds(60);

    private readonly EnvSetsViewModel? _envSets;
    private readonly AppAuthority? _authority;

    /// <param name="vaultPath">The vault to unlock.</param>
    /// <param name="master">The vault's master password.</param>
    /// <param name="clock">The session's clock, or null for one at <see cref="AppClock.Start"/>.</param>
    /// <param name="home">The keypaste home whose files the session reads, or null for the process's.</param>
    /// <param name="picker">What Items asks for a file, or null for none.</param>
    /// <param name="envSets">Whether the env screen is built beside Items.</param>
    /// <param name="merges">Whether the app's authority serves the vault, which is what merges another program's save; without it such a save is only refused.</param>
    internal UnlockedScreens(
        string vaultPath,
        string master,
        ManualClock? clock = null,
        string? home = null,
        IVaultFilePicker? picker = null,
        bool envSets = false,
        bool merges = false)
    {
        Clock = clock ?? new ManualClock(AppClock.Start);
        Session = new AppVaultSession(CheapKeyDerivation.Policy, Clock, home: home);
        _authority = merges ? new AppAuthority(Session, null, () => new NobodyAnswers()) : null;

        using (var secret = TempVault.Secret(master))
        {
            // As after Upgrade now, for a vault an earlier keypaste saved.
            Assert.Equal(UnlockOutcome.Opened, Session.TryUnlock(vaultPath, secret.Value, asksBeforeUpgrade: false));
        }

        Countdown = new ClipboardCountdown(Clipboard, new ManualClock(AppClock.Start));
        Entries = new EntriesViewModel(Session, Countdown, picker: picker) { Clock = Clock, Toast = (said, _) => Notices.Add(said) };

        if (envSets)
        {
            _envSets = new EnvSetsViewModel(Session, Countdown);
        }
    }

    /// <summary>The session's clock.</summary>
    internal ManualClock Clock { get; }

    internal AppVaultSession Session { get; }

    internal Vault Vault => Session.Unlocked!;

    internal FakeClipboard Clipboard { get; } = new();

    internal ClipboardCountdown Countdown { get; }

    internal EntriesViewModel Entries { get; }

    /// <summary>What Items said in the window's floating notice, oldest first.</summary>
    internal List<string> Notices { get; } = [];

    internal EnvSetsViewModel EnvSets => _envSets ?? throw new InvalidOperationException("The env screen is built only with envSets: true.");

    /// <summary>Opens the item <paramref name="name"/> in Items, one All items leaves out too, and returns its pane.</summary>
    internal EntryDetailViewModel Open(EntryName name)
    {
        if (Entries.Rows.SingleOrDefault(row => row.Title == name.Title && row.GroupPath == name.GroupPath) is { } listed)
        {
            Entries.Selected = listed;
        }
        else
        {
            Entries.ShowItem(name with { Uuid = Session.Unlocked!.EntryUuid(name) }, Session);
            Assert.Equal((name.GroupPath, name.Title), (Entries.Selected?.GroupPath, Entries.Selected?.Title));
        }

        return Entries.Detail!;
    }

    public void Dispose()
    {
        _envSets?.Dispose();
        Entries.Dispose();
        Countdown.Dispose();
        _authority?.Dispose();
        Session.Dispose();

        // Quitting gives a stalled save up at the app's own limit, but Windows can't delete the vault's folder until that save has let its lock file go.
        Assert.True(Session.LockFinished.Wait(_longestLock), $"the vault's lock was still saving {_longestLock.TotalSeconds:0} s after the session closed, so its folder can't be deleted");
    }

    /// <summary>Refuses every agent's request, for an authority no agent asks.</summary>
    internal sealed class NobodyAnswers : IApprovalChannel
    {
        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) => ValueTask.FromResult<CardAnswer>(new(ApprovalAnswer.Denied));
    }
}
