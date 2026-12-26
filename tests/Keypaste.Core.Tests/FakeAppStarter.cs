using Keypaste.Core.Install;

namespace Keypaste.Core.Tests;

/// <summary>
/// Stands in for the desktop app installed beside the running program: each start is counted, and, as the real app opens at its
/// unlock, the start can listen as a locked app on one vault, or fail with the system's words.
/// </summary>
internal sealed class FakeAppStarter : IAppStarter, IDisposable
{
    private readonly Func<IDisposable?> _opens;
    private readonly string? _fails;
    private int _starts;

    /// <summary>A start that runs <paramref name="opens"/>, as the app's start binds its endpoint, or fails with <paramref name="fails"/>.</summary>
    /// <param name="opens">Binds the endpoint the started app listens on, or returns null for an app that never opens there.</param>
    /// <param name="fails">The reason every start fails, or null.</param>
    internal FakeAppStarter(Func<IDisposable?> opens, string? fails = null)
    {
        _opens = opens;
        _fails = fails;
    }

    /// <summary>How many times the app was started.</summary>
    internal int Starts => Volatile.Read(ref _starts);

    /// <summary>The vault each start was for, in order; null for a start with none.</summary>
    internal List<string?> Vaults { get; } = [];

    /// <summary>The endpoint the last start bound, which disposing this stops.</summary>
    internal IDisposable? Opened { get; private set; }

    public string? Start(string? vault)
    {
        Interlocked.Increment(ref _starts);

        lock (Vaults)
        {
            Vaults.Add(vault);
        }

        if (_fails is not null)
        {
            return _fails;
        }

        Opened ??= _opens();
        return null;
    }

    public void Dispose() => Opened?.Dispose();
}
