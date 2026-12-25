using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>What kind an item is, as its row, its pane and the sidebar's places read it from Core's one rule.</summary>
[Trait("Level", "Unit")]
public sealed class EntryKindTests
{
    [Fact]
    public void A_projects_environment_is_listed_by_its_project_and_not_as_a_login()
    {
        var kind = EntryKinds.Of(new VaultEntry { Title = ".env", Password = "x", Kind = ItemKind.Project });

        Assert.Equal(EntryKind.Project, kind);
        Assert.Equal("Project", EntryKinds.Label(kind));
        Assert.False(ItemPlaces.Holds(ItemPlace.Logins, kind));
        Assert.True(ItemPlaces.Holds(ItemPlace.All, kind));
    }

    /// <summary>Every kind but an environment, which Environments lists by its project, is in exactly one place besides All items, so no item is counted twice or nowhere.</summary>
    [Fact]
    public void Each_kind_but_an_environment_is_in_one_place_besides_All_items()
    {
        foreach (var kind in Enum.GetValues<EntryKind>().Where(kind => kind != EntryKind.Project))
        {
            Assert.Single(ItemPlaces.InOrder, place => place != ItemPlace.All && ItemPlaces.Holds(place, kind));
        }

        Assert.DoesNotContain(ItemPlaces.InOrder, place => place != ItemPlace.All && ItemPlaces.Holds(place, EntryKind.Project));
    }

    /// <summary>Each of Core's kinds has the app's kind of the same name, which smart groups' kind is names, and no kind is listed with logins.</summary>
    [Fact]
    public void Each_core_kind_is_the_apps_kind_of_its_smart_group_name()
    {
        foreach (var kind in Enum.GetValues<ItemKind>())
        {
            Assert.Equal(SmartGroups.KindName(kind), EntryKinds.Of(new VaultEntry { Title = "item", Kind = kind }).ToString());
        }

        Assert.True(ItemPlaces.Holds(ItemPlace.Logins, EntryKind.None));
        Assert.Equal("No kind", EntryKinds.ChoiceLabel(EntryKind.None));
    }
}
