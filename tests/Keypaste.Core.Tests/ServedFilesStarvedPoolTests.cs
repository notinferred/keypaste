using Keypaste.Core.Launch;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A file served on Windows is gone once disposed, even while no pool thread is free to finish serving its readers.</summary>
/// <remarks>Alone in its collection, because it caps this process's pool and holds every thread of it.</remarks>
[Collection(nameof(PoolStarvedAlone))]
[Trait("Level", "Integration")]
public sealed class ServedFilesStarvedPoolTests
{
    [Fact]
    public async Task Disposing_while_no_pool_thread_is_free_still_removes_the_pipe()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows serves a file as a pipe whose readers the pool serves");

        var large = new byte[1024 * 1024];
        Random.Shared.NextBytes(large);
        IReadOnlyList<EnvVariable> set = [new EnvVariable("DEPLOY_KEY", Convert.ToBase64String(large)) { IsFile = true }];
        Assert.True(ServedFiles.TryServe(set, out var serving, out var error), error);
        using var served = serving;
        var path = served.Over(set).Single().Value;
        // A reader that took its first bytes and reads no more, so serving it waits on a write.
        using var stalled = new FileStream(path, FileMode.Open, FileAccess.Read);
        Assert.NotEqual(-1, stalled.ReadByte());

        var listed = await StarvedPool.RunAsync(() =>
        {
            served.Dispose();
            stalled.Dispose();
            return Directory.GetFiles(@"\\.\pipe\").Contains(path, StringComparer.OrdinalIgnoreCase);
        }).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.False(listed, "the pipe outlived its disposal while no pool thread was free");
    }
}
