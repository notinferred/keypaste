namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What an agent gets in one environment, in words and by its colour.</summary>
/// <param name="Environment">The environment, fit to show.</param>
/// <param name="Words">The answer.</param>
/// <param name="IsAsked">Whether a person is asked.</param>
/// <param name="IsBlocked">Whether it gets nothing.</param>
/// <param name="IsSame">Whether it is what all agents get.</param>
/// <param name="Label">The agent, the environment and the answer together.</param>
internal sealed record ProjectAgentColumn(string Environment, string Words, bool IsAsked, bool IsBlocked, bool IsSame, string Label)
{
    internal bool IsAllowed => !IsAsked && !IsBlocked && !IsSame;
}
