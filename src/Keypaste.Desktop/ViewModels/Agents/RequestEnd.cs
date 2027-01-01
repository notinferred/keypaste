namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>How a request ended while the settings that decide it were open.</summary>
internal enum RequestEnd
{
    /// <summary>It was given.</summary>
    WentThrough = 0,

    /// <summary>It was allowed after the agent's call had stopped waiting, so it is given when the agent asks again.</summary>
    GoesThroughWhenAskedAgain = 1,

    /// <summary>It was refused.</summary>
    Refused = 2,

    /// <summary>Nobody decided it in time.</summary>
    RanOut = 3,
}
