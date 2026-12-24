using System.CommandLine;
using Keypaste.Cli.Commands;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Core.Recent;
using Keypaste.Core.Upgrades;

namespace Keypaste.Cli;

/// <summary>
/// Prompts for the master password, opens a vault, and maps every failure to an exit code.
/// </summary>
/// <remarks>
/// One place, so no command invents its own wording or its own exit code for "wrong password".
/// The callback shape is also what keeps the <c>using var vault</c> inside a single method, so no
/// <see cref="Vault"/> can escape the method that created it — which is what satisfies CA2000
/// (an error in this repository) by construction rather than by suppression.
/// </remarks>
internal static class VaultSession
{
    /// <summary>How long a password read from standard input may stay quiet before it is said what is waited for.</summary>
    internal static readonly TimeSpan QuietInput = TimeSpan.FromSeconds(3);

    /// <summary>What a refused open adds when the missing factor may be a hardware key, which only the app asks.</summary>
    internal const string HardwareKeyRefusal =
        "keypaste: a vault that also needs a YubiKey opens only in the desktop app; the CLI cannot ask a hardware key. "
        + "While the app has the vault open, `keypaste run` and edits such as `keypaste set` reach it there.";

    /// <summary>What a verb that sets a master password says when standard input held more.</summary>
    internal const string OneLineMasterPassword = "A master password is one line, given twice.";

    /// <summary>Opens the vault at <paramref name="path"/> to read, and runs <paramref name="body"/>, which cannot save it.</summary>
    /// <param name="path">The vault, already resolved by <see cref="VaultLocator.TryResolve"/>.</param>
    /// <param name="line">
    /// The parsed command line, for <c>--keyfile</c>. Taken whole rather than as a resolved path so
    /// that every verb reaches the keyfile the same way, for the reason the vault path is resolved
    /// once: each verb deciding for itself what an unreadable keyfile means would give as many
    /// wordings as verbs.
    /// </param>
    /// <param name="context">Where prompts and errors go.</param>
    /// <param name="body">What to do with the open vault.</param>
    /// <param name="namesHardwareKeys">
    /// Whether a refusal also says a hardware key cannot be the missing factor. keypaste cannot tell a
    /// wrong secret from a challenge-response vault, and a verb about access is where somebody with
    /// one would look for the reason. Every verb says it for a vault <c>recent.toml</c> remembers the
    /// app opening with a hardware key.
    /// </param>
    internal static int Open(
        string path, ParseResult line, CliContext context, Func<Vault, int> body, bool namesHardwareKeys = false) =>
        OpenUnder(path, line, context, claim: null, body, namesHardwareKeys);

    /// <summary>Reads the master password, saying so when standard input stays quiet, as under a tool that gives a command an input nobody types into.</summary>
    private static SecretBuffer? ReadMaster(CliContext context)
    {
        using var quiet = context.Prompt.IsInteractive ? null : context.Clock.CreateTimer(
            _ => context.Stderr.WriteLine("keypaste: waiting for the master password on standard input"),
            state: null,
            dueTime: QuietInput,
            period: Timeout.InfiniteTimeSpan);

        return context.Prompt.ReadSecret(EditLines.Ask(context, "Master password: "));
    }

    private static int OpenUnder(
        string path, ParseResult line, CliContext context, VaultClaim? claim, Func<Vault, int> body, bool namesHardwareKeys = false)
    {
        if (!File.Exists(path))
        {
            context.Refuse($"keypaste: no vault at '{path}'");
            return ExitCode.NotFound;
        }

        if (!TryKeyfile(line, context, out var keyfile))
        {
            return ExitCode.NotFound;
        }

        using var master = ReadMaster(context);
        if (master is null)
        {
            context.Refuse("keypaste: no master password given");
            return ExitCode.AuthFailed;
        }

        try
        {
            var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));

            var refused = ExitCode.Success;
            using var vault = claim is null
                ? OpenToRead(path, master.Value, keyfile, home, context, out refused)
                : Vault.Open(claim, path, master.Value, keyfile);

            if (vault is null)
            {
                return refused;
            }

            if (claim is not null && !Upgraded(vault, context))
            {
                return ExitCode.Refused;
            }

