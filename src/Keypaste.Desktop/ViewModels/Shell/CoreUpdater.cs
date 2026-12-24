using Keypaste.Core.Online;
using Keypaste.Core.Updates;
using Keypaste.Infrastructure;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>Core's updater, as the app asks it.</summary>
internal sealed class CoreUpdater(Updater updater) : IAppUpdater
{
    public SemanticVersion Running => updater.Running;

    /// <summary>The running copy's updater, or null where it cannot update itself.</summary>
    internal static CoreUpdater? ForThisProcess(string home, InternetAccess internet) => Updater.ForThisProcess(home, internet) is { } updater ? new CoreUpdater(updater) : null;

    public Task<UpdateCheck> CheckAsync(CancellationToken ct) => updater.CheckAsync(ct);

    public Task<UpdateInstall> PrepareAsync(UpdateFeed offer, IProgress<UpdateProgress>? progress, CancellationToken ct) => updater.PrepareAsync(offer, progress, ct);

    public void ClearStaging() => updater.ClearStaging();

    public void Dispose() => updater.Dispose();
}
