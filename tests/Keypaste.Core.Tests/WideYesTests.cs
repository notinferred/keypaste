using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a wide Without asking keeps covering once the person changes what an agent can find.</summary>
[Trait("Level", "Unit")]
public sealed class WideYesTests
{
    private static readonly Who _claude = Who.Agent("claude-code");
    private static readonly AccessPlace _vault = new() { Vault = "vault" };

    private readonly AccessMap _map = AccessMaps.Of("vault", [], [new MappedItem("0a", new EntryName("work", "Bank"), [], []) { Kind = ItemKind.Login }]);

    /// <summary>Everything went unasked while only projects could be found. A login the person shows later is not what they said yes to.</summary>
    [Fact]
    public void A_kind_shown_after_the_yes_asks()
    {
        var given = _map.Follow(AccessSentences.Defaults).With(new AccessSentence("yes", _claude, AccessActions.Commands, _vault with { InSight = true }, null, AccessRule.Allow));
        var shown = SeenChoice.Everything.Keep(_map.Follow(given), _claude, _map.Places, _map.Follow);

        Assert.Equal(AccessRule.Ask, _map.Follow(shown).Request(_claude, AccessActions.Commands, "0a", "password", new RuledType(FieldType.Secret))!.Decide(default).Answer);
    }
}
