namespace Keypaste.Core.AuditRecords;

/// <summary>What a browser's line is about, written as its field.</summary>
public enum BrowserAct
{
    /// <summary>A request to pair.</summary>
    Pair = 0,

    /// <summary>A check of a pairing the extension holds.</summary>
    Check = 1,

    /// <summary>The person's removal of a pairing.</summary>
    Remove = 2,

    /// <summary>A login filled in a page, or a matched item refused one.</summary>
    Fill = 3,

    // 4 was the person's removal of a login's "filled on this site before"; its lines still read as "unallow".

    /// <summary>A page's list of its logins by name, which releases nothing that fills.</summary>
    List = 5,

    /// <summary>A password generated at the person's click in a page, kept in the generator history.</summary>
    Generate = 6,

    /// <summary>A new login saved from a page, or a draft made one.</summary>
    Save = 7,

    /// <summary>A login's password updated from a page, the old one kept where the history limits allow.</summary>
    Update = 8,

    /// <summary>A draft login kept when a generated password was filled on a sign-up page.</summary>
    Draft = 9,

    /// <summary>A draft login removed when the person cancelled it.</summary>
    Discard = 10,

    /// <summary>The last save or update from a page taken back.</summary>
    Undo = 11,

    /// <summary>A picked login's one-time code filled in a page.</summary>
    Code = 12,

    /// <summary>A paired browser's request to a locked keypaste whose unlock was refused, closed, left to expire or ended by a lock.</summary>
    Unlock = 13,

    /// <summary>The person's trust of a sign-in frame of another site, or its removal.</summary>
    Trust = 14,
}
