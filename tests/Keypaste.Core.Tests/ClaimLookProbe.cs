#pragma warning disable
using System.Diagnostics;
using Keypaste.Core.Ownership;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A throwaway measurement of the claim's look on Linux.</summary>
public sealed class ClaimLookProbe
{
    [Fact]
    public void Measure()
    {
        var mode = Environment.GetEnvironmentVariable("KEYPASTE_PROBE");
        if (mode == "trace") { for (var i = 0; i < 3; i++) { ClaimLook.ReadLockList(); } return; }
        if (mode != "look") { return; }

        var home = Directory.CreateTempSubdirectory("keypaste-probe-").FullName;
        var socket = Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + AppClaim.EndpointFor(home));
        File.WriteAllBytes(socket, []);
        using var stop = new CancellationTokenSource();
        var looking = Task.Run(() => { while (!stop.IsCancellationRequested) { _ = AppClaim.IsHeld(home); } });
        long rounds = 0, passes = 0, bigPasses = 0, missedBig = 0, missedSmall = 0, all4 = 0, noHome = 0, noFile = 0, noEndpoint = 0, notHeld = 0, denied = 0;
        var runs = new long[5];
        var bytes = new List<int>();
        var lines = new List<int>();
        var file = Path.Combine(home, VaultClaim.DirectoryName, AppClaim.FileName);
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromMinutes(5))
        {
            rounds++;
            if (!AppClaim.TryAcquire(home, out var claim)) { denied++; continue; }
            if (!claim.HoldsHome) { noHome++; }
            var inode = Inode(file);
            var missed = 0;
            for (var n = 0; n < 4; n++)
            {
                var list = ClaimLook.ReadLockList().ToArray();
                var size = list.Sum(line => line.Length + 1);
                bytes.Add(size); lines.Add(list.Length); passes++;
                var found = list.Any(line => line.Contains("FLOCK") && line.Contains("WRITE") && line.EndsWith(inode));
                if (size > 4000) { bigPasses++; missedBig += found ? 0 : 1; } else { missedSmall += found ? 0 : 1; }
                missed += found ? 0 : 1;
            }
            runs[missed]++;
            if (missed == 4) { all4++; }
            if (!File.Exists(file)) { noFile++; }
            if (!File.Exists(socket)) { noEndpoint++; }
            if (!AppClaim.IsHeld(home)) { notHeld++; }
            claim.Dispose();
        }
        stop.Cancel(); looking.Wait();
        bytes.Sort(); lines.Sort();
        int At(List<int> of, double part) => of[(int)((of.Count - 1) * part)];
        var said = $"PROBE rounds {rounds} passes {passes} | over 4000 bytes {bigPasses} missed {missedBig} | up to 4000 bytes missed {missedSmall} | rounds by misses 0-4: {string.Join(' ', runs)} | IsHeld false {notHeld} | not acquired {denied} no home {noHome} no claim file {noFile} no endpoint {noEndpoint} | bytes p50 {At(bytes, .5)} p90 {At(bytes, .9)} p99 {At(bytes, .99)} max {bytes[^1]} | entries p50 {At(lines, .5)} p99 {At(lines, .99)} max {lines[^1]}";
        File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? Path.GetTempPath(), "probe.txt"), said + "\n");
        File.Delete(socket);
        Directory.Delete(home, true);
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "stat")]
    private static extern int stat(byte[] path, byte[] status);

    private static string Inode(string path)
    {
        var status = new byte[256];
        stat(System.Text.Encoding.UTF8.GetBytes(path + "\0"), status);
        return $":{BitConverter.ToUInt64(status, 8)} 0 EOF";
    }
}
