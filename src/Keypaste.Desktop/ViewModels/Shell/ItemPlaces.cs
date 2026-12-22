using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>The words, icon and kinds of each place.</summary>
internal static class ItemPlaces
{
    /// <summary>The tag that makes an item a favorite, kept in the vault so it syncs and KeePassXC shows it.</summary>
    internal const string FavoriteTag = Favorites.Tag;

    /// <summary>A vault's places in sidebar order.</summary>
    internal static IReadOnlyList<ItemPlace> InOrder { get; } =
        [ItemPlace.All, ItemPlace.Logins, ItemPlace.ApiKeys, ItemPlace.Environments, ItemPlace.Cards, ItemPlace.Notes, ItemPlace.Servers, ItemPlace.Databases, ItemPlace.Other, ItemPlace.Trash];

    internal static string Title(ItemPlace place) => place switch
    {
        ItemPlace.Logins => Strings.Logins,
        ItemPlace.ApiKeys => Strings.ApiKeys,
        ItemPlace.Environments => Strings.Projects,
        ItemPlace.Cards => Strings.Cards,
        ItemPlace.Notes => Strings.Notes,
        ItemPlace.Servers => Strings.ServerPlace,
        ItemPlace.Databases => Strings.DatabasePlace,
        ItemPlace.Other => Strings.OtherPlace,
        ItemPlace.Trash => Strings.Trash,
        ItemPlace.Favorites => Strings.Favorites,
        ItemPlace.Shared => Strings.SharedWithMe,
        _ => Strings.AllItems,
    };

    internal static string Icon(ItemPlace place) => place switch
    {
        ItemPlace.Logins => "globe",
        ItemPlace.ApiKeys => "key",
        ItemPlace.Environments => "braces",
        ItemPlace.Cards => "credit-card",
        ItemPlace.Notes => "file-text",
        ItemPlace.Servers => "server",
        ItemPlace.Databases => "database",
        ItemPlace.Other => "ellipsis",
        ItemPlace.Trash => "trash",
        ItemPlace.Favorites => "star",
        ItemPlace.Shared => "users",
        _ => "layers",
    };

    /// <summary>Whether the sidebar lists the place while it holds nothing: the kinds of item a vault may not have stay out until it has one.</summary>
    internal static bool ShownEmpty(ItemPlace place) => place is ItemPlace.All or ItemPlace.Logins or ItemPlace.Environments or ItemPlace.Trash;

    /// <summary>Whether an item of <paramref name="kind"/> is listed in <paramref name="place"/>.</summary>
    internal static bool Holds(ItemPlace place, EntryKind kind) => place switch
    {
        ItemPlace.All => true,
        ItemPlace.Logins => kind is EntryKind.Login or EntryKind.None,
        ItemPlace.ApiKeys => kind == EntryKind.ApiKey,
        ItemPlace.Cards => kind == EntryKind.Card,
        ItemPlace.Notes => kind == EntryKind.Note,
        ItemPlace.Servers => kind == EntryKind.Server,
        ItemPlace.Databases => kind == EntryKind.Database,
        ItemPlace.Other => kind is EntryKind.Identity or EntryKind.SshKey or EntryKind.Wifi,
        _ => false,
    };

    /// <summary>The template a place holds one kind of, which its "+" opens; null for a place of every kind or of none New item makes.</summary>
    internal static ItemTemplate? TemplateOf(ItemPlace place) => place switch
    {
        ItemPlace.Logins => ItemTemplate.Login,
        ItemPlace.ApiKeys => ItemTemplate.ApiKey,
        ItemPlace.Cards => ItemTemplate.Card,
        ItemPlace.Notes => ItemTemplate.Note,
        ItemPlace.Servers => ItemTemplate.Server,
        ItemPlace.Databases => ItemTemplate.Database,
        _ => null,
    };
}
