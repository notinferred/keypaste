using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What a screen says of one item, from its access read alone, is what the whole vault's access says of it: under made-up sentences about
/// items, folders, projects, stages and patterns, for every asker, action, stage and field, and after its folder or project is gone.
/// </summary>
[Trait("Level", "Integration")]
public sealed class OneItemsAccessTests : IDisposable
{
    private static readonly Who[] _askers = [Who.AllAgents, Who.Agent("claude-code"), Who.Agent("cursor")];
    private static readonly AccessActions[] _actions = [AccessActions.Read, AccessActions.Commands, AccessActions.WebRequests, AccessActions.Make];

    private readonly AccessVault _vault = new();

    public void Dispose() => _vault.Dispose();

    [Theory]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    public void An_item_read_alone_answers_as_it_does_in_the_whole_vault(int seed)
    {
        var random = new Random(seed);
        List<AskedKey> keys =
        [
            _vault.Key("shop", "dev", "API_KEY"), _vault.Key("shop", "prod", "API_KEY"), _vault.Key("shop", "prod", "TOKEN"), _vault.Key("blog", "dev", "TOKEN"),
            _vault.Login("Work", "Mail"), _vault.Login("Work/Bank", "Card"), _vault.Login("", "Loose"),
        ];
        var linked = new EntryName("Work", "Mail");
        Assert.True(_vault.Vault.SetFields(linked, [new FieldWrite("LOGIN_KEY", "{PASSWORD}"), new FieldWrite("OTHER", "made up")]));
        Assert.True(_vault.Vault.AddTag(linked, "env:shop:prod"));
        var answers = new HashSet<AccessRule>();

        for (var round = 0; round < 60; round++)
        {
            var sentences = _vault.Current.Sentences;

            for (var said = 0; said < 4; said++)
            {
                sentences = _vault.Read(sentences).With(Sentence(random, keys));
            }

            if (round == 40)
            {
                Assert.Equal(GroupOutcome.Deleted, _vault.Vault.DeleteGroup("Work/Bank"));
                Assert.True(_vault.Vault.RemoveTags(linked, ["env:shop:prod"]));
            }

            var whole = _vault.Read(sentences);

            foreach (var item in keys.Select(key => key.Item!))
            {
                var alone = _vault.ReadFor(sentences, item);
                Assert.Equal(whole.Askers, alone.Askers);
                Assert.Equal(whole.StagesOf(item), alone.StagesOf(item));

                var asked = from who in _askers
                            from action in _actions
                            from field in new[] { "API_KEY", "TOKEN", "LOGIN_KEY", "password", "OTHER" }
                            from stage in whole.StagesOf(item).Prepend(null)
                            select (who, action, field, stage);

                foreach (var (who, action, field, stage) in asked)
                {
                    var expected = whole.Request(who, action, item, RequestSubject.OfField(field), new RuledType(FieldType.Secret), stage)?.Decide(default);
                    Assert.Equal(expected, alone.Request(who, action, item, RequestSubject.OfField(field), new RuledType(FieldType.Secret), stage)?.Decide(default));
                    _ = expected is null || answers.Add(expected.Answer);
                }
            }
        }

        Assert.Equal(3, answers.Count);
    }

    private AccessSentence Sentence(Random random, List<AskedKey> keys)
    {
        var vault = _vault.Current.Vault;
        var item = keys[random.Next(keys.Count)];
        var place = _vault.Places[random.Next(_vault.Places.Count)];
        var where = random.Next(6) switch
        {
            0 => new AccessPlace { Vault = vault, Item = item.Item!.ToLowerInvariant() },
            1 => new AccessPlace { Vault = vault, Item = item.Item!.ToLowerInvariant(), Field = item.Field },
            2 => new AccessPlace { Vault = vault, Project = place.ProjectId, Stage = place.EnvironmentId },
            3 => new AccessPlace { Vault = vault, Project = place.ProjectId },
            4 when _vault.Folder("Work") is { } folder => new AccessPlace { Vault = vault, Folder = folder },
            _ => new AccessPlace { Vault = vault },
        };
        return new AccessSentence(AccessStatement.NewId(), _askers[random.Next(_askers.Length)], _actions[random.Next(_actions.Length)], where, null, (AccessRule)random.Next(3));
    }
}
