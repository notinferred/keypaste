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

/// <summary>Which types of item each kind outside projects has.</summary>
public static class OutsideKinds
{
    /// <summary>Every kind, in the order it is shown.</summary>
    public static IReadOnlyList<OutsideKind> All { get; } = Enum.GetValues<OutsideKind>();

    /// <summary>The kind an item outside projects is of, but for its private keys and passkeys.</summary>
    /// <param name="kind">What the item is for.</param>
    /// <returns>The kind.</returns>
    public static OutsideKind Of(ItemKind kind) => kind switch
    {
        ItemKind.None or ItemKind.Login or ItemKind.Project => OutsideKind.Logins,
        ItemKind.SecureNote => OutsideKind.Notes,
        ItemKind.Card => OutsideKind.Cards,
        ItemKind.SshKey => OutsideKind.PrivateKeys,
        _ => OutsideKind.Others,
    };

    /// <summary>The types of item a kind has now, which a wide yes lists, so a type added later isn't among them.</summary>
    internal static IEnumerable<ItemKind> TypesOf(OutsideKind kind) => Enum.GetValues<ItemKind>().Where(type => Of(type) == kind);

    /// <summary>Whether a value is a private key or a passkey, which has a switch of its own outside projects.</summary>
    internal static bool IsPrivateKey(RuledType kind) => kind.Type is FieldType.PrivateKey or FieldType.Passkey;

    /// <summary>The switch for a kind.</summary>
    internal static ScopeKind SwitchOf(OutsideKind kind) => kind switch
    {
        OutsideKind.Logins => ScopeKind.Logins,
        OutsideKind.Notes => ScopeKind.Notes,
        OutsideKind.Cards => ScopeKind.Cards,
        OutsideKind.PrivateKeys => ScopeKind.PrivateKeys,
        _ => ScopeKind.Others,
    };

    /// <summary>The kind a switch is for, or null for one that is for none alone.</summary>
    internal static OutsideKind? OfSwitch(ScopeKind kind) => All.Where(each => SwitchOf(each) == kind).Cast<OutsideKind?>().FirstOrDefault();
}
