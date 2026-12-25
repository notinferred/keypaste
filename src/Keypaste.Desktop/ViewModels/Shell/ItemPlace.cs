namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>What one of a vault's places, or the All kinds menu's kind, lists.</summary>
internal enum ItemPlace
{
    /// <summary>Every item.</summary>
    All = 0,

    /// <summary>Logins, and passwords kept on their own.</summary>
    Logins = 1,

    /// <summary>API keys and tokens.</summary>
    ApiKeys = 2,

    /// <summary>The vault's projects and their .env templates.</summary>
    Environments = 3,

    /// <summary>Notes with no password.</summary>
    Notes = 4,

    /// <summary>Servers' credentials.</summary>
    Servers = 5,

    /// <summary>Databases' credentials.</summary>
    Databases = 6,

    /// <summary>The vault's Trash.</summary>
    Trash = 7,

    /// <summary>Items tagged <see cref="ItemPlaces.FavoriteTag"/>.</summary>
    Favorites = 8,

    /// <summary>Payment cards.</summary>
    Cards = 9,

    /// <summary>Items of a kind no other place lists: identities, SSH keys and Wi-Fi networks.</summary>
    Other = 10,

    /// <summary>Items added from a share link, which carry <see cref="Core.Online.ShareReceipt.SharedTag"/>.</summary>
    Shared = 11,

    /// <summary>The items one of the vault's folders holds itself.</summary>
    Folder = 12,

    /// <summary>The items meeting one of the vault's smart groups.</summary>
    Smart = 13,
}
