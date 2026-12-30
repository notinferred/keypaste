using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Keypaste.Browser;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;

namespace Keypaste.FakeBrowser;

/// <summary>
/// <c>Keypaste.FakeBrowser &lt;host&gt; chrome|edge|firefox [--id-key &lt;base64&gt;] [--within &lt;seconds&gt;] [action]...</c>: starts a
/// native messaging host as that browser starts KeePassXC-Browser's, exchanges keys, sends each action sealed, and prints each
/// answer as one line of JSON, opened where the host sealed it. It exits with the host's exit code once it has closed the host's
/// input, or with 124, ending the host, when the host has not answered everything within <c>--within</c>'s seconds.
/// </summary>
/// <remarks>
/// <para>
/// <c>associate</c> sends the session key and the identification key, as the extension pairs; <c>test-associate=&lt;id&gt;</c>
/// presents the pairing <c>id</c> with the identification key, as it checks one, and a bare <c>test-associate</c> the id the last
/// <c>associate</c> was answered with; <c>get-logins=&lt;url&gt;</c> asks for the names of a page's logins under the pairing last
/// presented, as the person's click on the field's key icon does, and <c>pick=&lt;url&gt;</c> asks for the first login the last
/// list named, as the person's pick in it does, both marked <c>triggerUnlock</c> and naming the pairing, so a locked keypaste unlocks
/// and finishes them. <c>totp=&lt;url&gt;</c> fills that login's one-time code; <c>generate=&lt;url&gt;</c> asks for a password, and
/// <c>generate=&lt;url&gt;|&lt;passwordrules&gt;</c> with the field's rules; <c>draft=&lt;url&gt;|&lt;username&gt;</c> keeps the last generated
/// password as a draft login; <c>save=&lt;url&gt;|&lt;username&gt;|&lt;password&gt;</c>, <c>update=…</c> and <c>choose=…</c> write the login
/// as the person answered in the bar, <c>update</c> naming the login the last list named; <c>discard=&lt;url&gt;</c> and
/// <c>undo=&lt;url&gt;</c> cancel the site's draft and take back the last write. Any other action is sent with nothing else in it. The identification key is
/// <c>--id-key</c>'s, so two runs can pair and then check, or a fresh one. A host may be any program that speaks the protocol,
/// <c>keepassxc-proxy</c> included, which drops what it cannot hand KeePassXC, hence <c>--within</c>.
/// </para>
/// <para>
/// <c>find chrome|chromium|edge|brave|firefox|librewolf</c> with the user's folders and registry root instead finds the host as that
/// browser finds <c>com.keypaste.browser</c> for keypaste's extension, and starts the program its manifest names as that
/// browser does: on Windows through the key's manifest, Chrome's family through <c>cmd</c>. It prints <c>found &lt;manifest&gt;</c>
/// on standard error, and exits 20 when no manifest is where the browser looks and 21 when the browser would refuse it.
/// </para>
/// </remarks>
internal static class Program
{
    private const string _usage =
        "usage: Keypaste.FakeBrowser <host> chrome|edge|firefox [--id-key <base64>] [--within <seconds>] [action | test-associate=<id> | get-logins=<url> | pick=<url>\n" +
        "                            | totp=<url> | generate=<url>[|<rules>] | draft=<url>|<user> | save|update|choose=<url>|<user>|<password> | discard=<url> | undo=<url>]...\n" +
        "       Keypaste.FakeBrowser find chrome|chromium|edge|brave|firefox|librewolf --home <dir> --config-home <dir> --app-data <dir>\n" +
        "                            --local-app-data <dir> --registry-root <key> [--id-key <base64>] [--within <seconds>] [action]...";

