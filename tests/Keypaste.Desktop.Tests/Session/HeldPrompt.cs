using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>Windows Hello's or Touch ID's prompt left on screen until a test answers it, as a person who has not touched the sensor yet leaves it.</summary>
internal sealed class HeldPrompt : IDisposable
{
    private static readonly TimeSpan _longest = TimeSpan.FromSeconds(20);

    private readonly FakeQuickUnlockKeys _keys;
    private readonly ManualResetEventSlim _asked = new();
    private readonly ManualResetEventSlim _answered = new();

    internal HeldPrompt(FakeQuickUnlockKeys keys)
    {
        _keys = keys;
        _keys.WhileAsking = () =>
        {
            _asked.Set();
            _answered.Wait(_longest);
        };
    }

    /// <summary>Whether the prompt has come up.</summary>
    internal bool IsUp => _asked.IsSet;

    /// <summary>Answers the prompt, and leaves later ones to answer at once.</summary>
    internal void Answer(KeyOutcome with = KeyOutcome.Released)
    {
        _keys.Response = with;
        _keys.WhileAsking = null;
        _answered.Set();
    }

    public void Dispose()
    {
        _keys.WhileAsking = null;
        _answered.Set();
        _asked.Dispose();
    }
}
