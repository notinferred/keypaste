namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>Which records the activity log holds: whose, under Everyone's menu, or the refusals alone, under All events'.</summary>
internal enum LogFilter
{
    All,

    /// <summary>What agents and tokens asked for, and what came of it, approvals included; never the person's browser.</summary>
    Agents,

    /// <summary>What the person's paired browser asked for through keypaste's extension: pairings, fills and lookups.</summary>
    Browser,

    /// <summary>What the person did themselves: in their browser, shares, revoked links, bundles.</summary>
    You,

    /// <summary>Every refusal, whoever or whatever refused.</summary>
    Denied,
}
