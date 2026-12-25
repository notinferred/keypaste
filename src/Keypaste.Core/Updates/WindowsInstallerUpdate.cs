using System.Globalization;
using Keypaste.Core.Install;
using Keypaste.Core.Processes;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Updates;

/// <summary>
/// Readies a release's MSI on Windows: its Authenticode signature must be valid and name the running program's
/// publisher, and then a script installs it with <c>msiexec</c> once the app has quit and opens the new version.
/// </summary>
/// <remarks>
/// The publisher is the signing certificate's subject and, where the running program's certificate carries one, the
/// identity-validation usage Microsoft's Artifact Signing puts on every certificate of one validated identity, so a
/// renewed certificate of the same publisher matches and another publisher of the same name does not. The MSI's own
/// major upgrade removes the earlier version only once the new one commits.
/// </remarks>
internal sealed class WindowsInstallerUpdate(IProcessRunner runner, IUpdateLauncher launcher, string systemRoot) : IPlatformUpdate
{
    /// <summary>The usage prefix of Artifact Signing's identity-validation OIDs.</summary>
    internal const string IdentityUsagePrefix = "1.3.6.1.4.1.311.97.";

    private static readonly TimeSpan _toolTime = TimeSpan.FromMinutes(2);

    // Absolute, so no folder on PATH can answer as either; joined with Windows's separator whatever runs the tests.
    internal static string PowerShellIn(string systemRoot) => systemRoot.TrimEnd('\\') + @"\System32\WindowsPowerShell\v1.0\powershell.exe";

    internal static string MsiexecIn(string systemRoot) => systemRoot.TrimEnd('\\') + @"\System32\msiexec.exe";

    internal string PowerShell => PowerShellIn(systemRoot);

    internal string Msiexec => MsiexecIn(systemRoot);

    /// <inheritdoc/>
    public UpdateInstall Prepare(string package, SemanticVersion version, UpdateTarget target, string staging)
    {
        var running = Signature(target.InstalledPath);

        if (running is not { Status: "Valid", Subject: { Length: > 0 } })
        {
            return UpdateInstall.Refused(UpdateRefusal.UnsignedRunningCopy);
        }

        var update = Signature(package);

        if (update.Status != "Valid")
        {
            return UpdateInstall.Refused(UpdateRefusal.SignatureInvalid);
        }

        if (!string.Equals(update.Subject, running.Subject, StringComparison.Ordinal)
            || (running.Identity.Count > 0 && !running.Identity.SetEquals(update.Identity)))
        {
            return UpdateInstall.Refused(UpdateRefusal.WrongPublisher);
        }

        return UpdateInstall.Ready((processId, reopen) => launcher.Start(
            PowerShell,
            ["-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command", FinishScript(processId, package, target.InstalledPath, reopen)]));
    }

    /// <inheritdoc/>
    /// <remarks>The MSI waits under keypaste's home, which the updater empties itself; nothing is left beside the program.</remarks>
    public void RemovePrepared(UpdateTarget target)
    {
    }

    /// <summary>Waits for the app to end, installs the MSI with progress and no questions, then, when <paramref name="reopen"/>, opens the program, new or, if the install failed, old.</summary>
    internal string FinishScript(int processId, string package, string program, bool reopen) =>
        $"Wait-Process -Id {processId.ToString(CultureInfo.InvariantCulture)} -ErrorAction SilentlyContinue; "
        + $"Start-Process -FilePath {Quoted(Msiexec)} -ArgumentList @('/i', {Quoted("\"" + package + "\"")}, '/passive', '/norestart') -Wait"
        + (reopen ? $"; Start-Process -FilePath {Quoted(program)}" : string.Empty);

    /// <summary>A PowerShell string literal of <paramref name="text"/>: single quotes, each quote character PowerShell reads as one doubled.</summary>
    internal static string Quoted(string text)
    {
        var builder = new System.Text.StringBuilder("'", text.Length + 2);

        foreach (var c in text)
        {
            builder.Append(c);

            if (c is '\'' or '‘' or '’' or '‚' or '‛')
            {
                builder.Append(c);
            }
        }

        return builder.Append('\'').ToString();
    }

    private Signed Signature(string path)
    {
        var script =
            $"$s = Get-AuthenticodeSignature -LiteralPath {Quoted(path)}; 'status=' + $s.Status; "
            + "if ($s.SignerCertificate) { 'subject=' + $s.SignerCertificate.Subject; foreach ($e in $s.SignerCertificate.EnhancedKeyUsageList) { 'usage=' + $e.ObjectId } }";
        var shown = runner.Run(PowerShell, ["-NoProfile", "-NonInteractive", "-Command", script], null, new UTF8Encoding(false), _toolTime);

        if (!shown.Succeeded)
        {
            return new Signed(null, null, []);
        }

        string? status = null;
        string? subject = null;
        HashSet<string> identity = new(StringComparer.Ordinal);

        foreach (var line in shown.StandardOutput.Split('\n').Select(line => line.TrimEnd('\r')))
        {
            if (line.StartsWith("status=", StringComparison.Ordinal))
            {
                status = line["status=".Length..];
            }
            else if (line.StartsWith("subject=", StringComparison.Ordinal))
            {
                subject = line["subject=".Length..];
            }
            else if (line.StartsWith("usage=" + IdentityUsagePrefix, StringComparison.Ordinal))
            {
                identity.Add(line["usage=".Length..]);
            }
        }

        return new Signed(status, subject, identity);
    }

    private sealed record Signed(string? Status, string? Subject, HashSet<string> Identity);
}
