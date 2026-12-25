using Keypaste.Core.Clients;
using Keypaste.Core.Install;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>What the app says of a tool it can't set up.</summary>
internal static class SetupWords
{
    /// <summary>Why a tool can't be used: its command is there but doesn't start, which Agents finds without starting it, or it is gone.</summary>
    internal static string NotFound(McpClient client, McpClientDetection detection) => client.Executable switch
    {
        { } command when detection.Program is not null => $"keypaste found {client.DisplayName}, but its {command} command doesn't start. Reinstall {client.DisplayName}, then try again.",
        { } command => $"{client.DisplayName} is not installed here: its {command} command was not found. Install it, then try again.",
        _ => $"{client.DisplayName} is not installed here.",
    };

    /// <summary>Why running a plan ended without doing it.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="result">How it ended, which isn't done.</param>
    internal static string WhyNot(McpSetupPlan plan, McpSetupResult result) => result.Status switch
    {
        McpSetupStatus.NotConnected => $"{plan.Client.DisplayName} is not connected; there is nothing to remove.",
        McpSetupStatus.NotInstalled => $"{plan.Client.DisplayName} could not be started, so nothing was changed. Check that it is installed, then try again.",
        McpSetupStatus.LinkFailed when plan.Steps.OfType<McpBridgeLink>().FirstOrDefault() is { } link =>
            LinkFailed(link, result),
        McpSetupStatus.Refused when plan.Client.Wiring == McpWiring.ConfigFile && result.Said is { } reason => Sentence(reason),
        _ => $"{plan.Client.DisplayName} refused" + (result.Said is { } said ? $": {said}" : "."),
    };

    /// <summary>Why keypaste couldn't make the link a tool starts it through.</summary>
    internal static string LinkFailed(McpBridgeLink link, McpSetupResult result) =>
        $"keypaste could not {link.Verb} {link.Link.LinkPath}: {result.Said}. Nothing else was changed. Correct that, then try again.";

    /// <summary>Why a tool that was set up doesn't start keypaste.</summary>
    internal static string CantStart(McpClient client, McpServerRegistration registration) =>
        $"{client.DisplayName} can't start keypaste from {registration.Server.Path}. Add it again, then restart {client.DisplayName}.";

    /// <summary>Why a tool that was set up doesn't reach the app.</summary>
    internal static string CantReach(McpClient client, string problem) =>
        $"{client.DisplayName} can't reach keypaste: {problem.TrimEnd('.')}. Add it again, then restart {client.DisplayName}.";

    /// <summary>Makes core's words a sentence. keypaste is written in lower case even where it begins one.</summary>
    internal static string Sentence(string text)
    {
        var opened = text.StartsWith(CliProgram.FileName, StringComparison.Ordinal) ? text : char.ToUpperInvariant(text[0]) + text[1..];
        return opened.EndsWith('.', StringComparison.Ordinal) ? opened : opened + ".";
    }
}