            ProjectUpkeep.Attach(vault);
            FieldRelease.ReadRecordedTypes(vault, context.Environment.Get(KeypasteHome.EnvironmentVariable), path);

            // A line this command writes about the vault it unlocked is signed, as the app's owner signs it.
            using var signing = VaultAuditSigning.WhileOpen(KeypasteHome.AuditPath(home), vault, VaultIdentity.Of(home, path));
            WarnIfOlder(vault, context);
            var exit = body(vault);
            Announce(vault, context);
            WarnIfLeftBehind(vault, context);
            WarnIfUnflushed(vault, context);
            return exit;
        }
        catch (InvalidMasterPasswordException)
        {
            context.Stderr.WriteLine(keyfile is null
                ? "keypaste: wrong master password"
                : "keypaste: wrong master password or key file");
            if (namesHardwareKeys || LastOpenedWithHardwareKey(path, context))
            {
                context.Stderr.WriteLine(HardwareKeyRefusal);
            }

            return ExitCode.AuthFailed;
        }
        catch (UnreadableKeyfileException ex)
        {
            context.Refuse($"keypaste: {ex.Message}");
            return ExitCode.NotFound;
        }
        catch (VaultChangedOnDiskException)
        {
            // A command opens, edits and saves within milliseconds, so reaching this means
            // something wrote to the file during that window — a second keypaste, or KeePassXC.
            // Running the command again is the whole recovery, which is why no verb grows a
            // --force: an override flag on every command that saves would buy nothing and be reached for.
            context.Refuse(
                "keypaste: that vault changed while keypaste was writing it. Nothing was saved — run the command again.");
            return ExitCode.InternalError;
        }
        catch (VaultException ex)
        {
            context.Refuse($"keypaste: {ex.Message}");
            return ExitCode.InternalError;
        }
    }

    /// <summary>
    /// Opens the vault to read without its claim, as it is, unless it holds an earlier keypaste's shapes (<see cref="VaultUpgrade.MustConvert"/>):
    /// then takes the claim, upgrades and saves it, prints the notice and opens it again. A read-only file's shapes are converted in memory.
    /// </summary>
    /// <returns>The vault, or null with the exit code when it needs the upgrade and can't be written, which refuses the command.</returns>
    private static Vault? OpenToRead(string path, ReadOnlySpan<char> master, string? keyfile, string home, CliContext context, out int refused)
    {
        refused = ExitCode.Success;

        // Disposed here only when the upgrade needs the file; otherwise the caller owns it.
#pragma warning disable CA2000
        var read = Vault.OpenReadOnly(path, master, keyfile, home: home);
#pragma warning restore CA2000
        ProjectUpkeep.Attach(read);

        if (!VaultUpgrade.MustConvert(read))
        {
            return read;
        }

        if (read.WriteBlock is not null)
        {
            VaultUpgrade.ConvertInMemory(read);
            return read;
        }

        read.Dispose();

        if (!UpgradedFirst(path, master, keyfile, home, context, out refused))
        {
            return null;
        }

        var upgraded = Vault.OpenReadOnly(path, master, keyfile, home: home);
        ProjectUpkeep.Attach(upgraded);
        return upgraded;
    }

    /// <summary>
    /// Upgrades a vault opened under its claim and prints the notice. The first upgrade of a vault is asked first in a terminal, as the
    /// app asks; with no terminal to ask, such as in CI, it is made, and the notice says to update every device.
    /// </summary>
    /// <returns>False when the person said not now, which changes nothing and refuses the command.</returns>
    /// <exception cref="VaultException">The upgrade could not be saved.</exception>
    private static bool Upgraded(Vault vault, CliContext context)
    {
        if (vault.WriteBlock is null && VaultUpgrade.AsksFirst(vault) && context.Prompt.IsInteractive)
        {
            context.Stderr.WriteLine($"keypaste: {UpgradeNotice.Ask(vault.Path)}");

            if (!EditLines.Confirmed(context.Prompt.ReadLine(EditLines.Ask(context, "Upgrade now? [y/N] "))))
            {
                context.Stderr.WriteLine("keypaste: nothing was changed; this keypaste reads the vault once it is upgraded.");
                return false;
            }
        }

        if (VaultUpgrade.Run(vault) is { } upgraded)
        {
            context.Stderr.WriteLine($"keypaste: {UpgradeNotice.Printed(upgraded)}");
        }

        return true;
    }

    /// <summary>Takes the vault's claim, upgrades and saves it, and prints the notice, for a command that reads it.</summary>
    /// <returns>False with the exit code when it can't be written, which refuses the command.</returns>
    private static bool UpgradedFirst(string path, ReadOnlySpan<char> master, string? keyfile, string home, CliContext context, out int refused)
    {
        refused = ExitCode.Success;

        const string Needs = "this vault needs a one-time upgrade to keypaste's current format before this keypaste can read it";

        if (!VaultClaim.TryAcquire(home, path, OwnerKind.CommandLine, out var claim, out var refusal, out var holder))
        {
            context.Refuse($"keypaste: {Needs}, and it can't be written now: {HeldRefusal(refusal, holder, "Unlock it there, which upgrades it")}");
            refused = ExitCode.Refused;
            return false;
        }

        using (claim)
        {
            try
            {
                using var vault = Vault.Open(claim, path, master, keyfile);

                if (!Upgraded(vault, context))
                {
                    refused = ExitCode.Refused;
                    return false;
                }

                ProjectUpkeep.Attach(vault);
                return true;
            }
            catch (VaultChangedOnDiskException)
            {
                context.Refuse($"keypaste: {Needs}, and another program saved it while keypaste was upgrading it, so nothing was changed. Run the command again.");
                refused = ExitCode.Refused;
                return false;
            }
            catch (Exception ex) when (ex is VaultException or IOException or UnauthorizedAccessException && ex is not InvalidMasterPasswordException)
            {
                context.Refuse($"keypaste: {Needs}, and keypaste can't write it: {ex.Message} Open it where it can be written.");
                refused = ExitCode.Refused;
                return false;
            }
        }
    }

    /// <summary>
    /// Opens the vault under its claim, so <paramref name="body"/> may save, or, while something else holds it or its file is read-only, to read alone, as
    /// <see cref="Open"/> does, for a verb that reads and saves only bookkeeping it can do without.
    /// </summary>
    /// <param name="path">The vault, already resolved by <see cref="VaultLocator.TryResolve"/>.</param>
    /// <param name="line">The parsed command line, for <c>--keyfile</c>.</param>
    /// <param name="context">Where prompts and errors go.</param>
    /// <param name="body">What to do with the open vault, told whether it may save.</param>
    internal static int OpenHeldOrRead(string path, ParseResult line, CliContext context, Func<Vault, bool, int> body)
    {
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));

        if (!VaultClaim.TryAcquire(home, path, OwnerKind.CommandLine, out var claim, out _, out _))
        {
            return OpenUnder(path, line, context, claim: null, vault => body(vault, false));
        }

        using (claim)
        {
            return OpenUnder(path, line, context, claim, vault => body(vault, vault.WriteBlock is null));
        }
    }

    /// <summary>
    /// Takes the vault's claim, then opens it and runs <paramref name="body"/>, for a verb that saves.
    /// </summary>
    /// <remarks>
    /// The claim is taken before the password is read, as the app takes it, so a
    /// command never saves under a running owner and leaves that owner's copy changed on disk.
    /// </remarks>
    /// <param name="path">The vault, already resolved by <see cref="VaultLocator.TryResolve"/>.</param>
    /// <param name="line">The parsed command line, for <c>--keyfile</c>.</param>
    /// <param name="context">Where prompts and errors go.</param>
    /// <param name="body">What to do with the open vault.</param>
    /// <param name="namesHardwareKeys">As for <see cref="Open"/>.</param>
    /// <param name="inApp">Where in the app the same change is made, said when the app has the vault open; null for the generic words.</param>
    internal static int OpenHeld(
        string path, ParseResult line, CliContext context, Func<Vault, int> body, bool namesHardwareKeys = false, string? inApp = null) =>
        Held(path, context, claim => ReadOnly(path, context) ?? OpenUnder(path, line, context, claim, body, namesHardwareKeys), inApp: inApp);

    /// <summary>
    /// Refuses a verb that saves for a vault whose file keypaste leaves as it is, before it asks for a password or spends anything; null
    /// while it may be written.
    /// </summary>
    private static int? ReadOnly(string path, CliContext context)
    {
        if (!File.Exists(path) || VaultWriteBlocks.Of(path) is not { } block)
        {
            return null;
        }

        context.Refuse($"keypaste: {VaultWriteBlocks.Why(block)}, so nothing was changed");
        return ExitCode.InternalError;
    }

    /// <summary>
    /// Takes the vault's claim, then opens the vault and runs <paramref name="body"/>, for a verb that edits
    /// items; while the app has the vault open, sends the edit to it instead.
    /// </summary>
    /// <remarks>
    /// The holder asks the person and saves the edit under its own claim, so no master password is read
    /// here on that path; with nothing answering on its pipe the verb is refused as <see cref="OpenHeld(string, ParseResult, CliContext, Func{Vault, int}, bool, string?)"/> refuses it.
    /// </remarks>
    /// <param name="path">The vault, already resolved by <see cref="VaultLocator.TryResolve"/>.</param>
    /// <param name="line">The parsed command line, for <c>--keyfile</c> and <c>--approver</c>.</param>
    /// <param name="context">Where prompts and errors go.</param>
    /// <param name="route">How the verb reads its values and says what was done, for the holder's path.</param>
    /// <param name="body">What to do with the open vault.</param>
    /// <param name="evenReadOnly">Whether it runs on a file keypaste leaves as it is too, for a verb whose saving is not what it is for.</param>
    internal static int OpenHeld(string path, ParseResult line, CliContext context, OwnerRoute route, Func<Vault, int> body, bool evenReadOnly = false) =>
        Held(path, context, claim => (evenReadOnly ? null : ReadOnly(path, context)) ?? OpenUnder(path, line, context, claim, body), (holder, refusal) => OwnerEdit.Ask(path, line, context, holder, route, refusal));

    /// <summary>Takes the vault's claim, then opens the vault and runs <paramref name="body"/>; while the app has the vault open, runs <paramref name="routed"/> instead.</summary>
    /// <param name="path">The vault, already resolved by <see cref="VaultLocator.TryResolve"/>.</param>
    /// <param name="line">The parsed command line, for <c>--keyfile</c>.</param>
    /// <param name="context">Where prompts and errors go.</param>
    /// <param name="body">What to do with the open vault.</param>
    /// <param name="routed">What to do with the app holding the vault, given the refusal to say when it does not answer.</param>
    internal static int OpenHeld(string path, ParseResult line, CliContext context, Func<Vault, int> body, Func<VaultOwner, string, int> routed) =>
        ReadOnly(path, context) ?? Held(path, context, claim => OpenUnder(path, line, context, claim, body), routed);

    /// <summary>
    /// Takes the vault's claim, runs <paramref name="first"/> for what the verb needs before the vault's
    /// own password, then opens the vault and runs <paramref name="body"/> with both.
    /// </summary>
    /// <remarks>
    /// <c>import</c> asks for its source's password between the claim and the target's, so a vault
    /// something holds is refused before either is typed.
    /// </remarks>
    /// <param name="path">The vault, already resolved by <see cref="VaultLocator.TryResolve"/>.</param>
    /// <param name="line">The parsed command line, for <c>--keyfile</c>.</param>
    /// <param name="context">Where prompts and errors go.</param>
    /// <param name="first">Obtains the value and hands it on, returning the exit code of what it was handed.</param>
    /// <param name="body">What to do with the value and the open vault.</param>
    /// <param name="inApp">Where in the app the same change is made, said when the app has the vault open; null for the generic words.</param>
    internal static int OpenHeld<T>(
        string path, ParseResult line, CliContext context, Func<Func<T, int>, int> first, Func<T, Vault, int> body, string? inApp = null) =>
        Held(path, context, claim => ReadOnly(path, context) ?? first(value => OpenUnder(path, line, context, claim, vault => body(value, vault))), inApp: inApp);

    /// <summary>
    /// Why a verb that saves is refused a vault something holds, naming the holder and what to do next.
    /// </summary>
    /// <param name="refusal">The claim's own sentence, kept when nothing is known of the holder.</param>
    /// <param name="holder">The process holding the vault, when it named itself.</param>
    /// <param name="inApp">Where in the app the same change is made, such as "Change its master password in Settings › …", or null.</param>
    internal static string HeldRefusal(string refusal, VaultOwner? holder, string? inApp = null) => holder?.Kind switch
    {
        OwnerKind.DesktopApp =>
            $"this vault is already unlocked in {holder.Describe()}. {inApp ?? "Make the change there"}, or run `keypaste lock` and try again.",
        OwnerKind.CommandLine =>
            $"this vault is in use by {holder.Describe()}. Try again when it finishes.",
        _ => refusal,
    };

    /// <summary>Takes the vault's claim as a command and runs <paramref name="body"/> under it, or says who holds the vault.</summary>
    /// <param name="path">The vault, which need not exist yet.</param>
    /// <param name="context">Where the refusal goes.</param>
    /// <param name="body">What to do under the claim.</param>
    /// <param name="routed">What to do instead while the app has the vault open, or null to refuse.</param>
    /// <param name="inApp">Where in the app the same change is made, for the refusal; null for the generic words.</param>
    internal static int Held(string path, CliContext context, Func<VaultClaim, int> body, Func<VaultOwner, string, int>? routed = null, string? inApp = null)
    {
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));

        if (!VaultClaim.TryAcquire(home, path, OwnerKind.CommandLine, out var claim, out var refusal, out var holder))
        {
            var said = HeldRefusal(refusal, holder, inApp);

            if (routed is not null && holder is { Kind: OwnerKind.DesktopApp })
            {
                return routed(holder, said);
            }

            context.Refuse($"keypaste: {said}");
            return ExitCode.InternalError;
        }

        using (claim)
        {
            return body(claim);
        }
    }

    /// <summary>
    /// Resolves <c>--keyfile</c>, refuses a file that is not usable as one, and says when the file
    /// that was given is the fragile kind.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Before the password prompt, because being asked for a master password and then told the
    /// keyfile was never there wastes the one thing the person had to type. The refusal is
    /// <see cref="VaultKeyfile"/>'s finding worded here, so a missing keyfile reads like a missing
    /// vault rather than like a wrong password.
    /// </para>
    /// <para>
    /// <b>The warning is on stderr and happens once.</b> A hashed-any-file keyfile is one edit away
    /// from losing the vault and somebody should hear so, but <c>keypaste get</c> is piped into
    /// other programs and <c>keypaste run</c> hands its stdout to a child. Saying it on stdout
    /// would put a sentence about key material into somebody's script output, which is the rule
    /// <see cref="Announce"/> already follows.
    /// </para>
    /// </remarks>
    private static bool TryKeyfile(ParseResult line, CliContext context, out string? keyfile)
    {
        if (!VaultLocator.TryResolveKeyfile(line, context.Environment, out keyfile))
        {
            return true;
        }

        var inspection = VaultKeyfile.Inspect(keyfile!);
        if (!inspection.Accepted)
        {
            context.Stderr.WriteLine($"keypaste: {Refusal(inspection.Outcome, keyfile!)}");
            keyfile = null;
            return false;
        }

        if (inspection.IsFragile)
        {
            // A warning, not a refusal: the command goes on, so it reads in the warning tone and says what to do.
            context.Stderr.WriteLine(context.ConsoleStyle.Paint(
                context.Stderr,
                Tone.Warn,
                $"note: '{keyfile}' isn't a key file keypaste or KeePassXC made, so this vault opens only while that file stays "
                + $"exactly as it is. Keep it unchanged and backed up, or switch to a made key file with keypaste {UnlockMethodsCommand.Name} --new-keyfile."));
        }

        return true;
    }

    internal static string Refusal(KeyfileOutcome outcome, string path) => outcome switch
    {
        KeyfileOutcome.Missing => $"no key file at '{path}'",
        KeyfileOutcome.Unreadable => $"the key file '{path}' could not be read",
        KeyfileOutcome.Empty => $"the key file '{path}' is empty",
        KeyfileOutcome.IsAVault => $"'{path}' is a KeePass vault, not a key file",
        KeyfileOutcome.XmlUnreadable => UnreadableKeyfile.Explain(path),
        _ => $"the key file '{path}' cannot be used",
    };

    /// <summary>Whether <c>recent.toml</c> remembers the app last opening the vault at <paramref name="path"/> with a hardware key.</summary>
    private static bool LastOpenedWithHardwareKey(string path, CliContext context)
    {
        var recent = KeypasteHome.RecentPath(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        return RecentVaults.Load(recent)
            .Any(vault => vault.HardwareKeySlot is not null && PathIdentity.SameFile(vault.Path, path));
    }

    /// <summary>Says, on stderr and before the verb's own output, that the file opened is older than a copy this computer saw; the verb goes on.</summary>
    private static void WarnIfOlder(Vault vault, CliContext context)
    {
        if (vault.IsOlderCopy)
        {
            context.Stderr.WriteLine(
                $"keypaste: warning: {Vault.OlderCopyText} If you didn't expect it, look for the newer copy in your sync or backup "
                + $"program's history, or among the copies keypaste kept before its saves in '{VaultBackups.DirectoryFor(vault.Path)}'.");
        }
    }

    /// <summary>Says, on stderr, what the verb's save could not carry over from the file and where the copy holding it is.</summary>
    private static void WarnIfLeftBehind(Vault vault, CliContext context)
    {
        if (vault.TakeLeftBehind() is { } leftBehind)
        {
            context.Stderr.WriteLine($"keypaste: warning: {leftBehind.Text}");
        }
    }

    /// <summary>Says, on stderr, that the verb's save replaced the file without the system flushing the vault's folder.</summary>
    private static void WarnIfUnflushed(Vault vault, CliContext context)
    {
        if (vault.TakeUnflushedSave())
        {
            context.Stderr.WriteLine($"keypaste: warning: {Vault.UnflushedText}");
        }
    }

    /// <summary>Says, once, that keypaste has started keeping copies beside this vault.</summary>
    /// <remarks>
    /// <para>
    /// Only on the save that creates the directory. A directory of encrypted vaults appearing next to
    /// somebody's file without a word is the kind of discovery that risks a user's
    /// trust; saying so on every later command would be noise on a command whose job is something
    /// else, and the first thing anyone scripting keypaste would want silenced.
    /// </para>
    /// <para>
    /// On stderr, because stdout is a command's result and a redirect should capture that alone —
    /// the rule <c>keypaste generate</c> already follows for what a passphrase is made of.
    /// </para>
    /// <para>
    /// Here rather than in each command that saves, because one wording is the point, and the
    /// desktop is not here at all: its Settings screen names the directory instead.
    /// </para>
    /// </remarks>
    private static void Announce(Vault vault, CliContext context)
    {
        if (vault.LastBackup is not { CreatedDirectory: true } report)
        {
            return;
        }

        context.Stderr.WriteLine(
            $"keypaste: keeping the last {report.Retained} copies of this vault, one a day for a week and one a week for four weeks, in " +
            $"'{report.Directory}', in case the file is lost. They open with the master password " +
            "they were made under.");
    }

    /// <summary>
    /// Opens the vault, runs <paramref name="load"/> to take out what is needed, closes it, and
    /// only then runs <paramref name="use"/> with what was taken.
    /// </summary>
    /// <remarks>
    /// <para>
    /// For <c>keypaste run</c>, whose second phase is a child process that may last hours. Holding
    /// a decrypted database open for the lifetime of something unrelated is not a thing a
    /// credential tool gets to do, and making that an ordering rule every future verb has to
    /// remember would be a matter of time.
    /// </para>
    /// <para>
    /// What escapes the callback is <b>data</b> — values the caller already had a right to read —
    /// never a lifetime. <see cref="Open"/>'s <c>using var vault</c> is untouched, so no
    /// <see cref="Vault"/> can outlive the method that created it and CA2000 is still satisfied by
    /// construction rather than by suppression.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">What the first phase takes out of the vault.</typeparam>
    /// <param name="path">The vault file.</param>
    /// <param name="line">The parsed command line, for <c>--keyfile</c>.</param>
    /// <param name="context">Where prompts and errors go.</param>
    /// <param name="load">Reads the vault. Returns an exit code, and what to hand on.</param>
    /// <param name="use">Runs after the vault has been disposed.</param>
    internal static int OpenThen<T>(
        string path,
        ParseResult line,
        CliContext context,
        Func<Vault, (int Exit, T? Loaded)> load,
        Func<T, int> use)
        where T : class
    {
        T? loaded = null;

        var exit = Open(path, line, context, vault =>
        {
            var (code, value) = load(vault);
            loaded = value;
            return code;
        });

        // By this line the vault has been disposed and the master password buffer zeroed.
        return exit == ExitCode.Success && loaded is not null ? use(loaded) : exit;
    }

    /// <summary>
    /// <see cref="OpenThen{T}"/> under the vault's claim when it can be taken, so <paramref name="load"/> may save bookkeeping, or to
    /// read alone while something else holds it, as <see cref="OpenHeldOrRead"/> does.
    /// </summary>
    /// <typeparam name="T">What the first phase takes out of the vault.</typeparam>
    /// <param name="path">The vault file.</param>
    /// <param name="line">The parsed command line, for <c>--keyfile</c>.</param>
    /// <param name="context">Where prompts and errors go.</param>
    /// <param name="load">Reads the vault, told whether it may save. Returns an exit code, and what to hand on.</param>
    /// <param name="use">Runs after the vault has been disposed and its claim let go.</param>
    internal static int OpenHeldOrReadThen<T>(
        string path,
        ParseResult line,
        CliContext context,
        Func<Vault, bool, (int Exit, T? Loaded)> load,
        Func<T, int> use)
        where T : class
    {
        T? loaded = null;

        var exit = OpenHeldOrRead(path, line, context, (vault, canSave) =>
        {
            var (code, value) = load(vault, canSave);
            loaded = value;
            return code;
        });

        return exit == ExitCode.Success && loaded is not null ? use(loaded) : exit;
    }

    /// <summary>
    /// Reads a master password twice.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Confirmation happens even when stdin is redirected: one code path means the compatibility
    /// gate exercises the branch a human takes, and it costs a script one extra line.
    /// </para>
    /// <para>
    /// <b>It asks; it does not judge.</b> Whether the two match, and whether either is empty, are
    /// creation rules and live in <see cref="VaultCreation"/> so the desktop applies the same ones
    /// (the one-core rule in docs/ARCHITECTURE.md). Only "nothing was typed at all" is answered here, because that is
    /// a fact about the prompt rather than about the vault.
    /// </para>
    /// </remarks>
    /// <param name="context">Where it is read from and prompts go.</param>
    /// <param name="verb">The verb, as a person types it after <c>keypaste</c>.</param>
    /// <param name="exit">The exit code when none was read.</param>
    internal static NewMasterPassword? ReadNewMasterPassword(CliContext context, string verb, out int exit)
    {
        exit = ExitCode.UsageError;

        if (!WholeInput.TryRead(context, verb, "New master password: ", OneLineMasterPassword, out var first))
        {
            return null;
        }

        if (first is null)
        {
            context.Stderr.WriteLine("keypaste: no master password given");
            exit = ExitCode.AuthFailed;
            return null;
        }

        // Both buffers pass to NewMasterPassword, which zeroes them together; CA2000 cannot see a
        // lifetime that leaves the method.
#pragma warning disable CA2000

        // Nothing typed, nothing to confirm. This decides no outcome — VaultCreation still refuses
        // the empty password and supplies the words — it only keeps somebody from being asked to
        // retype a blank line.
        if (first.Length == 0)
        {
            return new NewMasterPassword(first, new SecretBuffer());
        }

        // A confirmation that never arrived is one that does not match, which is the conclusion
        // VaultCreation draws from an empty buffer.
        if (!WholeInput.TryRead(context, verb, "Confirm master password: ", OneLineMasterPassword, out var second))
        {
            first.Dispose();
            return null;
        }

        return new NewMasterPassword(first, second ?? new SecretBuffer());
#pragma warning restore CA2000
    }
}

/// <summary>A new master password and the confirmation typed after it.</summary>
/// <remarks>
/// Both buffers are owned by this object and zeroed together, so no caller can dispose one and
/// forget the other. <see cref="VaultCreation"/> takes the two spans and decides what they mean.
/// </remarks>
internal sealed class NewMasterPassword(SecretBuffer password, SecretBuffer confirmation) : IDisposable
{
    internal SecretBuffer Password { get; } = password;

    internal SecretBuffer Confirmation { get; } = confirmation;

    public void Dispose()
    {
        Password.Dispose();
        Confirmation.Dispose();
    }
}
