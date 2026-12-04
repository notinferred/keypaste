namespace Keypaste.Core.Approval;

/// <summary>Whether a prompt has told the person that the lasting answer now lasts until the vault locks, once per computer.</summary>
public interface ILastsNotice
{
    /// <summary>Whether a prompt the person answered has said so.</summary>
    bool Shown { get; }

    /// <summary>Records that a prompt the person answered said so, or that nothing is left to tell.</summary>
    void MarkShown();
}

/// <summary>A notice record held for one process alone, for an owner that keeps no settings file.</summary>
public sealed class MemoryLastsNotice : ILastsNotice
{
    private volatile bool _shown;

    /// <inheritdoc/>
    public bool Shown => _shown;

    /// <inheritdoc/>
    public void MarkShown() => _shown = true;
}
