using System.Diagnostics.CodeAnalysis;
using Keypaste.Core.Agents;

namespace Keypaste.Core.Tests;

/// <summary>This computer's agent rules as a test sets them, or a file that cannot be read.</summary>
internal sealed class FakeAgentRules : IAgentRules
{
    // What a search's question keeps is written on another thread, and never puts back what a test has replaced since.
    private readonly Lock _lock = new();

    internal AgentRules Rules
    {
        get
        {
            lock (_lock)
            {
                return field;
            }
        }

        set
        {
            lock (_lock)
            {
                field = value;
            }
        }
    } = TestRules.Open;

    /// <summary>When set, the rules cannot be read, for this reason.</summary>
    internal string? Unreadable { get; set; }

    /// <summary>Why the rules are ignored, until they start over.</summary>
    public string? Ignored { get; set; }

    /// <summary>Run once, as the rules are next read, for what happens while a request is being decided.</summary>
    internal Action? NextRead { get; set; }

    public bool TryChange(Func<AgentRules, AgentRules> change, out string problem)
    {
        lock (_lock)
        {
            Rules = change(Rules);
        }

        problem = string.Empty;
        return true;
    }

    public bool TryStartOver(string? said, out string problem)
    {
        (Rules, Ignored, problem) = (TestRules.Open, null, string.Empty);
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
