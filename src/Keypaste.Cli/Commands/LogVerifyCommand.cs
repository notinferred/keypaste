using System.CommandLine;
using Keypaste.Cli.Output;
using Keypaste.Core.Audit;
using Keypaste.Core.Ownership;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary><c>keypaste log verify</c> — whether the log is the log keypaste wrote.</summary>
/// <remarks>
/// <para>
/// <b>An absent file is an error here, and is not one for <c>keypaste log</c>.</b> Listing nothing
/// is a true answer about a machine no agent has used; verifying nothing is not an answer at all,
/// and a script that took exit 0 from a missing file as "the log is intact" would be reading a
/// reassurance out of an absence.
/// </para>
/// <para>
/// <b>A truncation is caught only against a hash kept elsewhere.</b> Deleting records from the
/// end leaves a chain that is internally perfect — there is no later record left to notice that
/// anything is gone — so no amount of checking inside the file can see it. The vault keeps the
/// log's latest line at each save, inside the encrypted file, which <c>--checkpoints</c> opens
/// without the app; <c>--expect</c> checks a hash the person kept themselves (THREATS.md T-5).
/// </para>
/// </remarks>
internal static class LogVerifyCommand
{
    private static readonly Option<string> _expect = Syntax.Value("--expect", "hash", "a hash from an earlier run, which the chain must still hold");

    private static readonly Option<bool> _checkpoints = Syntax.Flag("--checkpoints", "open the vault and check the lines and checkpoints it signed and the line it saw at its last save");

    private static readonly Option<bool> _accept = Syntax.Flag("--accept", "with --checkpoints, keep this log as the vault's anchor after a check against it failed");

    internal static CliVerb Command { get; } = new("verify", "check the whole chain and report it in full", Execute)
    {
        _expect, _checkpoints, _accept, CliOptions.AuditLog, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(context);

        var expected = line.GetValue(_expect);
        if (expected is not null && !AuditChainVerifier.IsHash(expected))
        {
            context.Stderr.WriteLine(
                "keypaste log verify: --expect takes a hash from an earlier run - 64 lowercase hex characters");

            return CliApp.ExitUsageError;
        }

        var path = LogCommand.Resolve(line.GetValue(CliOptions.AuditLog), context);

        var withVault = line.GetValue(_checkpoints);
        var json = line.GetValue(CliOptions.Json);

        if (!File.Exists(path) && !withVault)
        {
            return NoLog(path, context);
        }

        if (!withVault)
        {
            return Report(AuditChainVerifier.Verify(path, expected), path, json, context);
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var vaultPath, out var locateError))
        {
            context.Stderr.WriteLine($"keypaste log verify: {locateError}");
            return CliApp.ExitUsageError;
        }

        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        var accept = line.GetValue(_accept);

        // Accepting saves the vault, so it takes the vault's claim as an edit does; checking only reads it.
        return accept ? VaultSession.OpenHeld(vaultPath, line, context, Check) : VaultSession.Open(vaultPath, line, context, Check);

        int Check(Core.Vault vault)
        {
            var kept = AuditAnchor.Read(vault, home);

            if (!File.Exists(path))
            {
                if (kept is null)
                {
                    return NoLog(path, context);
                }

                context.ConsoleStyle.Alarm(context.Stderr, "The log this vault saw is gone.");

                if (json)
                {
                    CliJson.WriteObject(context.Stdout, writer =>
                    {
                        writer.WriteString("path", path);
                        writer.WriteString("verdict", "missing");
                        writer.WriteBoolean("tampered", true);
                        writer.WriteString("anchor_check", EditJson.Snake(nameof(AuditAnchorCheck.Missing)));
                    });
                }
                else
                {
                    context.Stdout.WriteLine(AuditText.Kept(AuditAnchorCheck.Missing));
                }

                return CliApp.ExitTamperDetected;
            }

            var key = AuditCheckpointKey.Read(vault, VaultIdentity.Of(home, vaultPath));

            if (key is null)
            {
                context.Stderr.WriteLine("keypaste log verify: this vault holds no audit key yet, so no signature was checked and its owner compacts no log until a save gives it one");
            }

            var report = AuditChainVerifier.Verify(path, expected, key is null ? [] : [key], kept);

            if (key is not null)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(key.Key);
            }

