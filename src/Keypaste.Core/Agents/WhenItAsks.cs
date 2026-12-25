namespace Keypaste.Core.Agents;

/// <summary>When agents ask before they use a key, chosen for everything at once.</summary>
public enum WhenItAsks
{
    /// <summary>Every time.</summary>
    EveryTime = 0,

    /// <summary>The first time in a project, whose Always allow then covers that environment's keys.</summary>
    PerProject = 1,

    /// <summary>As the rows say, which match none of the others.</summary>
    Picked = 2,

    /// <summary>Not for using keys or making new ones; private keys, passkeys, reading and other changes still ask.</summary>
    Never = 3,
}
