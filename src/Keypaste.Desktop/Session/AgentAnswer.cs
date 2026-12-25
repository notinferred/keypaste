namespace Keypaste.Desktop.Session;

/// <summary>What an agent gets when it asks for a project's values in one environment.</summary>
internal enum AgentAnswer
{
    /// <summary>What all agents get.</summary>
    Same = 0,

    /// <summary>The value after the person is asked, once until the lock.</summary>
    AsksOnce = 1,

    /// <summary>The value after the person is asked, each time.</summary>
    AsksEachTime = 2,

    /// <summary>The value, without asking.</summary>
    Allowed = 3,

    /// <summary>Nothing.</summary>
    Blocked = 4,
}
