using Keypaste.Core.Online;

namespace Keypaste.Core.Updates;

/// <summary>The newest release dl.keypaste.com's feed names: what the app's check reads, and what <c>keypaste update</c> asks once.</summary>
/// <remarks>Reading it downloads and installs nothing; only <see cref="Updater"/> does, on the person's click in the app.</remarks>
public static class LatestRelease
{
    /// <summary>Asks the feed once, over a connection of its own.</summary>
    /// <param name="runningVersion">The running copy's version, the request's one detail.</param>
    /// <param name="internet">The program's way to the internet.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The feed, or null when nothing usable answered.</returns>
    public static Task<UpdateFeed?> AskAsync(string runningVersion, InternetAccess internet, CancellationToken ct) =>
        UpdateClient.OverOwnTransportAsync(runningVersion, internet, client => AskAsync(client, ct));

    internal static async Task<UpdateFeed?> AskAsync(UpdateClient client, CancellationToken ct)
    {
        var bytes = await client.ReadAsync(Updater.FeedPath, UpdateFeed.MaximumBytes, ct).ConfigureAwait(false);

        return bytes is not null && UpdateFeed.TryRead(bytes, out var feed) ? feed : null;
    }
}
