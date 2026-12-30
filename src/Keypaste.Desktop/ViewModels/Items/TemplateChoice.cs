using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One template as New's menu, File › New item by kind and the item's icon show it, with the fields it presets.</summary>
internal sealed record TemplateChoice(ItemTemplate Template, string Label, string Icon)
{
    // A project's variable is an ordinary item tagged into it, so the Project kind only lays out the items made before that, and is never offered.
    private static readonly TemplateChoice _project = new(ItemTemplate.Project, "Project", "braces");

    /// <summary>Every template New item offers, in New's order: the common kinds, then the rest.</summary>
    internal static IReadOnlyList<TemplateChoice> All { get; } =
    [
        new(ItemTemplate.Login, "Login", "globe"),
        new(ItemTemplate.ApiKey, "API key", "key"),
        new(ItemTemplate.Database, "Database", "database"),
        new(ItemTemplate.Note, "Note", "file-text"),
        new(ItemTemplate.Card, "Card", "credit-card"),
        new(ItemTemplate.Password, "Password", "password"),
        new(ItemTemplate.Identity, "Identity", "id-card"),
        new(ItemTemplate.SshKey, "SSH key", "private-key"),
        new(ItemTemplate.Server, "Server", "server"),
        new(ItemTemplate.Wifi, "Wi-Fi", "wifi"),
        new(ItemTemplate.Blank, "Blank item", "plus"),
    ];

    /// <summary>The common kinds, which New's menu lists itself.</summary>
    internal static IReadOnlyList<TemplateChoice> Common { get; } = [.. All.Take(4)];

    /// <summary>The rest, under New's More.</summary>
    internal static IReadOnlyList<TemplateChoice> Rest { get; } = [.. All.Skip(4)];

    /// <summary>The templates that keep a kind, which an item's Change kind offers.</summary>
    internal static IReadOnlyList<TemplateChoice> Kept { get; } = [.. All.Where(choice => choice.Kind != ItemKind.None)];

    internal static TemplateChoice Of(ItemTemplate template) => template == ItemTemplate.Project ? _project : All.First(choice => choice.Template == template);

    /// <summary>The kind the item keeps once created, as its icon; a blank item keeps none.</summary>
    internal ItemKind Kind => Template switch
    {
        ItemTemplate.Login => ItemKind.Login,
        ItemTemplate.ApiKey => ItemKind.ApiKey,
        ItemTemplate.Project => ItemKind.Project,
        ItemTemplate.Card => ItemKind.Card,
        ItemTemplate.Note => ItemKind.SecureNote,
        ItemTemplate.Identity => ItemKind.Identity,
        ItemTemplate.SshKey => ItemKind.SshKey,
        ItemTemplate.Server => ItemKind.Server,
        ItemTemplate.Database => ItemKind.Database,
        ItemTemplate.Wifi => ItemKind.Wifi,
        _ => ItemKind.None,
    };

    /// <summary>The standard fields the form starts with.</summary>
    internal IReadOnlyList<NewItemField> Fields => Template switch
    {
        ItemTemplate.Login => [NewItemField.Username, NewItemField.Password, NewItemField.Url, NewItemField.OneTimeCode, NewItemField.Notes],
        ItemTemplate.ApiKey => [NewItemField.Url],
        ItemTemplate.Note => [NewItemField.Notes],
        ItemTemplate.Server or ItemTemplate.Database => [NewItemField.Username, NewItemField.Password],
        ItemTemplate.Wifi or ItemTemplate.Password => [NewItemField.Password],
        _ => [],
    };

    /// <summary>The template's own custom fields drawn above the username, in order: in its form, and among an item's rows.</summary>
    internal IReadOnlyList<PresetField> Lead => Template switch
    {
        ItemTemplate.Card =>
        [
            new(KindFieldNames.CardholderName, false), PresetField.Held(KindFieldNames.Brand, false), new(KindFieldNames.Number, true),
            new(KindFieldNames.ExpirationDate, false, "MM/YY"), new(KindFieldNames.SecurityCode, true), PresetField.Held(KindFieldNames.Pin, true),
        ],
        ItemTemplate.Identity =>
        [
            PresetField.Held(KindFieldNames.NameTitle, false), new(KindFieldNames.FirstName, false), PresetField.Held(KindFieldNames.MiddleName, false),
            new(KindFieldNames.LastName, false), PresetField.Held(KindFieldNames.Company, false), new(KindFieldNames.Email, false), new(KindFieldNames.Phone, false),
            new(KindFieldNames.Address, false, IsMultiline: true), PresetField.Held(KindFieldNames.City, false), PresetField.Held(KindFieldNames.State, false),
            PresetField.Held(KindFieldNames.PostalCode, false), PresetField.Held(KindFieldNames.Country, false),
        ],
        ItemTemplate.SshKey =>
        [
            new(KindFieldNames.PrivateKey, true), new(KindFieldNames.PublicKey, false), PresetField.Held(KindFieldNames.Fingerprint, false),
            PresetField.Held(KindFieldNames.KeyType, false),
        ],
        ItemTemplate.Wifi => [new(KindFieldNames.NetworkName, false)],
        ItemTemplate.Server => [new(NewItemViewModel.HostField, false, StartsInForm: false), new(NewItemViewModel.PortField, false, "22")],
        ItemTemplate.Database =>
        [
            new(DatabaseEngines.EngineField, false, StartsInForm: false), new(NewItemViewModel.HostField, false, StartsInForm: false),
            new(NewItemViewModel.PortField, false, StartsInForm: false),
        ],
        _ => [],
    };

