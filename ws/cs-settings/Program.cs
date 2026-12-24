using System.Runtime.CompilerServices;
long tp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
string Out([CallerFilePath] string p = "") => Path.Combine(Path.GetDirectoryName(p)!, "..", "..", "out");
var got = Environment.GetEnvironmentVariable("FAKE_SETTING") ?? "missing";
File.WriteAllText(Path.Combine(Out(), (args.Length > 0 ? args[0] : "cs-noarg") + ".json"), $"{{\"tp\":{tp},\"got\":\"{got}\"}}");
while (File.Exists(Path.Combine(Out(), "hold")) && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() < tp + 25000) Thread.Sleep(100);
