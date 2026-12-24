using System.CommandLine;
using Keypaste.Cli.Output;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// Changes a vault's unlock methods, what unlocks it: <c>keypaste unlock-methods [--password] [--new-keyfile F | --remove-keyfile]</c>.
/// </summary>
/// <remarks>
/// <para>
/// Called <c>keypaste access</c> before 1.1.0. That spelling keeps working through 1.x, hidden from help, and says once on
/// stderr what replaced it, so a script written against it keeps running; its output and <c>--json</c> are otherwise unchanged.
/// </para>
/// <para>
/// <c>--keyfile</c> and <c>KEYPASTE_KEYFILE</c> keep the meaning they have on every other verb, the
/// keyfile that opens the vault now. The new side is taken from flags alone, so a variable left set
/// in a shell can never become the key a vault is changed to.
/// </para>
/// </remarks>
internal static class UnlockMethodsCommand
{
    /// <summary>The command's name.</summary>
    internal const string Name = "unlock-methods";

    /// <summary>The name it had before 1.1.0, which keeps working through 1.x.</summary>
    internal const string FormerName = "access";

    /// <summary>
    /// Where the app changes the master password or key file, which the CLI leaves to it while it has the vault open: a new
    /// master password never crosses to the app (THREATS.md T-10).
    /// </summary>
    internal const string InApp = "Change its master password or key file there, in Settings › This vault › Unlock methods › Change…";

    private static readonly Option<bool> _password = Syntax.Flag("--password", "set a new master password");
    private static readonly Option<string> _newKeyfile = Syntax.Value("--new-keyfile", "path", "require this existing key file, adding or replacing one");
    private static readonly Option<bool> _removeKeyfile = Syntax.Flag("--remove-keyfile", "stop requiring the current key file");

    internal static CliVerb Command { get; } = Verb(Name);

    /// <summary><see cref="Command"/> under its former name, left out of help.</summary>
    internal static CliVerb Former { get; } = Verb(FormerName);

    private static CliVerb Verb(string name)
    {
        var verb = new CliVerb(
            name,
            "change the master password or key file\n\n"
                + "asks for the current master password, then the new one twice when --password is given; piped, one line "
                + "each, in that order. it never creates a key file or takes a vault's password away, and the file the change "
                + "replaces is kept, still opening with the old credentials.",
            (line, context) => Execute(line, context, name))
        {
            _password, _newKeyfile, _removeKeyfile, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
        };

        verb.Hidden = name == FormerName;
        return verb;
    }

    private static int Execute(ParseResult line, CliContext context, string name)
    {
        var verb = $"keypaste {name}";

        if (name == FormerName)
        {
            context.Stderr.WriteLine(context.ConsoleStyle.Paint(
                context.Stderr, Tone.Warn, $"keypaste {FormerName} is now keypaste {Name}; {FormerName} keeps working until keypaste 2.0"));
        }

        var newKeyfile = line.GetValue(_newKeyfile);
        var removeKeyfile = line.GetValue(_removeKeyfile);
        var setPassword = line.GetValue(_password);

        if (newKeyfile is not null && removeKeyfile)
        {
            context.Refuse($"{verb}: give --new-keyfile or --remove-keyfile, not both");
            return ExitCode.UsageError;
        }

        if (!setPassword && newKeyfile is null && !removeKeyfile)
        {
            context.Refuse($"{verb}: nothing to change; give --password, --new-keyfile or --remove-keyfile");
            return ExitCode.UsageError;
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            context.Refuse($"{verb}: {locateError}");
            return ExitCode.UsageError;
        }

        var change = new VaultAccessChange(
            setPassword,
            newKeyfile is not null ? AccessKeyfileChange.Attach
                : removeKeyfile ? AccessKeyfileChange.Remove
                : AccessKeyfileChange.Keep,
            newKeyfile is null ? null : Path.GetFullPath(newKeyfile));

        if (change.KeyfilePath is { } attaching && RefuseBeforePrompting(verb, attaching, path, context) is { } exit)
        {
            return exit;
        }

        return VaultSession.OpenHeld(path, line, context, vault => Change(verb, vault, change, line.GetValue(CliOptions.Json), context), namesHardwareKeys: true, inApp: InApp);
    }

