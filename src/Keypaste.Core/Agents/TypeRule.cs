namespace Keypaste.Core.Agents;

/// <summary>How an agent's request is answered.</summary>
public enum AccessRule
{
    /// <summary>A person is asked each time, Deny or Allow once.</summary>
    Ask = 0,

    /// <summary>Released without asking, and logged.</summary>
    Allow = 1,

    /// <summary>Refused without asking.</summary>
    Block = 2,
}

/// <summary>What a rule names: a field type, or a one-time code's setup key, which a rule decides apart from its current code.</summary>
/// <param name="Type">The type.</param>
/// <param name="SetupKey">Whether the rule is for a <see cref="FieldType.OneTimeCode"/> field's setup key itself.</param>
public readonly record struct RuledType(FieldType Type, bool SetupKey = false)
{
    /// <summary>How a rule for a one-time code's setup key is written.</summary>
    public const string SetupKeyToken = "setup-key";

    /// <summary>Every target a rule can name, in the type menu's order, the setup key after the one-time code; a Reference is ruled by its source.</summary>
    public static IReadOnlyList<RuledType> All { get; } =
    [
        .. FieldTypes.All
            .Where(descriptor => descriptor.Type != FieldType.Reference)
            .SelectMany(descriptor => descriptor.Type == FieldType.OneTimeCode
                ? new[] { new RuledType(descriptor.Type), new RuledType(descriptor.Type, SetupKey: true) }
                : [new RuledType(descriptor.Type)]),
    ];

    /// <summary>
    /// Whether only a rule naming this target, set in the app with a confirmation, gives more than its default: true for a setup key,
    /// a Private key and a Passkey, whose release form gives nothing of the stored value, so a rule for every type never releases them.
    /// </summary>
    public bool NamedOnly => SetupKey || FieldTypes.Of(Type).Release is ReleaseForm.Never or ReleaseForm.UseUnseen;

    /// <summary>The rule that holds until the person sets one: the type's default, and Block for a setup key.</summary>
    public AccessRule Default => SetupKey ? AccessRule.Block : FieldTypes.Of(Type).DefaultRule;

    /// <summary>What a release under an Ask or an Allow carries: the stored value for a target only a named rule loosens, otherwise the type's release form.</summary>
    public ReleaseForm Release => NamedOnly ? ReleaseForm.Value : FieldTypes.Of(Type).Release;

    /// <summary>How <c>agents.toml</c> and <c>keypaste agents set</c> write it: the type's token, or <see cref="SetupKeyToken"/>.</summary>
    public string Token => SetupKey ? SetupKeyToken : FieldTypes.Token(Type);

    /// <summary>Its name in the singular, lower-case but for URL, as a prompt or a log line names it.</summary>
    public string One => SetupKey ? "one-time code's setup key" : FieldTypes.Word(Type);

    /// <summary>Its name in the plural, as a rule's sentence names it.</summary>
    public string Shown => SetupKey ? "one-time codes' setup keys" : FieldTypes.Words(Type);

    /// <summary>Reads a token as <see cref="Token"/> writes it.</summary>
    /// <param name="token">The token.</param>
    /// <param name="target">The target, when it names one.</param>
    /// <returns>Whether it names a target in <see cref="All"/>.</returns>
    public static bool TryParse(string? token, out RuledType target)
    {
        target = default;

        if (string.Equals(token, SetupKeyToken, StringComparison.Ordinal))
        {
            target = new RuledType(FieldType.OneTimeCode, SetupKey: true);
            return true;
        }

        if (FieldTypes.TryParse(token, out var type) && type != FieldType.Reference)
        {
            target = new RuledType(type);
            return true;
        }

        return false;
    }
}

/// <summary>One rule a person set: for a type or every type, an agent or Every agent, and optionally this vault and a project.</summary>
/// <param name="Type">The target it names, or null for every type, which never loosens a <see cref="RuledType.NamedOnly"/> target.</param>
/// <param name="Agent">The agent's name, or null for Every agent.</param>
/// <param name="ThisVault">Whether it holds for this vault alone, more specific than one written alike into every vault's rules.</param>
/// <param name="Project">The project it holds in, or null for every item.</param>
/// <param name="Rule">Ask, Allow or Block.</param>
public sealed record TypeRule(RuledType? Type, string? Agent, bool ThisVault, string? Project, AccessRule Rule)
{
    /// <summary>How specific it is: an agent first, then a project, then this vault, then a type, so the most specific rule decides.</summary>
    public int Specificity => (Agent is null ? 0 : 8) + (Project is null ? 0 : 4) + (ThisVault ? 2 : 0) + (Type is null ? 0 : 1);

    /// <summary>Whether it covers the same requests as another rule, which one rule replaces.</summary>
    /// <param name="other">The other rule.</param>
    /// <returns>True when type, agent, vault and project are the same.</returns>
    public bool SameScope(TypeRule other) =>
        other is not null
        && Type == other.Type
        && string.Equals(Agent, other.Agent, StringComparison.Ordinal)
        && ThisVault == other.ThisVault
        && string.Equals(Project, other.Project, StringComparison.Ordinal);

    /// <summary>What it covers, in keypaste's words, such as <c>secrets for Claude Code in project acme</c>.</summary>
    public string Scope =>
        $"{Type?.Shown ?? "every type"} for {Agent ?? "every agent"}{(Project is null ? string.Empty : $" in project {Project}")}{(ThisVault ? " in this vault" : string.Empty)}";
}

/// <summary>A field's type as a person set or confirmed it in this computer's app, so a looser type written anywhere else keeps the stricter rule.</summary>
/// <param name="Item">The item's UUID as hex, lower-case.</param>
/// <param name="Field">The custom field's name.</param>
/// <param name="Type">The type confirmed.</param>
public sealed record ConfirmedType(string Item, string Field, FieldType Type);
