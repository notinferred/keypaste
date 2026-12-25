using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>Keeps the next save waiting for as long as it lives.</summary>
internal sealed class HeldSave : IDisposable
{
    private readonly ManualResetEventSlim _held = new();
    private readonly ManualResetEventSlim _release = new();
    private readonly Task<bool> _holding;

    internal HeldSave(RenderedShell shell)
    {
        _holding = shell.Session.WritingAsync(() =>
        {
            _held.Set();
            return _release.Wait(TimeSpan.FromSeconds(20));
        });
        Assert.True(_held.Wait(TimeSpan.FromSeconds(20)));
    }

    public void Dispose()
    {
        _release.Set();
        _holding.Finish();
        _held.Dispose();
        _release.Dispose();
    }
}
