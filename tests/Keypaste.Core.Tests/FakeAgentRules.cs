using System.Diagnostics.CodeAnalysis;
using Keypaste.Core.Agents;

namespace Keypaste.Core.Tests;

/// <summary>This computer's agent rules as a test sets them, or a file that cannot be read.</summary>
internal sealed class FakeAgentRules : IAgentRules
{
    internal AgentRules Rules { get; set; } = AgentRules.Defaults;

    /// <summary>When set, the rules cannot be read, for this reason.</summary>
    internal string? Unreadable { get; set; }

    /// <summary>Why the rules are ignored, until they start over.</summary>
    public string? Ignored { get; set; }

    /// <summary>Run once, as the rules are next read, for what happens while a request is being decided.</summary>
    internal Action? NextRead { get; set; }

    public bool TryChange(Func<AgentRules, AgentRules> change, out string problem)
    {
        Rules = change(Rules);
        problem = string.Empty;
        return true;
    }

    public bool TryStartOver(string? said, out string problem)
    {
        (Rules, Ignored, problem) = (AgentRules.Defaults, null, string.Empty);
        return true;
    }

    public bool TryRead([NotNullWhen(true)] out AgentRules? rules, out string problem)
    {
        var next = NextRead;
        NextRead = null;
        next?.Invoke();
        rules = Unreadable is null ? Rules : null;
        problem = Unreadable ?? string.Empty;
        return rules is not null;
    }
}
