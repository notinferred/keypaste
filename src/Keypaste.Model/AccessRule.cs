namespace Keypaste.Model;

/// <summary>How an agent's request is answered.</summary>
public enum AccessRule
{
    /// <summary>A person is asked each time, Deny or Allow once.</summary>
    Ask = 0,

    /// <summary>Released without asking, and logged.</summary>
    Allow = 1,

    /// <summary>Refused without asking.</summary>
    Block = 2,
}
