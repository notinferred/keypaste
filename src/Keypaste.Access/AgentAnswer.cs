namespace Keypaste.Access;

/// <summary>What happens when an agent uses a project's keys in one environment.</summary>
public enum AgentAnswer
{
    /// <summary>What all agents get.</summary>
    Same = 0,

    /// <summary>The person is asked.</summary>
    Asks = 1,

    /// <summary>It goes without asking.</summary>
    Allowed = 2,

    /// <summary>It is refused.</summary>
    Blocked = 3,

    /// <summary>The person is asked for some keys, and the rest go without asking.</summary>
    SomeAsk = 4,

    /// <summary>Some keys are refused.</summary>
    SomeNever = 5,
}