    /// <summary>The refusals that need no password, made before anybody is asked for one.</summary>
    private static int? RefuseBeforePrompting(string verb, string keyfile, string vaultPath, CliContext context)
    {
        if (VaultBackups.BelongsTo(vaultPath, keyfile))
        {
            context.Refuse($"{verb}: {Words(VaultAccessOutcome.KeyfileIsThisVault, keyfile)}");
            return ExitCode.UsageError;
        }

        var inspection = VaultKeyfile.Inspect(keyfile);
        if (!inspection.Accepted)
        {
            context.Refuse($"{verb}: {VaultSession.Refusal(inspection.Outcome, keyfile)}");
            return ExitCode.NotFound;
        }

        if (inspection.IsFragile)
        {
            context.Refuse($"{verb}: {Words(VaultAccessOutcome.KeyfileIsFragile, keyfile)}");
            return ExitCode.UsageError;
        }

        return null;
    }

    private static int Change(string verb, Vault vault, VaultAccessChange change, bool json, CliContext context)
    {
        VaultAccessResult result;
        if (change.SetPassword)
        {
            using var next = VaultSession.ReadNewMasterPassword(context, verb["keypaste ".Length..], out var unread);
            if (next is null)
            {
                return unread;
            }

            // An empty password is refused as one below, whatever follows it.
            if (next.Password.Length > 0 && WholeInput.RefusesMore(context, verb["keypaste ".Length..], VaultSession.OneLineMasterPassword))
            {
                return ExitCode.UsageError;
            }

            result = vault.ChangeAccess(change, next.Password.Value, next.Confirmation.Value);
        }
        else
        {
            result = vault.ChangeAccess(change, [], []);
        }

        if (result.Outcome == VaultAccessOutcome.KeyfileUnusable)
        {
            context.Refuse($"{verb}: {VaultSession.Refusal(result.Keyfile.Outcome, change.KeyfilePath!)}");
            return ExitCode.NotFound;
        }

        if (result.Outcome != VaultAccessOutcome.Changed)
        {
            context.Refuse($"{verb}: {Words(result.Outcome, change.KeyfilePath)}");
            return ExitCode.UsageError;
        }

        Report(vault.Path, change, result.Kept!, context);
        return EditJson.Write(context, json, ExitCode.Success, writer =>
        {
            writer.WriteString("action", "access");
            writer.WriteString("vault", vault.Path);
            writer.WriteBoolean("password_changed", change.SetPassword);
            writer.WriteString("keyfile", EditJson.Snake(change.Keyfile.ToString()));

            if (change.KeyfilePath is { } keyfile)
            {
                writer.WriteString("keyfile_path", keyfile);
            }

            writer.WriteString("backup", result.Kept!.Path);
        });
    }

    private static void Report(string vaultPath, VaultAccessChange change, VaultBackup kept, CliContext context)
    {
        var copies = VaultBackups.List(vaultPath).Count;
        var err = context.Stderr;

        err.WriteLine($"Changed what unlocks {vaultPath}.");
        err.WriteLine($"keypaste: the vault as it was is kept at '{kept.Path}'.");
        err.WriteLine(
            $"keypaste: copies made before this change may open with earlier credentials ({copies} in " +
            $"{string.Join(" and ", VaultBackups.Directories(vaultPath).Select(folder => $"'{folder}'"))}). If an old password or key file may have leaked, delete them.");
        err.WriteLine(
            $"keypaste: routine saves keep the last {VaultBackups.Retained} copies, one a day for a week and one a week for four weeks, " +
            "so these leave over time, including the one this change just took.");

        if (change.Keyfile == AccessKeyfileChange.Attach)
        {
            err.WriteLine(
                $"keypaste: the vault now needs '{change.KeyfilePath}'. Losing that file locks the vault; " +
                "back it up somewhere other than beside the vault.");
        }
    }

    private static string Words(VaultAccessOutcome outcome, string? keyfile) => outcome switch
    {
        VaultAccessOutcome.NothingToChange => "nothing to change",
        VaultAccessOutcome.EmptyPassword => "the master password cannot be empty",
        VaultAccessOutcome.PasswordsDoNotMatch => "the passwords do not match",
        VaultAccessOutcome.WouldLeaveNoPassword =>
            "that key file is all that unlocks this vault; give --password to set one in its place",
        VaultAccessOutcome.NoKeyfileToRemove => "this vault has no key file to remove",
        VaultAccessOutcome.KeyfileIsFragile =>
            $"'{keyfile}' is not a key file, so the vault would be keyed to its exact contents; " +
            "attach a KeePass XML, 32-byte or 64-character hex key file",
        VaultAccessOutcome.KeyfileIsThisVault =>
            $"'{keyfile}' is this vault or one of its backups, not a key file",
        _ => "the change was refused",
    };
}
