using System.Runtime.InteropServices;
Console.WriteLine($"RESULT managed={Environment.GetEnvironmentVariable("FAKE_SETTING") ?? "missing"} native={Marshal.PtrToStringAnsi(OperatingSystem.IsWindows() ? Native.Ucrt("FAKE_SETTING") : Native.Libc("FAKE_SETTING")) ?? "missing"}");
static class Native
{
    [DllImport("libc", EntryPoint = "getenv")] public static extern IntPtr Libc(string name);
    [DllImport("ucrtbase", EntryPoint = "getenv")] public static extern IntPtr Ucrt(string name);
}
