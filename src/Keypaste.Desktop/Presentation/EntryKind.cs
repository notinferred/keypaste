using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Presentation;

/// <summary>What sort of thing an entry is, as the Items list and pane name it: its <see cref="ItemKind"/>.</summary>
internal enum EntryKind
{
    /// <summary>A website sign-in.</summary>
    Login = 0,

    /// <summary>No kind, such as a password on its own.</summary>
    None = 1,

    /// <summary>Notes and no password.</summary>
    Note = 2,

    /// <summary>An API key or token.</summary>
    ApiKey = 3,

    /// <summary>A database's credentials.</summary>
    Database = 4,

    /// <summary>A server's credentials.</summary>
    Server = 5,

    /// <summary>A payment card.</summary>
    Card = 6,

    /// <summary>A person's identity details.</summary>
    Identity = 7,

    /// <summary>An SSH key pair.</summary>
    SshKey = 8,

    /// <summary>A Wi-Fi network.</summary>
    Wifi = 9,

    /// <summary>A project's .env variables.</summary>
    Project = 10,
}

/// <summary>Names an entry's kind, which Core's one rule (<see cref="ItemKinds"/>) gives it, as the app shows it.</summary>
internal static class EntryKinds
{
    internal static EntryKind Of(VaultEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return Of(entry.Kind);
    }

    internal static EntryKind Of(ItemKind kind) => kind switch
    {
        ItemKind.Login => EntryKind.Login,
        ItemKind.SecureNote => EntryKind.Note,
        ItemKind.ApiKey => EntryKind.ApiKey,
        ItemKind.Database => EntryKind.Database,
        ItemKind.Server => EntryKind.Server,
        ItemKind.Card => EntryKind.Card,
        ItemKind.Identity => EntryKind.Identity,
        ItemKind.SshKey => EntryKind.SshKey,
        ItemKind.Wifi => EntryKind.Wifi,
        ItemKind.Project => EntryKind.Project,
        _ => EntryKind.None,
    };

    /// <summary>A kind as a smart group's or the search filter's kind is names it, where an item with no kind reads as such rather than by what it holds.</summary>
    internal static string ChoiceLabel(EntryKind kind) => kind == EntryKind.None ? "No kind" : Label(kind);

    /// <summary>What an item is, where it may be a certificate's (<see cref="Vault.ReadCertificateItems"/>), which the file keeps no kind for.</summary>
    /// <param name="kind">Its kind.</param>
    /// <param name="isForTls"><see cref="CertificateFacts.IsForTls"/> of the certificate it is for, or null for any other item.</param>
    internal static string Label(EntryKind kind, bool? isForTls) => isForTls switch
    {
        true => Strings.TlsCertificate,
        false => Strings.FieldTypeCertificate,
        null => Label(kind),
    };

    /// <summary>Its icon, the one its Certificate field's chip draws, by the same rule as <see cref="Label(EntryKind, bool?)"/>.</summary>
    internal static string Icon(EntryKind kind, bool isCertificate) => isCertificate ? "shield-check" : Icon(kind);

    internal static string Label(EntryKind kind) => kind switch
    {
        EntryKind.Login => Strings.Login,
        EntryKind.Note => "Note",
        EntryKind.ApiKey => "API key",
        EntryKind.Database => "Database",
        EntryKind.Server => "Server",
        EntryKind.Card => "Card",
        EntryKind.Identity => "Identity",
        EntryKind.SshKey => "SSH key",
        EntryKind.Wifi => "Wi-Fi",
        EntryKind.Project => "Project",
        _ => Strings.Password,
    };

    /// <summary>The interface icon the row draws, as Theme/Icons/icon-meanings.json gives each kind one.</summary>
    internal static string Icon(EntryKind kind) => kind switch
    {
        EntryKind.Login => "globe",
        EntryKind.Note => "file-text",
        EntryKind.ApiKey => "key",
        EntryKind.Database => "database",
        EntryKind.Server => "server",
        EntryKind.Card => "credit-card",
        EntryKind.Identity => "id-card",
        EntryKind.SshKey => "private-key",
        EntryKind.Wifi => "wifi",
        EntryKind.Project => "braces",
        _ => "password",
    };
}