    /// <summary>The template's own custom fields drawn under the password, in order: a database's name, SSL mode, address and Access.</summary>
    internal IReadOnlyList<PresetField> Trail => Template switch
    {
        ItemTemplate.Database =>
        [
            new(NewItemViewModel.DatabaseField, false, StartsInForm: false), new(DatabaseEngines.SslModeField, false, StartsInForm: false),
            new(NewItemViewModel.OptionsField, true, StartsInForm: false), new(DatabaseEngines.UrlField, true, StartsInForm: false), new(NewItemViewModel.ConnectionStringField, true, StartsInForm: false),
            new(NewItemViewModel.AccessField, false, StartsInForm: false, IsMultiline: true),
        ],
        _ => [],
    };

    /// <summary>The custom fields the form starts with, named and empty, in order.</summary>
    internal IReadOnlyList<PresetField> CustomFields => [.. Lead.Concat(Trail).Where(preset => preset.StartsInForm)];

    /// <summary>Whether its item's key is an env-named protected field, such as an API key's <c>OPENAI_API_KEY</c>, drawn first among its rows.</summary>
    internal bool KeepsNamedKey => Template == ItemTemplate.ApiKey;

    /// <summary>What its username's row is called: a database's or a server's is its user.</summary>
    internal string UsernameLabel => Template is ItemTemplate.Database or ItemTemplate.Server ? Strings.User : Strings.Username;

    /// <summary>What the username's empty row shows: a login's username or email, a database's or server's user.</summary>
    internal string UsernamePlaceholder => Template is ItemTemplate.Database or ItemTemplate.Server ? Strings.User : Strings.UsernameOrEmail;

    /// <summary>The template an item of this kind follows, by which its rows are ordered and its Edit offers them; a password or a kind keypaste does not keep follows a blank item.</summary>
    internal static TemplateChoice For(EntryKind kind) => Of(kind switch
    {
        EntryKind.Login => ItemTemplate.Login,
        EntryKind.ApiKey => ItemTemplate.ApiKey,
        EntryKind.Project => ItemTemplate.Project,
        EntryKind.Card => ItemTemplate.Card,
        EntryKind.Note => ItemTemplate.Note,
        EntryKind.Identity => ItemTemplate.Identity,
        EntryKind.SshKey => ItemTemplate.SshKey,
        EntryKind.Server => ItemTemplate.Server,
        EntryKind.Database => ItemTemplate.Database,
        EntryKind.Wifi => ItemTemplate.Wifi,
        _ => ItemTemplate.Blank,
    });

    /// <summary>Where one of an item's custom fields goes among its rows: above the username, under the password, or among the person's own.</summary>
    /// <returns>Its row and its order there, or null for a field the template does not name, which goes under Custom fields.</returns>
    internal (bool Leads, int Order)? Place(string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        if (KeepsNamedKey && EnvConvention.IsEnvNamedField(field))
        {
            return (true, -1);
        }

        var lead = Lead.ToList().FindIndex(preset => preset.Name == field);

        if (lead >= 0)
        {
            return (true, lead);
        }

        var trail = Trail.ToList().FindIndex(preset => preset.Name == field);
        return trail >= 0 ? (false, trail) : null;
    }

    /// <summary>Whether Edit offers a template's field the item lacks, empty: every one but a database's other settings, address or connection string, which its own form writes, and a name of the set the template does not offer.</summary>
    internal static bool EditOffersEmpty(PresetField preset)
    {
        ArgumentNullException.ThrowIfNull(preset);

        return !preset.OnlyWhenHeld && preset.Name is not (NewItemViewModel.OptionsField or DatabaseEngines.UrlField or NewItemViewModel.ConnectionStringField);
    }

    /// <summary>The template's own field of this name, or null.</summary>
    internal PresetField? Preset(string field) => Lead.Concat(Trail).FirstOrDefault(preset => preset.Name == field);

    /// <summary>The tag a card or an identity starts with, which makes an agent's request for one of its protected fields a card or identity value.</summary>
    internal string? Tag => Template switch
    {
        ItemTemplate.Card => ItemKinds.CardTag,
        ItemTemplate.Identity => ItemKinds.IdentityTag,
        _ => null,
    };

    /// <summary>How the add menus name it: the form it opens, so with an ellipsis.</summary>
    internal string MenuLabel => $"{Label}…";

    public override string ToString() => Label;
}
