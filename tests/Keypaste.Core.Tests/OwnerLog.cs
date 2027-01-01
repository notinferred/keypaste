using System.Text.Json;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The audit log of an owner's home in a test's directory, open for it to record in, and the lines it holds.</summary>
internal sealed class OwnerLog : IDisposable
{
    /// <summary>Opens the log of a home.</summary>
    /// <param name="home">The owner's home directory.</param>
    internal OwnerLog(string home)
    {
        Path = KeypasteHome.AuditPath(home);
        Assert.True(AuditLog.TryOpen(Path, TimeProvider.System, out var log, out var error), error);
        Log = log;
    }

    internal string Path { get; }

    internal AuditLog Log { get; }

    /// <summary>How many lines are finished, for a test that waits for one: a line still being written has no line break yet.</summary>
    internal int FinishedLines() => Text().Count(character => character == '\n');

    /// <summary>The log's lines, once nothing writes to it: one left unfinished fails the test that reads it.</summary>
    internal List<JsonElement> Lines()
    {
        var text = Text();
        Assert.True(text.Length == 0 || text.EndsWith('\n'), "the log's last line is unfinished");
        return [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Parse)];

        static JsonElement Parse(string line)
        {
            using var document = JsonDocument.Parse(line);
            return document.RootElement.Clone();
        }
    }

    /// <summary>How the request of the last line was decided, which a refusal doesn't tell the agent.</summary>
    internal string? LastMethod => Lines()[^1].GetProperty("method").GetString();

    /// <summary>Why it was, which a refusal doesn't tell the agent either.</summary>
    internal string LastReason => Lines()[^1].GetProperty("reason").GetString()!;

    /// <summary>The log's text, read as a reader must while the owner holds it open, or nothing before it exists.</summary>
    internal string Text()
    {
        if (!File.Exists(Path))
        {
            return string.Empty;
        }

        using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);

        return reader.ReadToEnd();
    }

    public void Dispose() => Log.Dispose();
}
