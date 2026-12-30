namespace Keypaste.Core;

/// <summary>What a value put in one field of an item does to its database address.</summary>
public enum AddressChange
{
    /// <summary>Nothing: the address isn't written from the field, or is kept as it is.</summary>
    None = 0,

    /// <summary>It changes the address the item gives.</summary>
    Changes = 1,

    /// <summary>It is part of the address the item gets once the person saves it.</summary>
    Joins = 2,
}
