using Keypaste.Core.Approval;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;

namespace Keypaste.Desktop.Prompts;

/// <summary>
/// The prompt on screen and the notice, which every open vault's channel shares, so a prompt brought forward or
/// asked about is the one in front of the person, whichever vault asked.
/// </summary>
/// <param name="clock">The clock the arming delay runs on.</param>
/// <param name="turns">The one queue every open vault's requests wait their turn in, or null to count none behind the prompt on screen.</param>
internal sealed class SharedPromptScreen(TimeProvider clock, PromptTurns? turns = null) : IPromptScreen
{
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    // Read and written on the UI thread only.
    internal WindowApprovalChannel.Showing? Showing { get; set; }

    // Requests asked on any thread whose prompts the UI thread has not yet taken up.
    internal int Queued;

    /// <summary>The one queue every open vault's requests wait their turn in, which the prompt on screen counts behind it; null counts none.</summary>
    internal PromptTurns? Turns { get; } = turns;

    // Where the last prompt was when it came down with others waiting, so the next opens there; read and written on the UI thread only.
    internal Avalonia.PixelPoint? Left { get; set; }

    /// <inheritdoc/>
    public bool IsAsking => Volatile.Read(ref Queued) > 0 || Showing is { Request.IsAnswered: false };

    /// <inheritdoc/>
    /// <remarks>The allows arm again <see cref="PromptViewModel.ArmingDelay"/> later.</remarks>
    public bool BringForward()
    {
        UiThread.VerifyAccess();

        if (Showing is not { } showing || showing.Request.IsAnswered)
        {
            return false;
        }

        showing.Request.Disarm();
        showing.Window.BringForward();
        _ = ArmAsync(showing.Request, showing.Window, showing.Withdrawn);
        return true;
    }

    /// <summary>Arms the prompt a second from now, unless it has been disarmed since or has not got focus, when its activation arms it a second after that.</summary>
    internal async Task ArmAsync(PromptViewModel request, PromptWindow window, CancellationToken cancellationToken)
    {
        var arming = request.Arming;

        try
        {
            await Task.Delay(PromptViewModel.ArmingDelay, _clock, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        UiThread.Post(() =>
        {
            if (window.IsActive)
            {
                request.Arm(arming);
            }
        });
    }
}
