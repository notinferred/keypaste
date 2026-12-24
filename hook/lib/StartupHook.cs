using System;
using System.Diagnostics;
using System.IO;

internal class StartupHook
{
    public static void Initialize()
    {
        var mode = Environment.GetEnvironmentVariable("EE_HOOK_MODE");
        var log = Environment.GetEnvironmentVariable("EE_HOOK_LOG");
        if (!string.IsNullOrEmpty(log))
            File.WriteAllText(Path.Combine(log, Guid.NewGuid() + ".txt"), string.Join(" ", Environment.GetCommandLineArgs()));
        if (mode == "throw") throw new InvalidOperationException("locked");
        if (mode == "if-missing" && Environment.GetEnvironmentVariable("FAKE_SETTING") != null) return;
        Environment.SetEnvironmentVariable("FAKE_SETTING", "FAKE_VALUE_123_hook");
    }
}
