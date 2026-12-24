using System.Runtime.CompilerServices;
using Xunit;

public class Tests
{
    static string Out([CallerFilePath] string p = "") => Path.Combine(Path.GetDirectoryName(p)!, "..", "..", "out", "cstest.json");

    [Fact]
    public void Sample()
    {
        var got = Environment.GetEnvironmentVariable("FAKE_SETTING") ?? "missing";
        File.WriteAllText(Out(), $"{{\"tp\":{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()},\"got\":\"{got}\"}}");
    }
}
