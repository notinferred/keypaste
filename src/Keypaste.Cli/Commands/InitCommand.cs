using System.CommandLine;
using Keypaste.Core;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>Creates a new vault: <c>keypaste init &lt;vault.kdbx&gt;</c>.</summary>
internal static class InitCommand
{
    private static readonly Argument<string?> _path = Syntax.Optional("vault.kdbx", "where to create it, or --vault");

    internal static CliVerb Command { get; } = new("init", "create a new vault", Execute) { _path, CliOptions.Vault };

    private static int Execute(ParseResult line, CliContext context)
    {
        var positional = line.GetValue(_path);
        var flag = line.GetValue(CliOptions.Vault);

        if (positional is not null && flag is not null)
        {
            context.Refuse("keypaste init: give the vault path once, not both positionally and with --vault");
            return ExitCode.UsageError;
        }

        string path;
        if (positional is not null)
        {
            path = Path.GetFullPath(positional);
        }
        else if (!VaultLocator.TryResolve(line, context.Environment, out path, out _))
        {
            context.Refuse("keypaste init: give the path of the vault to create: keypaste init <path>");
            return ExitCode.UsageError;
        }

        // Asked before the prompt, not only inside VaultCreation, so nobody is made to type a master
        // password twice before being told the file was never going to be written.
        if (VaultCreation.Inspect(path) == VaultDestination.Occupied)
        {
            context.Refuse($"keypaste init: '{path}' already exists");
            return ExitCode.UsageError;
        }

        return VaultSession.Held(path, context, claim =>
        {
            using var master = VaultSession.ReadNewMasterPassword(context, "init", out var unread);
            if (master is null)
            {
                return unread;
            }

            // An empty password is refused as one below, whatever follows it.
            if (master.Password.Length > 0 && WholeInput.RefusesMore(context, "init", VaultSession.OneLineMasterPassword))
            {
                return ExitCode.UsageError;
            }

            var outcome = VaultCreation.TryCreate(
                claim,
                path,
                master.Password.Value,
                master.Confirmation.Value,
                keyfilePath: null,
                hardwareKey: null,
                context.KeyDerivation,
                out var created,
                out var failure);

            using (created)
            {
                switch (outcome)
                {
                    case VaultCreationOutcome.Created:
                        if (created!.TakeUnflushedSave())
                        {
                            context.Stderr.WriteLine($"keypaste: warning: {Vault.UnflushedText}");
                        }

                        break;

                    case VaultCreationOutcome.PathAlreadyExists:
                        context.Refuse($"keypaste init: '{path}' already exists");
                        return ExitCode.UsageError;

                    case VaultCreationOutcome.EmptyPassword:
                        context.Refuse("keypaste: the master password cannot be empty");
                        return ExitCode.AuthFailed;

                    case VaultCreationOutcome.PasswordsDoNotMatch:
                        context.Refuse("keypaste: the passwords do not match");
                        return ExitCode.AuthFailed;

                    default:
                        context.Refuse($"keypaste init: {failure}");
                        return ExitCode.InternalError;
                }
            }

            context.Stderr.WriteLine($"Created {path}");
            return ExitCode.Success;
        });
    }
}
