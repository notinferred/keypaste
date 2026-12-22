using Keypaste.Core.Updates;
using Keypaste.Infrastructure;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>What the app asks of its updater: Core's <see cref="Updater"/>, or a test's.</summary>
internal interface IAppUpdater : IDisposable
{
    SemanticVersion Running { get; }

    Task<UpdateCheck> CheckAsync(CancellationToken ct);

    Task<UpdateInstall> PrepareAsync(UpdateFeed offer, IProgress<UpdateProgress>? progress, CancellationToken ct);

    void ClearStaging();
}
