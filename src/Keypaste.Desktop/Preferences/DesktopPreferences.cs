using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Settings;

namespace Keypaste.Desktop.Preferences;

/// <summary>
/// The one copy of <c>app.toml</c> this process works from.
/// </summary>
/// <remarks>
/// <para>
/// <b>Read once, at composition, and shared from there.</b> The Settings screen and the session
/// hold the same object, so the idle timeout shown is the one in force
/// rather than a second read that happens to agree with the first. A save writes the change alone into the
/// file as it reads then, so an edit made by hand while the app is running stays, and takes effect at the next launch.
/// </para>
/// <para>
/// <b>Loading never writes.</b> <see cref="AppSettings.Load"/> answers a file it cannot parse with
/// the defaults, sending nothing, and leaves the bytes exactly as they are; saving the
/// defaults back would destroy a hand edit at the moment its author was most likely to be part-way
/// through making it.
/// </para>
/// </remarks>
internal sealed class DesktopPreferences
{
    private readonly string _path;

    // Whether this run has seen the file, so one that is gone was deleted while the app runs.
    private bool _wasThere;

    // The file's answers on what is sent when it last said what the app runs as, so another one in it since was put there by someone else.
    private SendingAnswers _known;

    /// <summary>Reads the preferences for a <c>KEYPASTE_HOME</c>.</summary>
    /// <param name="home">The value of <c>KEYPASTE_HOME</c>, or null for the default location.</param>
    internal DesktopPreferences(string? home)
    {
        _path = KeypasteHome.SettingsPath(home);
        IsUnread = !AppSettings.TryLoad(_path, out var onDisk, out _known, out _);
        Current = onDisk;
        _wasThere = File.Exists(_path);
        Internet = new InternetAccess(() => Current.OfflineMode);
    }

    /// <summary>What a change that was refused says: the file is there and can't be read, so nothing was changed.</summary>
    internal const string NotRead = "keypaste can't read app.toml, its settings file, so nothing was changed. Correct or delete the file, then try again.";

    /// <summary>What a change that holds for this run alone says.</summary>
    internal const string NotKept = "That preference could not be saved, so it will not survive a restart. Check that keypaste's folder can be written, then change it again.";

    /// <summary>What a change that stops something being sent says when the file can't be read: it holds for this run alone.</summary>
    internal const string NotKeptUnread = "keypaste can't read app.toml, its settings file, so that change will not survive a restart. Correct or delete the file, then open Settings again to save it.";

    /// <summary>Whether the file is there and has not been read, so the app runs on the defaults and sends nothing.</summary>
    internal bool IsUnread { get; private set; }

    /// <summary>What the app is running as.</summary>
    internal AppSettings Current { get; private set; }

    /// <summary>The app's one way to the internet, which Offline mode closes; everything the app sends goes over a transport from here.</summary>
    internal InternetAccess Internet { get; }

    /// <summary>The idle timeout in the shape the session takes it.</summary>
    /// <remarks>
    /// Always locks: <see cref="AppSettings.IdleTimeoutSeconds"/> clamps into its range on the way
    /// in, so there is no file that produces a session which stays open (docs/security-model.md law 7).
    /// </remarks>
    internal TimeSpan IdleTimeout => TimeSpan.FromSeconds(Current.IdleTimeoutSeconds);

    /// <summary>Whether every vault locks as the computer goes to sleep; read at each sleep, so Settings' switch is in force at once.</summary>
    internal bool LocksOnSleep => Current.LockOnSleep;

    /// <summary>Whether every vault locks when the screen locks; read at each lock, as <see cref="LocksOnSleep"/> is.</summary>
    internal bool LocksWithScreen => Current.LockWithScreen;

    /// <summary>How long a copied value stays on the clipboard; read at each copy, which keeps the time it started with.</summary>
    internal TimeSpan ClearsCopiedAfter() => TimeSpan.FromSeconds(Current.ClearCopiedSeconds);

    /// <summary>How long a revealed value stays shown.</summary>
    internal TimeSpan HidesRevealedAfter => TimeSpan.FromSeconds(Current.HideRevealedSeconds);

    /// <summary>Whether closing the window leaves the app in the menu bar or tray, its open vaults unlocked until they lock.</summary>
    /// <remarks>A Linux desktop may show no tray at all, so there it is off until chosen.</remarks>
    internal bool StaysInTray => Current.StayInTray ?? !OperatingSystem.IsLinux();

