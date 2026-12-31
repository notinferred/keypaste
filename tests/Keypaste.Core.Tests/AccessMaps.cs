using Keypaste.Core.Agents;
using Keypaste.Core.Projects;

namespace Keypaste.Core.Tests;

/// <summary>The places of a vault that exists only as its records and items, each item linked to the projects its tags name, as keypaste leaves it.</summary>
internal static class AccessMaps
{
    internal static AccessMap Of(string vault, IReadOnlyList<ProjectRecord> records, IReadOnlyList<MappedItem> items, params string[] folders)
    {
        ProjectPlaces places = new(records);
        List<MappedItem> held = [.. items.Select(item => item.Held is null ? item with { Held = Linked(places, item) } : item)];
        return new AccessMap(Known(vault), new ProjectMemberships(records, () => [.. held.Select(item => item.Held!)]), held, folders.ToDictionary(folder => folder, folder => new MappedFolder($"name of {folder}", []), StringComparer.Ordinal));
    }

    /// <summary>The vault <see cref="Of"/> makes, as sentences know it; its ID is the text it goes by there.</summary>
    internal static KnownVault Known(string vault) => new(vault, vault, $"root of {vault}", $"path of {vault}");

    /// <summary>A real vault as sentences know it, under an ID a test can write down.</summary>
    internal static KnownVault Known(Vault vault, string id, Home.VaultIdentity identity) => new(id, identity.Key, vault.ReadAccessPlaces().Root, identity.Path);

    /// <summary>The defaults with values read, and what the person wrote in the vaults they know, each wide yes for everything.</summary>
    internal static AccessSentences Over(IReadOnlyList<KnownVault> vaults, IEnumerable<AccessSentence> written) =>
        AccessSentences.Defaults.Reading() with { Access = [.. AccessSentences.Defaults.Access, .. written.Select(said => said is { Answer: AccessRule.Allow, Kept: null, Place.IsWide: true } ? said with { Kept = TestRules.Everything } : said)], Vaults = vaults };

    /// <summary>The sentences with values read into the conversation, for a test about what is said of reading them.</summary>
    internal static AccessSentences Reading(this AccessSentences sentences, params Who[] own) =>
        sentences with { Reading = [new ReadingSentence("reading", Who.AllAgents, IsOn: true), .. own.Select(who => new ReadingSentence($"reading {who.Name}", who, IsOn: true))] };

    /// <summary>The sentences with everything found by every agent, for a test about something else.</summary>
    internal static AccessSentences Shown(this AccessSentences sentences) => sentences with { Seen = [.. sentences.Seen, new SightSentence("everything", Who.AllAgents, AccessPlace.Everywhere, Sight.Shown)] };

    /// <summary>A live project or stage of a real vault, by its ID, as a sentence written there names it.</summary>
    internal static AccessPlace PlaceIn(Vault vault, string key, string project, string? stage = null)
    {
        var memberships = ProjectMemberships.Read(vault);
        var id = memberships.IdsOf(project).Single();
        return new AccessPlace { Vault = key, Project = id, Stage = stage is null ? null : memberships.StageIdsOf(id, stage).Single() };
    }

    private static IdentifiedItem Linked(ProjectPlaces places, MappedItem item)
    {
        IdentifiedItem tagged = new(item.Id, item.Tags, null);
        List<ItemLink> links =
        [
            .. from named in tagged.Named
               from project in places.LiveNamed(named.Project).Take(1)
               from stage in project.LiveStages(named.Environment).Take(1)
               select new ItemLink(project.Id, stage.Id, ProjectMemberships.TagFor(tagged, named), LinkState.Member),
        ];
        return links.Count == 0 ? tagged : new IdentifiedItem(item.Id, item.Tags, new ItemIdentity(item.Id, 1, links));
    }
}
