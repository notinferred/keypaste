namespace Keypaste.Access;

/// <summary>A kind of item outside projects, which the person switches on or off for an agent. An item in a project belongs to its projects, whatever its kind.</summary>
public enum OutsideKind
{
    /// <summary>Logins, and items of no kind.</summary>
    Logins = 0,

    /// <summary>Notes.</summary>
    Notes = 1,

    /// <summary>Payment cards.</summary>
    Cards = 2,

    /// <summary>API keys, databases, servers, identities and Wi-Fi networks.</summary>
    Others = 3,

    /// <summary>Every field that is a private key or a passkey, whatever its item is, and the whole of an SSH key.</summary>
    PrivateKeys = 4,
}

/// <summary>One switch of what an agent can find.</summary>
public enum ScopeKind
{
    /// <summary>Every other switch but <see cref="ReadValues"/>, and the kinds and items added later.</summary>
    Everything = 0,

    /// <summary>What is in projects: all of them, those added later included, or those chosen.</summary>
    Projects = 1,

    /// <summary><see cref="OutsideKind.Logins"/>.</summary>
    Logins = 2,

    /// <summary><see cref="OutsideKind.Notes"/>.</summary>
    Notes = 3,

    /// <summary><see cref="OutsideKind.Cards"/>.</summary>
    Cards = 4,

    /// <summary><see cref="OutsideKind.Others"/>.</summary>
    Others = 5,

    /// <summary><see cref="OutsideKind.PrivateKeys"/>.</summary>
    PrivateKeys = 6,

    /// <summary>Whether a value may be put into the conversation at all. <see cref="Everything"/> leaves it as it is.</summary>
    ReadValues = 7,
}

/// <summary>Whether a switch is on.</summary>
public enum SwitchState
{
    /// <summary>Off.</summary>
    Off = 0,

    /// <summary>On.</summary>
    On = 1,

    /// <summary>On for a part: some projects, or some of the switches under Everything.</summary>
    Partly = 2,
}
