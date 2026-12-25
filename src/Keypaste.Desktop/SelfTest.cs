using System.Globalization;
using Avalonia;
using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Cards;

namespace Keypaste.Desktop;

/// <summary>
/// What <c>--selftest</c> runs: a vault created through <c>Keypaste.Core</c> in a scratch directory,
/// one entry written, the file reopened, and the entry read back.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Run"/> constructs no window, on purpose. A CI runner has no display, and a check that needed one
/// would either be skipped there or dragged behind a virtual X server. What this asserts instead is
/// the thing a published app binary can break silently: that the vendored KDBX path linked into it
/// works on this operating system, end to end, on disk. It does NOT prove the Skia and HarfBuzz
/// natives link — those load lazily on first render, and the package job asserts only that the
/// files are present beside the binary. Everything visual is on the manual checklist in
/// <c>docs/desktop-checklist.md</c>.
/// </para>
/// </remarks>
internal static class SelfTest
{
    private static readonly TimeSpan _notificationAnswer = TimeSpan.FromSeconds(10);

    private const string _masterPassword = "keypaste-selftest";
    private const string _sentinel = "selftest-value-that-must-round-trip";
    private const string _groupPath = "selftest";
    private const string _title = "entry";

    internal static int Run(TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        DirectoryInfo? scratch = null;

        try
        {
            scratch = Directory.CreateTempSubdirectory("keypaste-selftest-");
            var path = Path.Combine(scratch.FullName, "selftest.kdbx");

            // A home of its own, so the claim never meets the person's.
            if (!VaultClaim.TryAcquire(Path.Combine(scratch.FullName, "home"), path, OwnerKind.DesktopApp, out var taken, out var refusal))
            {
                stderr.WriteLine($"keypaste-app: selftest failed: {refusal}");
                return 1;
            }

            using var claim = taken;

            // Through VaultCreation, like every other vault this app makes. It is the one creation
            // path in the whole binary, which is what lets the app's banned-symbol list forbid
            // Vault.Create here outright rather than exempt this file from the rule.
            // The vault's ownership arrives here and leaves in the using below; CA2000 cannot see
            // a lifetime that crosses an out parameter.
#pragma warning disable CA2000
            var outcome = VaultCreation.TryCreate(
                claim, path, _masterPassword, _masterPassword, out var created, out var failure);
#pragma warning restore CA2000

            if (outcome != VaultCreationOutcome.Created || created is null)
            {
                stderr.WriteLine($"keypaste-app: selftest failed: the vault was not created ({outcome}) {failure}".TrimEnd());
                return 1;
            }

            using (created)
            {
                created.AddEntry(new VaultEntry { Title = _title, GroupPath = _groupPath, Password = _sentinel });
                created.Save();
            }

            using (var vault = Vault.OpenReadOnly(path, _masterPassword))
            {
                var entry = vault.Find(new EntryName(_groupPath, _title));

                if (entry is null || !string.Equals(entry.Password, _sentinel, StringComparison.Ordinal))
                {
                    stderr.WriteLine("keypaste-app: selftest failed: the entry did not read back from the vault it was written to");
                    return 1;
                }
            }

            stdout.WriteLine(
                $"keypaste-app: selftest ok on {Environment.OSVersion.Platform}: " +
                "a vault was created through Keypaste.Core, saved, reopened, and an entry read back");
            // The packaging jobs hold each package to the library its platform derives with.
            stdout.WriteLine(CoreInfo.NativeArgon2 is { } library
                ? $"keypaste-app: Argon2 derived natively by {library}"
                : "keypaste-app: Argon2 derived by managed code, as no native libargon2 loaded");

            // verify-no-icu.sh holds what a machine with no ICU reads, by the two calls a table and a date make.
            var order = TableSorting.CompareText("item 2", "item 10") < 0 ? "item 2 before item 10" : "item 10 before item 2";
            stdout.WriteLine($"keypaste-app: text sorts {order}");
            stdout.WriteLine($"keypaste-app: a date reads {PersonTime.Moment(new DateTimeOffset(2026, 11, 5, 15, 4, 0, TimeSpan.Zero))}");

            // The macOS packaging job holds the bundle to reaching the notification center, where a mistake ends the process.
            if (OperatingSystem.IsMacOS() && MacNotifications.InBundle())
            {
                var permission = MacNotifications.ReadPermissionAsync().WaitAsync(_notificationAnswer).GetAwaiter().GetResult();
                stdout.WriteLine($"keypaste-app: notifications {permission}");

                if (permission != "allowed")
                {
                    var accepted = MacNotifications.AddWithoutPermissionAsync().WaitAsync(_notificationAnswer).GetAwaiter().GetResult();
                    stdout.WriteLine($"keypaste-app: notification add {(accepted ? "accepted" : "refused")}");
                }

                // Touch ID needs the data protection keychain, which admits only a bundle whose provisioning profile authorizes it.
                var keychain = new TouchId(Path.Combine(scratch.FullName, "home")).Probe();
                var profiled = File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "embedded.provisionprofile"));
                stdout.WriteLine($"keypaste-app: keychain {(keychain == TouchId.Succeeded ? "admits" : "refuses")} this build ({keychain.ToString(CultureInfo.InvariantCulture)}), provisioning profile {(profiled ? "embedded" : "absent")}");

                if (profiled && keychain != TouchId.Succeeded)
                {
                    stderr.WriteLine("keypaste-app: selftest failed: the bundle embeds a provisioning profile, but the keychain refuses it, so Touch ID cannot work");
                    return 1;
                }
            }

            return 0;
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"keypaste-app: selftest failed: {ex.Message}");
            return 1;
        }
        finally
        {
            RemoveScratch(scratch, stderr);
        }
    }

    /// <summary>
    /// What <c>--selftest-card</c> runs: the unlock card, made as the app makes it and never shown, which macOS must have made a panel. Only a
    /// packaged app names the macOS SDK that AppKit makes its windows by. That a shown card gets the keyboard is not asked.
    /// </summary>
    internal static int RunCard(TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (!OperatingSystem.IsMacOS())
        {
            stderr.WriteLine("keypaste-app: card check failed: only a Mac makes the unlock card a panel");
            return 1;
        }

        try
        {
            _ = Program.BuildAvaloniaApp()
                .With(new MacOSPlatformOptions { ShowInDock = false, DisableDefaultApplicationMenuItems = true })
                .SetupWithoutStarting();

            if (!MacWindowKeyboard.CanTakeKeyboard(UnlockCardWindow.MadeFor(new MacWindowKeyboard(), form: null, TimeProvider.System)))
            {
                stderr.WriteLine("keypaste-app: card check failed: the unlock card is an ordinary window, so what is typed stays in the app in use");
                return 1;
            }

            stdout.WriteLine("keypaste-app: the unlock card is a panel");
            return 0;
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"keypaste-app: card check failed: no window could be made here: {ex.Message}");
            return 1;
        }
    }

    private static void RemoveScratch(DirectoryInfo? scratch, TextWriter stderr)
    {
        if (scratch is null)
        {
            return;
        }

        try
        {
            scratch.Delete(recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"keypaste-app: selftest left {scratch.FullName} behind: {ex.Message}");
        }
    }
}
