using System.Globalization;
using Keypaste.Core.Processes;

namespace Keypaste.Core.Removal;

/// <summary>
/// How <c>keypaste uninstall</c> asks the desktop app installed beside it about the quick unlock keys only the app reaches: the app's
/// flag for that kind of key, followed by <see cref="ReadAction"/> or <see cref="DeleteAction"/>, answered without a window in these exit codes.
/// </summary>
/// <remarks>
/// <see cref="WindowsHelloKeyThroughApp"/> asks after the Windows Hello key and <see cref="TouchIdKeysThroughApp"/> after the Touch ID keys;
/// the app's answer to each is the same: <see cref="PresentOrGone"/>, <see cref="Absent"/>, or <see cref="Failed"/> with the reason on standard error.
/// </remarks>
public static class KeyThroughApp
{
    /// <summary>Asks whether any key is there.</summary>
    public const string ReadAction = "read";

    /// <summary>Deletes every key.</summary>
    public const string DeleteAction = "delete";

    /// <summary>A key is there, or the delete left none.</summary>
    public const int PresentOrGone = 0;

    /// <summary>There is no key: a code no failure of the app's gives, unlike 1 and 70, nor a runtime's or a signal's, so only a real answer reads as none.</summary>
    public const int Absent = 40;

    /// <summary>The system did not answer; standard error says why.</summary>
    public const int Failed = 2;

    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(30);

    /// <summary>Runs <paramref name="app"/> with <paramref name="flag"/> and <paramref name="action"/>.</summary>
    internal static ProcessResult Run(IProcessRunner runner, string app, string flag, string action) =>
        runner.Run(app, [flag, action], stdin: null, Encoding.UTF8, _bound);

    /// <summary>Why a run of <paramref name="app"/> gave no answer, in the app's own words when it gave them.</summary>
    internal static string Problem(string app, ProcessResult result) => result switch
    {
        { ToolFound: false } => $"{app} could not be started",
        { ExitCode: -1, StandardError: "timed out" } => $"{Path.GetFileName(app)} did not answer in time",
        { ExitCode: Failed, StandardError: { } said } when said.Trim() is { Length: > 0 } reason => reason,
        _ => $"{Path.GetFileName(app)} exited {result.ExitCode.ToString(CultureInfo.InvariantCulture)}",
    };
}