            var exit = Report(report, path, json, context);

            if (accept && AuditText.Fails(report.AnchorCheck) && report.Verdict != AuditChainVerdict.Broken)
            {
                AuditAnchor.Write(vault, home, path, acknowledged: true, out _);
                vault.Save();
                (json ? context.Stderr : context.Stdout).WriteLine("The vault now keeps this log's latest record as its anchor.");
                return CliApp.ExitSuccess;
            }

            return exit;
        }
    }

    private static int Report(AuditChainReport report, string path, bool json, CliContext context)
    {
        if (report.Verdict == AuditChainVerdict.Unreadable)
        {
            context.Stderr.WriteLine($"keypaste log verify: {path} could not be read: {report.Error}");
            return CliApp.ExitInternalError;
        }

        var lost = report.Anchored == false;
        var cut = AuditText.Fails(report.AnchorCheck);
        var broken = report.Verdict == AuditChainVerdict.Broken;

        if (broken)
        {
            context.ConsoleStyle.Alarm(context.Stderr, "This log has been tampered with.");
        }
        else if (lost)
        {
            context.ConsoleStyle.Alarm(context.Stderr, "The record you anchored to is gone.");
        }
        else if (cut)
        {
            context.ConsoleStyle.Alarm(context.Stderr, "Records this vault saw are missing from the log.");
        }

        if (json)
        {
            WriteJson(context, report, broken || lost || cut);
        }
        else
        {
            foreach (var written in AuditText.Verdict(report))
            {
                context.Stdout.WriteLine(written);
            }
        }

        return broken || lost || cut ? CliApp.ExitTamperDetected : CliApp.ExitSuccess;
    }

    /// <summary>The report as one object, every count and finding the text verdict states.</summary>
    private static void WriteJson(CliContext context, AuditChainReport report, bool tampered) =>
        CliJson.WriteObject(context.Stdout, writer =>
        {
            writer.WriteString("path", report.Path);
            writer.WriteString("verdict", EditJson.Snake(report.Verdict.ToString()));
            writer.WriteBoolean("tampered", tampered);
            writer.WriteNumber("records", report.Records);
            writer.WriteNumber("newer", report.Newer);
            writer.WriteNumber("latest_sequence", report.LatestSequence);
            writer.WriteString("latest_hash", report.LatestHash);
            writer.WriteBoolean("unfinished", report.Unfinished);
            writer.WriteBoolean("rewritten", report.Rewritten);
            Nullable(writer, "anchored", report.Anchored);
            writer.WriteNumber("checkpoints", report.Checkpoints);
            Nullable(writer, "signed_checkpoints", report.SignedCheckpoints);
            Nullable(writer, "signed_records", report.SignedRecords);
            writer.WriteNumber("unsigned_records", report.UnsignedRecords);
            writer.WriteNumber("other_vault_records", report.OtherVaultRecords);
            writer.WriteString("anchor_check", EditJson.Snake(report.AnchorCheck.ToString()));
            writer.WriteString("compaction", EditJson.Snake(report.Compaction.ToString()));
            writer.WriteNumber("sealed_records", report.SealedRecords);
            writer.WriteStartArray("findings");

            foreach (var finding in report.Findings)
            {
                writer.WriteStartObject();
                writer.WriteNumber("line", finding.Line);
                writer.WriteString("fault", EditJson.Snake(finding.Fault.ToString()));
                writer.WriteBoolean("breaks_chain", finding.IsBreak);
                writer.WriteNumber("sequence", finding.Sequence);
                writer.WriteString("timestamp", finding.Timestamp);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });

    private static void Nullable(System.Text.Json.Utf8JsonWriter writer, string name, bool? value)
    {
        if (value is { } known)
        {
            writer.WriteBoolean(name, known);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static void Nullable(System.Text.Json.Utf8JsonWriter writer, string name, int? value)
    {
        if (value is { } known)
        {
            writer.WriteNumber(name, known);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static int NoLog(string path, CliContext context)
    {
        context.Stderr.WriteLine($"keypaste log verify: there is no log at {path}");
        context.Stderr.WriteLine("keypaste log verify: nothing was checked, which is not the same as nothing being wrong");
        return CliApp.ExitNotFound;
    }
}
