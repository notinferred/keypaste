using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Tests;

/// <summary>Draws the app as another system's until disposed.</summary>
internal sealed class DrawnAs : IDisposable
{
    private readonly DesktopSystem _before = DrawnSystem.Current;

    internal DrawnAs(DesktopSystem system) => DrawnSystem.Current = system;

    public void Dispose() => DrawnSystem.Current = _before;
}