    private static async Task<int> Main(string[] args)
    {
        var finding = args is ["find", ..];

        if (args is not [var host, var browser, .. var rest])
        {
            return await UsageAsync().ConfigureAwait(false);
        }

        using var fresh = NaclBox.NewKeyPair();
        var identificationKey = Convert.ToBase64String(fresh.PublicKey);
        var within = Timeout.InfiniteTimeSpan;
        var folders = new Dictionary<string, string>(StringComparer.Ordinal);

        while (rest is [var option, var value, .. var after] && option.StartsWith("--", StringComparison.Ordinal))
        {
            switch (option)
            {
                case "--id-key":
                    identificationKey = value;
                    break;
                case "--within" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds):
                    within = TimeSpan.FromSeconds(seconds);
                    break;
                case "--home" or "--config-home" or "--app-data" or "--local-app-data" or "--registry-root" when finding:
                    folders[option] = value;
                    break;
                default:
                    return await UsageAsync().ConfigureAwait(false);
            }

            rest = after;
        }

        ProcessStartInfo start;

        if (finding)
        {
            if (!Enum.TryParse<HostBrowser>(browser, ignoreCase: true, out var found) || !folders.TryGetValue("--registry-root", out var registryRoot))
            {
                return await UsageAsync().ConfigureAwait(false);
            }

            var places = new HostPlaces(
                McpClientMachine.CurrentPlatform,
                folders.GetValueOrDefault("--home"),
                folders.GetValueOrDefault("--config-home"),
                folders.GetValueOrDefault("--app-data"),
                folders.GetValueOrDefault("--local-app-data"),
                registryRoot);

            var (started, refusal, code) = HostLookup.Find(places, found);

            if (started is null)
            {
                await Console.Error.WriteLineAsync(refusal).ConfigureAwait(false);
                return code;
            }

            start = started;
            host = start.FileName;
        }
        else if (BrowserLaunch.Arguments(browser, OperatingSystem.IsWindows()) is { } arguments)
        {
            start = new ProcessStartInfo(host);

            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }
        }
        else
        {
            return await UsageAsync().ConfigureAwait(false);
        }

        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.UseShellExecute = false;

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{host} did not start");
        using var client = new ExtensionClient(process.StandardInput.BaseStream, process.StandardOutput.BaseStream);
        var conversation = ConverseAsync(client, rest, identificationKey, CancellationToken.None);

        // A read of a pipe need not see a cancellation, so the host is ended instead, which ends the read.
        try
        {
            await conversation.WaitAsync(within).ConfigureAwait(false);
        }
        // Only the wait's own timeout means the host did not answer; a TimeoutException the conversation threw is its failure.
        catch (TimeoutException timeout) when (!ReferenceEquals(timeout, conversation.Exception?.InnerException))
        {
            await Console.Error.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{host} did not answer within {within.TotalSeconds:0} seconds")).ConfigureAwait(false);
            process.Kill(entireProcessTree: true);
            return 124;
        }

        process.StandardInput.Close();
        await process.WaitForExitAsync().ConfigureAwait(false);

        return process.ExitCode;
    }

    private static async Task<int> UsageAsync()
    {
        await Console.Error.WriteLineAsync(_usage).ConfigureAwait(false);
        return 2;
    }

    private static async Task ConverseAsync(ExtensionClient client, string[] requests, string identificationKey, CancellationToken cancellationToken)
    {
        await Console.Out.WriteLineAsync((await client.ChangePublicKeysAsync(cancellationToken).ConfigureAwait(false)).ToJsonString(), cancellationToken).ConfigureAwait(false);

        string? paired = null;
        string? listed = null;
        string? generated = null;
        string? written = null;

        foreach (var request in requests)
        {
            if (request.StartsWith("test-associate=", StringComparison.Ordinal))
            {
                paired = request["test-associate=".Length..];
            }

            var (verb, argument) = request.IndexOf('=', StringComparison.Ordinal) is > 0 and var equals ? (request[..equals], request[(equals + 1)..]) : (request, string.Empty);
            var parts = argument.Split('|');
            var url = parts[0];
            var unlocks = verb is "get-logins" or "pick" or "totp" or "generate";
            JsonObject Page(JsonObject fields)
            {
                fields["url"] = url;

                // keypaste's extension names its pairing with a request that may unlock, so a locked keypaste can finish it.
                fields["id"] = paired ?? string.Empty;
                fields["key"] = identificationKey;
                return fields;
            }

            var (action, fields) = verb switch
            {
                "associate" => ("associate", new JsonObject { ["key"] = client.PublicKey, ["idKey"] = identificationKey }),
                "test-associate" => ("test-associate", new JsonObject { ["id"] = paired ?? string.Empty, ["key"] = identificationKey }),
                "get-logins" => ("get-logins", Page([])),
                "pick" => ("get-login", Page(new JsonObject { ["uuid"] = listed ?? string.Empty })),
                "totp" => ("get-totp", Page(new JsonObject { ["uuid"] = listed ?? string.Empty })),
                "generate" => ("generate-password", Page(parts is [_, var rules, ..] ? new JsonObject { ["settings"] = "window", ["passwordrules"] = rules } : new JsonObject { ["settings"] = "window" })),
                "draft" => ("keep-draft", Page(new JsonObject { ["login"] = parts.ElementAtOrDefault(1) ?? string.Empty, ["generated"] = generated ?? string.Empty })),
                "save" or "update" or "choose" => ("set-login", Page(new JsonObject
                {
                    ["login"] = parts.ElementAtOrDefault(1) ?? string.Empty,
                    ["password"] = parts.ElementAtOrDefault(2) ?? string.Empty,
                    ["uuid"] = verb == "update" ? listed ?? string.Empty : string.Empty,
                    ["answer"] = verb,
                })),
                "discard" => ("discard-draft", Page([])),
                "undo" => ("undo-login", Page(new JsonObject { ["uuid"] = written ?? string.Empty })),
                _ => (request, (JsonObject?)null),
            };

            var answer = await client.RequestAsync(action, fields, ExtensionClient.NewNonce(), triggerUnlock: unlocks, cancellationToken).ConfigureAwait(false);

            if (verb == "get-logins" && answer.Message?["entries"] is JsonArray { Count: > 0 } entries)
            {
                listed = (string?)entries[0]?["uuid"];
            }

            // The person applies a password in keypaste's own window, and the page asks until they have.
            while (action == "generate-password" && (string?)answer.Message?["window"] is { } window)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(400), cancellationToken).ConfigureAwait(false);
                answer = await client.RequestAsync(action, Page(new JsonObject { ["window"] = window }), cancellationToken).ConfigureAwait(false);
            }

            if (action == "generate-password" && (string?)answer.Message?["generated"] is { } kept)
            {
                generated = kept;
            }

            if (action == "set-login" && (string?)answer.Message?["uuid"] is { } uuid)
            {
                written = uuid;
            }

            // The extension checks a pairing it has just made under the id the host answered, as this does for a bare test-associate.
            if (action == "associate" && (string?)answer.Message?["id"] is { } id)
            {
                paired = id;
            }

            await Console.Out.WriteLineAsync((answer.Message ?? answer.Reply).ToJsonString(), cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>The arguments each browser starts KeePassXC-Browser's native messaging host with.</summary>
public static class BrowserLaunch
{
    /// <summary>The arguments <paramref name="browser"/> passes, or null for a browser this fake does not stand in for.</summary>
    /// <param name="browser"><c>chrome</c>, <c>edge</c>, <c>firefox</c> or <c>librewolf</c>.</param>
    /// <param name="windows">Whether to pass them as on Windows, where Chrome adds the window it was called from.</param>
    /// <returns>The arguments, without the program.</returns>
    public static string[]? Arguments(string browser, bool windows) => browser switch
    {
        "chrome" => Chromium(BrowserIdentity.ChromeWebStore, windows),
        "edge" => Chromium(BrowserIdentity.EdgeAddOns, windows),
        "firefox" or "librewolf" => [Path.Combine(AppContext.BaseDirectory, "com.keypaste.browser.json"), BrowserIdentity.FirefoxAddOns.Caller],
        _ => null,
    };

    // A service worker calls from no window, which Chrome passes as 0.
    private static string[] Chromium(BrowserIdentity identity, bool windows) => windows ? [identity.Caller, "--parent-window=0"] : [identity.Caller];
}