    /// <summary>Whether a request's card appears without taking the keyboard from the app in use.</summary>
    internal bool KeepsTyping => Current.KeepTyping;

    /// <summary>Whether the rail and the sidebar are drawn solid on macOS rather than over the system's vibrancy.</summary>
    internal bool ReduceTransparency => Current.ReduceTransparency;

    /// <summary>Whether Hide keypaste from screen capture is on; it acts only where <c>CaptureExclusion</c> is offered.</summary>
    internal bool HidesFromCapture => Current.HideFromCapture;

    /// <summary>Raised after <see cref="Update"/> and <see cref="ReadAgain"/>, so what a setting drives follows it at once.</summary>
    internal event EventHandler? Changed;

    /// <summary>Takes a change the person made and writes it.</summary>
    /// <param name="change">The change alone, applied to this copy and to the file's.</param>
    /// <returns>Why it was not saved, or null once it is.</returns>
    /// <remarks>
    /// The file is read again and gets the change, so nothing this copy only assumed becomes a choice, with what <see cref="Kept"/> adds. While the file can't be read, a change that only stops
    /// something being sent holds for this run (<see cref="NotKeptUnread"/>), and any other changes nothing (<see cref="NotRead"/>); a file
    /// that reads but can't be written leaves the change for this run. The chosen vault, the local account's vaults and the agreement to the
    /// terms of use are taken from the file, since an unlock, <c>keypaste use</c> and the CLI write them behind this copy.
    /// </remarks>
    internal string? Update(Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        string? refused;

        lock (AppSettings.Writing)
        {
            if (!TryRead(out var onDisk, out var answers))
            {
                // A run that never read the file sends nothing already.
                if (IsUnread || !OnlyStopsSending(Current, change(Current)))
                {
                    return NotRead;
                }

                Current = change(Current);
                refused = NotKeptUnread;
            }
            else
            {
                onDisk = onDisk with { TermsAgreed = onDisk.TermsAgreed ?? Current.TermsAgreed };
                Current = change(IsUnread ? onDisk : Current) with { Vault = onDisk.Vault, AccountVaults = onDisk.AccountVaults, TermsAgreed = onDisk.TermsAgreed };
                IsUnread = false;
                refused = Save(Kept(change(onDisk), answers)) ? null : NotKept;
            }
        }

        Told();
        return refused;
    }

    /// <summary>Writes what the app runs as into a file that lost it: all of it once the file is gone, else what <see cref="Kept"/> adds; a file that has it is left as it is.</summary>
    internal void PutBack()
    {
        using var turn = AppSettings.Writing.EnterScope();

        if (TryRead(out var onDisk, out var answers) && Kept(onDisk, answers) is var kept && (IsGone || kept != onDisk))
        {
            Save(kept);
        }
    }

    /// <summary>Reads a file that couldn't be read at the start again, so one that reads now is in force, and puts back what one it had read has lost.</summary>
    internal void ReadAgain()
    {
        PutBack();

        if (IsUnread && AppSettings.TryLoad(_path, out var onDisk, out var answers, out _))
        {
            _known = answers;
            Current = onDisk;
            IsUnread = false;
            Told();
        }
    }

    private bool IsGone => _wasThere && !IsUnread && !File.Exists(_path);

    /// <summary>Reads what a change is written onto: the file, or what the app runs as once a file it had read is gone.</summary>
    private bool TryRead(out AppSettings settings, out SendingAnswers answers)
    {
        if (!AppSettings.TryLoad(_path, out settings, out answers, out _))
        {
            return false;
        }

        if (IsGone)
        {
            // This copy may still say on where the person has since turned it off.
            settings = Current with { QuickUnlock = settings.QuickUnlock };
        }

        return true;
    }

