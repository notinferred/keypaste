namespace Keypaste.Core.Agents;

/// <summary>Reads the sentences that decide in the open vault, and those that would after a change, so a screen can say what a yes comes to before it is given.</summary>
public interface IAccessReader
{
    /// <summary>What decides now.</summary>
    LinkedAccess Current { get; }

    /// <summary>The vault's environments, project by project.</summary>
    IReadOnlyList<AskedPlace> Places { get; }

    /// <summary>What other sentences would decide in the same vault. Nothing is kept.</summary>
    /// <param name="sentences">The sentences.</param>
    /// <returns>What decides by them.</returns>
    LinkedAccess Read(AccessSentences sentences);
}
