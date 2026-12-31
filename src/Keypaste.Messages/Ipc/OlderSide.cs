namespace Keypaste.Messages.Ipc;

/// <summary>Which of two keypaste programs that speak different wire versions is the older one, and so the one to update or start again.</summary>
public enum OlderSide
{
    /// <summary>The keypaste app, or another process holding the vault.</summary>
    App = 0,

    /// <summary>The program that asks it: an AI tool's bridge, a terminal command or a browser's relay.</summary>
    Caller = 1,
}

/// <summary>What a person is told when a program and the app are too far apart to talk, as the end of a sentence.</summary>
public static class OlderSides
{
    /// <summary>What to do when the app is the older one.</summary>
    public const string App = "the keypaste app is an older version; update it, or quit it and open it again if you already did";

    /// <summary>What to say when an app gives no answer to being attached to, as keypaste 1.0.2 and earlier give none to a later version.</summary>
    public const string NoAnswer = "the keypaste app did not answer; it may be an older version, so update it, or quit it and open it again if you already did";

    /// <summary>What an agent whose bridge is too old to be given a value is told, which every bridge since 1.1.0 shows as it is.</summary>
    internal const string BridgeToRestart = "this AI tool still uses an older keypaste, so it can't be given values; ask the person to restart this tool, then ask again";

    private const string _command = "this keypaste command is older than the app; update it to go on";

    private const string _browser = "the browser still uses an older keypaste; restart it to go on";

    /// <summary>What to do when the program that asks is the older one.</summary>
    /// <param name="request">Its request to attach, which says what it is.</param>
    /// <param name="tool">What an AI tool's bridge is called.</param>
    internal static string Caller(AttachRequest request, Func<AttachClient, string> tool) =>
        request.Browser is not null ? _browser
        : request.Client is { } client ? $"{tool(client)} still uses an older keypaste; restart it to go on"
        : _command;
}