    /// <summary>The one place that decides what a file gets beside a change: what the person stopped being sent, where the file doesn't say otherwise.</summary>
    /// <param name="settings">What would be written.</param>
    /// <param name="answers">What the file says now.</param>
    /// <remarks>
    /// A file recreated from the defaults has no answer, and one mended after a stop that couldn't be saved has the answer from before it; both
    /// would start the sending again at the next start. An answer the file didn't have before is somebody's edit, and stays. Nothing is
    /// added for a file never read, whose stop was only assumed, and nothing the app sends is ever turned on here.
    /// </remarks>
    private AppSettings Kept(AppSettings settings, SendingAnswers answers)
    {
        if (IsUnread)
        {
            return settings;
        }

        if (Current.SendCrashReports == false && IsOld(answers.SendCrashReports, _known.SendCrashReports))
        {
            settings = settings with { SendCrashReports = false };
        }

        if (!Current.CheckForUpdates && IsOld(answers.CheckForUpdates, _known.CheckForUpdates))
        {
            settings = settings with { CheckForUpdates = false };
        }

        if (Current.OfflineMode && IsOld(answers.OfflineMode, _known.OfflineMode))
        {
            settings = settings with { OfflineMode = true };
        }

        return settings;

        static bool IsOld(bool? answer, bool? known) => answer is null || answer == known;
    }

    private bool Save(AppSettings settings)
    {
        if (!AppSettings.Save(_path, settings))
        {
            return false;
        }

        _wasThere = true;

        if (!IsUnread && AppSettings.TryLoad(_path, out var written, out var answers, out _))
        {
            _known = new SendingAnswers(
                (written.SendCrashReports != false) == (Current.SendCrashReports != false) ? answers.SendCrashReports : _known.SendCrashReports,
                written.CheckForUpdates == Current.CheckForUpdates ? answers.CheckForUpdates : _known.CheckForUpdates,
                written.OfflineMode == Current.OfflineMode ? answers.OfflineMode : _known.OfflineMode);
        }

        return true;
    }

    /// <summary>Whether a change turns off something the app sends by itself, or all it sends, and turns none of it on.</summary>
    private static bool OnlyStopsSending(AppSettings before, AppSettings after)
    {
        (bool Was, bool Is)[] sending =
        [
            (!before.OfflineMode, !after.OfflineMode),
            (before.SendCrashReports != false, after.SendCrashReports != false),
            (before.CheckForUpdates, after.CheckForUpdates),
        ];

        return sending.Any(each => each.Was && !each.Is) && sending.All(each => each.Was || !each.Is);
    }

    private void Told()
    {
        if (Current.OfflineMode)
        {
            Internet.EndRequests();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Writes the generator options once at close, leaving other preferences and hand edits alone.</summary>
    internal void KeepGenerator(GeneratorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options != Current.Generator)
        {
            Record(settings => settings with { Generator = options });
        }
    }

    /// <summary>Keeps how the window was left, writing only when it changed.</summary>
    /// <param name="window">The window's layout.</param>
    /// <exception cref="ArgumentNullException"><paramref name="window"/> is null.</exception>
    internal void KeepWindow(WindowLayout window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window != Current.Window)
        {
            Record(settings => settings with { Window = window });
        }
    }

    /// <summary>Keeps the release a check found and when this computer first found it, and the version an update installed; the updater's own records.</summary>
    /// <param name="found">The release found, or null once none is offered.</param>
    /// <param name="installed">The version an update is installing at this quit, or null once the first start on it said so.</param>
    internal void KeepUpdateRecords(FoundRelease? found, string? installed)
    {
        if (found != Current.UpdateFound || !string.Equals(installed, Current.UpdateInstalled, StringComparison.Ordinal))
        {
            Record(settings => settings with { UpdateFound = found, UpdateInstalled = installed });
        }
    }

    /// <summary>Takes the agreement to the terms of use as the file has it, which the CLI may have recorded since this copy was read.</summary>
    /// <returns>What this copy then holds.</returns>
    internal AppSettings ReadAgreement()
    {
        if (AppSettings.TryLoad(_path, out var onDisk) && onDisk.TermsAgreed is { } agreed && agreed != Current.TermsAgreed)
        {
            Current = Current with { TermsAgreed = agreed };
        }

        return Current;
    }

    /// <summary>Keeps what no form saved: the window's layout and the agreement to the terms of use.</summary>
    /// <param name="change">The change, applied to this copy and to the file's.</param>
    /// <remarks>
    /// Nobody pressed a save for this, so every other key stays as the file has it, hand edits made while the app runs
    /// included, but for what <see cref="Kept"/> adds, and a file that does not read whole is left alone and the change lasts for the run.
    /// </remarks>
    /// <returns>Whether the file took it.</returns>
    internal bool Record(Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        using var turn = AppSettings.Writing.EnterScope();
        var read = TryRead(out var onDisk, out var answers);
        Current = change(Current);

        return read && Save(Kept(change(onDisk), answers));
    }
}
