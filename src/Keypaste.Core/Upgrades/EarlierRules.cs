using Keypaste.Core.Agents;

namespace Keypaste.Core.Upgrades;

/// <summary>What keypaste 1.0.2 and earlier set a rule for: a kind of field, a custom one by the item it is in.</summary>
internal enum EarlierCategory
{
    /// <summary>An item's password.</summary>
    Password = 0,

    /// <summary>A custom field no other category has.</summary>
    Custom = 1,

    /// <summary>A custom field of an item in a project.</summary>
    Variable = 2,

    /// <summary>A protected custom field of a card in no project.</summary>
    Card = 3,

    /// <summary>A protected custom field of an identity in no project.</summary>
    Identity = 4,

    /// <summary>An item's current one-time code.</summary>
    OneTimeCode = 5,

    /// <summary>An item's notes.</summary>
    Notes = 6,

    /// <summary>An item's attachments.</summary>
    Attachment = 7,
}

/// <summary>One of those rules. An agent's own answer for a field came first, then its rule, then every agent's.</summary>
/// <param name="Agent">The agent's name, or null for every agent.</param>
/// <param name="Category">What it is for.</param>
/// <param name="Rule">What it says.</param>
internal sealed record EarlierRule(string? Agent, EarlierCategory Category, AccessRule Rule);

/// <summary>What a rules file keypaste 1.0.2 or earlier wrote says, before its seal is checked.</summary>
/// <param name="Rules">Its rules by category.</param>
/// <param name="Agents">Its agents, each with its own run where one was set.</param>
/// <param name="Answers">Its Always allow and Always block answers.</param>
internal sealed record EarlierRules(IReadOnlyList<EarlierRule> Rules, IReadOnlyList<KnownAgent> Agents, IReadOnlyList<RememberedAnswer> Answers);
