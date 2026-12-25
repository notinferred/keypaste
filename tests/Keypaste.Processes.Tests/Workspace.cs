using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>A vault as <c>keypaste init</c> makes one, the home its owner logs to and a log of the bridge's own, in a directory deleted with the test.</summary>
/// <remarks>
/// The vault is a copy of one this process creates once through <c>init</c>'s own <see cref="VaultCreation"/> at the token key-derivation cost,
/// so neither the workspace nor any keypaste call on it derives at the production cost; <c>InitTests</c> proves <c>init</c> writes that cost.
/// </remarks>
internal sealed class Workspace : IDisposable
{
    internal const string Master = "ci-process-master-pw";

    private static readonly Lazy<string> _template = new(CreateTemplate);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-processes-").FullName;

    internal Workspace()
    {
        Home = Path.Combine(_directory, "home");
        Directory.CreateDirectory(Home);
        Vault = Path.Combine(_directory, "vault.kdbx");
        BridgeLog = Path.Combine(_directory, "audit.jsonl");
        File.Copy(_template.Value, Vault);
    }

    internal string Home { get; }

    internal string Vault { get; }

    /// <summary>Where a bridge logs what reaches no owner.</summary>
    internal string BridgeLog { get; }

    /// <summary>Where the owner the home names logs what it answers.</summary>
    internal string OwnerLog => Path.Combine(Home, "audit.jsonl");

    /// <summary>Variables every process this workspace starts gets beside its home, such as a proxy a test watches.</summary>
    internal Dictionary<string, string> Also { get; } = [];

    internal Dictionary<string, string> Environment => new(Also) { ["KEYPASTE_HOME"] = Home };

    /// <summary>Stores <paramref name="secret"/> at <paramref name="entry"/> with the built keypaste.</summary>
    internal void Add(string entry, string secret) => Keypaste("set", Master, secret, entry, "--vault", Vault);

    /// <summary>Adds a login with its username and URL, as a browser's fill matches it: the password, then the rest.</summary>
    internal void AddLogin(string entry, string secret, string username, string url)
    {
        Add(entry, secret);
        Keypaste("set", Master, null, entry, "--username", username, "--url", url, "--vault", Vault);
    }

    /// <summary>Connects <c>ci-probe</c> in a vault through an app that holds it only for that, for a test whose own app is driven another way.</summary>
    internal void ConnectHere(string vault)
    {
        using var app = HeldApp.Hold(vault, Environment);
        app.ConnectHere();
        app.Quit();
        app.WaitFor("^shut down");
    }

    /// <summary>The owner's or bridge's log lines from <paramref name="after"/> on.</summary>
    internal static IReadOnlyList<JsonElement> Lines(string log, int after = 0) =>
        [.. Read(log).Skip(after).Select(line => JsonElement.Parse(line))];

    internal static int Count(string log) => Read(log).Count;

    /// <summary>The whole log, to show a value never reached it.</summary>
    internal static string Text(string log) => string.Join('\n', Read(log));

    // The process that writes a log keeps it open, which Windows lets another read only when that read shares writing.
    private static List<string> Read(string log)
    {
        if (!File.Exists(log))
        {
            return [];
        }

        using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return [.. reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r'))];
    }

    /// <summary>Runs the built keypaste with <paramref name="first"/> and any <paramref name="second"/> as the lines of its standard input, which must succeed.</summary>
    internal void Keypaste(string verb, string first, string? second, params string[] arguments)
    {
        using var run = RunningProcess.Start(Built.Keypaste, Environment, [verb, .. arguments]);
        run.Send(first);

        if (second is not null)
        {
            run.Send(second);
        }

        run.CloseInput();
        Assert.True(run.WaitForExit() == 0, $"keypaste {verb} failed: {string.Join('\n', run.Error)}");
    }

    private static string CreateTemplate()
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-processes-template-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A file still open on Windows keeps the template until the runner is cleaned.
            }
        };

        var template = Path.Combine(directory, "vault.kdbx");
        var outcome = ClaimedVault.TryCreate(template, Master, Master, out var created, out var failure);
        created?.Dispose();
        Assert.True(outcome == VaultCreationOutcome.Created, $"the template vault was not created: {outcome} {failure}");
        return template;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A killed process's files are freed on Windows only once it has gone; the temporary directory is left then.
        }
    }
}
