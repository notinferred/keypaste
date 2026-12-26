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

/// <summary>A person's Always allow or Always block for one agent and one item's field.</summary>
/// <param name="Agent">The agent's name.</param>
/// <param name="Item">The item's UUID as hex.</param>
/// <param name="Field">What a request names within the item: a field, or an attachment.</param>
/// <param name="Rule">Allow or Block.</param>
internal sealed record EarlierAnswer(string Agent, string Item, RequestSubject Field, AccessRule Rule);

/// <summary>An agent such a file knows and its own run switch.</summary>
/// <param name="Agent">The agent's name.</param>
/// <param name="Run">Whether it might ask to run commands, or null where it followed every agent's.</param>
internal sealed record EarlierRun(string Agent, bool? Run);

/// <summary>What a rules file keypaste 1.0.2 or earlier wrote says, before its seal is checked.</summary>
/// <param name="Rules">Its rules by category.</param>
/// <param name="Agents">Its agents.</param>
/// <param name="Answers">Its Always allow and Always block answers.</param>
internal sealed record EarlierRules(IReadOnlyList<EarlierRule> Rules, IReadOnlyList<EarlierRun> Agents, IReadOnlyList<EarlierAnswer> Answers)
{
    /// <summary>How many of its Allows, Always allows and picks gave something without asking, which nothing does from now on until the person says so again. Not a Block, which stays, nor the username, which 1.0.2 wrote as shown with nothing set.</summary>
    internal int Reset { get; init; }

    /// <summary>Whether it blocks anything, which stays as a Never.</summary>
    internal bool HasBlocks => Rules.Any(rule => rule.Rule == AccessRule.Block) || Answers.Any(answer => answer.Rule == AccessRule.Block);
}
