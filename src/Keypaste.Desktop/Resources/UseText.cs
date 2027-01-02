using System.Globalization;
using Keypaste.Access;
using Keypaste.Core;
using Keypaste.Core.Activity;
using Keypaste.Core.Install;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.Resources;

/// <summary>How the Items rows and the detail pane word when something was last used.</summary>
internal static class UseText
{
    /// <summary>When a legal text last changed: <c>Last updated 12 Dec 2026</c>, the same in every culture, as the date is part of the published English text.</summary>
    internal static string LastUpdated(DateOnly day) => string.Format(CultureInfo.CurrentCulture, Strings.LastUpdatedValue, day.ToString("d MMM yyyy", CultureInfo.InvariantCulture));

    /// <summary>"in use", "4m ago", "3h ago", "2d ago" or "never".</summary>
    /// <param name="use">The entry's use.</param>
    /// <param name="now">The time to measure from.</param>
    /// <returns>The words.</returns>
    internal static string LastUsed(EntryUse use, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(use);

        return use.State == EntryUseState.InUse ? Strings.TimeInUse : use.LastUsed is { } at ? Ago(at, now) : Strings.TimeNever;
    }

    /// <summary>A YubiKey as a sheet names it, with its slot where known: "YubiKey · slot 2".</summary>
    internal static string HardwareKey(int? slot) => slot is { } known ? string.Format(CultureInfo.CurrentCulture, Strings.YubiKeyAndSlotValue, known) : Strings.YubiKey;

    /// <summary>The tooltip of a button that Tab passes over, with the key that opens the menu it is in.</summary>
    internal static string WithMenuKey(string tip, string keys) => string.Format(CultureInfo.CurrentCulture, Strings.WithMenuKey, tip, keys);

    internal static string MoreFor(string? label) => string.Format(CultureInfo.CurrentCulture, Strings.MoreForValue, label);

    internal static string EditFieldQuestion(string label) => string.Format(CultureInfo.CurrentCulture, Strings.EditFieldQuestion, label);

    /// <summary>The field label is safe to show when its value is copied.</summary>
    internal static string FieldCopied(string label) => string.Format(CultureInfo.CurrentCulture, Strings.ValueCopied, label);

    /// <summary>Time remaining before the clipboard clears.</summary>
    internal static string ClipboardClearsIn(int seconds) => string.Format(CultureInfo.CurrentCulture, Strings.ClearsInValueS, Count(seconds));

    /// <summary>The idle lock's countdown in the title bar: "Locking in 28 seconds" (A19).</summary>
    internal static string LockingIn(int seconds) =>
        seconds == 1 ? Strings.LockingInOneSecond : string.Format(CultureInfo.CurrentCulture, Strings.LockingInSeconds, seconds);

    /// <summary>What Clear history asks: "Delete all 4? Backups keep them until they roll over."</summary>
    internal static string DeleteAllGenerated(int count) => Plural(count, Strings.DeleteAllGeneratedQuestionOne, Strings.DeleteAllGeneratedQuestion);

    /// <summary>A day and a time to the minute, "Today, 14:02".</summary>
    internal static string DayAndClock(string day, string clock) => string.Format(CultureInfo.CurrentCulture, Strings.DayAndClock, day, clock);

    /// <summary>The list's row for an item being made: "New login", "New API key", the kind's name lowered where it is a word.</summary>
    internal static string NewOfKind(string kind) =>
        string.Format(CultureInfo.CurrentCulture, Strings.NewOfKindValue, kind.Length > 1 && char.IsLower(kind[1]) ? char.ToLower(kind[0], CultureInfo.CurrentCulture) + kind[1..] : kind);

    internal static string NoResultsFor(string query) => string.Format(CultureInfo.CurrentCulture, Strings.NoResultsForValue, query);

    /// <summary>The access strip's sentence for one agent: <c>Claude Code has access until lock</c>.</summary>
    internal static string HasAccessUntilLock(string agent) => string.Format(CultureInfo.CurrentCulture, Strings.HasAccessUntilLockValue, agent);

    /// <summary>The access strip's sentence when several agents hold access.</summary>
    internal static string AgentsHaveAccessUntilLock(int count) => Plural(count, Strings.AgentsHaveAccessUntilLockValueOne, Strings.AgentsHaveAccessUntilLockValue);

    /// <summary>A reused password's finding, by how many logins share it: <c>Password used by 3 logins</c>.</summary>
    internal static string PasswordUsedBy(int logins) => Plural(logins, Strings.PasswordUsedByLoginsValueOne, Strings.PasswordUsedByLoginsValue);

    /// <summary>The Connect sheet's primary action, naming the tool: <c>Connect Cursor</c>.</summary>
    internal static string ConnectTool(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.ConnectToolValue, tool);

    /// <summary>A saved rule's row before its project's name, for a rule that names a type: <c>Secrets in</c>.</summary>
    internal static string TypeIn(string type) => string.Format(CultureInfo.CurrentCulture, Strings.TypeInValue, type);

    /// <summary>How many saved rules the agent also has, before the strip's Review: <c>+ 2 saved rules ·</c>.</summary>
    internal static string SavedRules(int count) => count == 1 ? Strings.OneSavedRule : string.Format(CultureInfo.CurrentCulture, Strings.SavedRulesValue, count);

    /// <summary>The disconnect form's title: <c>Disconnect Cursor?</c>.</summary>
    internal static string DisconnectAsked(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.DisconnectAskedValue, tool);

    /// <summary>The disconnect form's action, named for it: <c>Disconnect Cursor</c>.</summary>
    internal static string Disconnect(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.DisconnectValue, tool);

    /// <summary>The import sheet's sub line: <c>Items come into the Personal vault.</c></summary>
    internal static string ItemsComeInto(string vault) => string.Format(CultureInfo.CurrentCulture, Strings.ItemsComeIntoValue, vault);

    /// <summary>The import review's line on where the items go, before and after the folder's name: <c>All 234 items go into the folder imports.</c></summary>
    internal static (string Before, string After) ItemsGoIntoFolder(int count)
    {
        var parts = Plural(count, Strings.ItemsGoIntoFolderValueOne, Strings.ItemsGoIntoFolderValue, '\n').Split('\n');
        return (parts[0], parts[^1]);
    }

    /// <summary>The import sheet's sub line for an item's own text: <c>From deploy notes, in the Personal vault.</c></summary>
    internal static string VariablesFromItem(string item, string vault) =>
        string.Format(CultureInfo.CurrentCulture, Strings.VariablesFromItemValue, EntryNameSanitizer.Sanitize(item).Text, vault);

    /// <summary>The export sheet's title: <c>Export Personal</c>.</summary>
    internal static string ExportVault(string vault) => string.Format(CultureInfo.CurrentCulture, Strings.ExportVaultValue, vault);

    internal static string DeleteExportNow(string file) => string.Format(CultureInfo.CurrentCulture, Strings.ExportDeleteValueNow, file);

    internal static string NoItemsIn(string place) => string.Format(CultureInfo.CurrentCulture, Strings.NoItemsInValue, place);

    internal static string Version(string version) => string.Format(CultureInfo.CurrentCulture, Strings.VersionValue, version);

    internal static string YubiKeySlot(int slot) => string.Format(CultureInfo.CurrentCulture, Strings.YubiKeySlotValue, slot);

    /// <summary>A pairing's extension version, as its row in Settings › Browser says it: <c>extension 1.0.3</c>.</summary>
    internal static string Extension(string version) => string.Format(CultureInfo.CurrentCulture, Strings.ExtensionValue, version);

    /// <summary>When a pairing was last used, as its row says it: "used just now", "used 3 hours ago", "used yesterday" or "used 5 days ago".</summary>
    internal static string UsedAgo(DateTimeOffset at, DateTimeOffset now)
    {
        var days = (now.ToLocalTime().Date - at.ToLocalTime().Date).Days;

        return now - at < TimeSpan.FromDays(1) ? string.Format(CultureInfo.CurrentCulture, Strings.UsedValue, AgoInWords(at, now))
            : days <= 1 ? Strings.UsedYesterday
            : string.Format(CultureInfo.CurrentCulture, Strings.UsedValue, string.Format(CultureInfo.CurrentCulture, Strings.DaysAgo, days));
    }

    /// <summary>When a site was added to the never-save list, as its row says it: "Added 3 Dec", with the year when it isn't this one.</summary>
    internal static string AddedOn(DateTimeOffset at, DateTimeOffset now) =>
        string.Format(CultureInfo.CurrentCulture, Strings.AddedOnValue, at.Year == now.Year ? PersonTime.DayMonth(at.DateTime) : PersonTime.DayMonthYear(at));

    /// <summary>That a site left the never-save list.</summary>
    internal static string OffersToSaveOn(string site) => string.Format(CultureInfo.CurrentCulture, Strings.OffersToSaveOnValue, site);

    /// <summary>That a site is still on the never-save list.</summary>
    internal static string CouldNotOfferToSaveOn(string site) => string.Format(CultureInfo.CurrentCulture, Strings.CouldNotOfferToSaveOnValue, site);

    /// <summary>Why a pairing's row says old extension, in its tooltip.</summary>
    internal static string ExtensionOlderThan(string version) => string.Format(CultureInfo.CurrentCulture, Strings.ExtensionOlderThanValue, version);

    /// <summary>What keypaste expects of an older extension, in its row's tooltip.</summary>
    internal static string KeypasteExpectsExtension(string version) => string.Format(CultureInfo.CurrentCulture, Strings.KeypasteExpectsExtensionValue, version);

    /// <summary>How to update a Chromium-family browser's extension by hand, at its extensions page's address.</summary>
    internal static string UpdateExtensionAt(string address) => string.Format(CultureInfo.CurrentCulture, Strings.UpdateExtensionAtValue, address);

    /// <summary>"Changed" and the moment, as an item's row says it in its tooltip and to a screen reader.</summary>
    internal static string Changed(DateTimeOffset at) => string.Format(CultureInfo.CurrentCulture, Strings.ChangedValue, PersonTime.Moment(at.ToLocalTime()));

    /// <summary>What keypaste's window choosing a login says happened: <c>github.com changed a password. Pick the login it belongs to…</c>.</summary>
    internal static string SiteChangedAPassword(string site) => string.Format(CultureInfo.CurrentCulture, Strings.SiteChangedAPasswordValue, site);

    /// <summary>A waiting request as the unlock card's row says it to a screen reader: who asked and what for.</summary>
    internal static string Waits(string wording, string who, string what) => string.Format(CultureInfo.CurrentCulture, wording, who, what);

    /// <summary>A request waiting to unlock in one sentence: who asked for a thing, such as a value, or to do what it said.</summary>
    internal static string Asked(bool forAThing, string who, string what) => string.Format(CultureInfo.CurrentCulture, forAThing ? Strings.AskedForValue : Strings.AskedToValue, who, what);

    /// <summary>Seconds left, as <c>42 s</c>.</summary>
    internal static string SecondsShort(int seconds) => string.Format(CultureInfo.CurrentCulture, Strings.SecondsShortValue, seconds);

    /// <summary>A project's own group as Group by Folder titles its section, apart from a folder of the same name.</summary>
    internal static string ProjectSection(string project) => string.Format(CultureInfo.CurrentCulture, Strings.ProjectSection, project);

    /// <summary>A sentence of the app's updates naming a version, such as Update to 1.0.1.</summary>
    internal static string Version(string label, string version) => string.Format(CultureInfo.CurrentCulture, label, version);

    /// <summary>Who updates a package manager's copy: "Homebrew installed this copy, so Homebrew updates it."</summary>
    internal static string InstalledThisCopy(string packageManager) => string.Format(CultureInfo.CurrentCulture, Strings.ValueInstalledThisCopy, packageManager);

    /// <summary>A copy icon's name: Copy and the field's label.</summary>
    internal static string Copy(string label) => string.Format(CultureInfo.CurrentCulture, Strings.CopyValue, label);

    /// <summary>A one-time code's time left, "Next code in 23 s", as its ring is read and its tip says.</summary>
    internal static string NextCodeIn(string timeLeft) => string.Format(CultureInfo.CurrentCulture, Strings.NextCodeInValue, timeLeft);

    /// <summary>An open icon's name: Open and the field's label.</summary>
    internal static string Open(string label) => string.Format(CultureInfo.CurrentCulture, Strings.OpenValue, label);

    /// <summary>Why a length is too short for the rules an item keeps, worded as Core's reasons are.</summary>
    internal static string SavedRulesNeedLength(int needed) => string.Format(CultureInfo.CurrentCulture, Strings.SavedRulesNeedLength, needed);

    /// <summary>A generated password's Delete, naming it by its time.</summary>
    internal static string Delete(string label) => string.Format(CultureInfo.CurrentCulture, Strings.DeleteValue, label);

    /// <summary>The strength in bits, said of the value rather than of the settings.</summary>
    internal static string BitsOnThisValue(uint bits) => Plural(bits, Strings.AboutBitsOnThisValueOne, Strings.AboutBitsOnThisValue);

    internal static string FragileKeyFile(string name) => string.Format(CultureInfo.CurrentCulture, Strings.FragileKeyFileWarningValue, name);

    /// <summary>How a vault derives its key now and how Strengthen would, as Security's details line names them.</summary>
    internal static string KeyDerivationNowAndAfter(VaultKeyDerivation now, VaultKeyDerivation after) =>
        string.Format(CultureInfo.CurrentCulture, Strings.KeyDerivationNowAndAfterValue, Described(now), Described(after));

    private static string Described(VaultKeyDerivation derivation) => derivation.Function == KeyDerivationFunction.AesKdf
        ? derivation.Name
        : string.Format(CultureInfo.CurrentCulture, Strings.KeyDerivationArgon2Value, derivation.Name, derivation.Memory / (1024 * 1024), derivation.Iterations);

    /// <summary>The terminal link a removal takes out, by its path.</summary>
    internal static string KeypasteCommandAt(string path) => string.Format(CultureInfo.CurrentCulture, Strings.TheKeypasteCommandAtValue, path);

    /// <summary>Something a removal could not read, so it leaves it, and why.</summary>
    internal static string CouldNotCheck(string what, string reason) => string.Format(CultureInfo.CurrentCulture, Strings.KeypasteCouldNotCheckValueSoItLeavesItValue, what, reason);

    /// <summary>What the person deletes to take keypaste out of an AI tool, and in which file.</summary>
    /// <param name="entry">keypaste's entry, as it stands in the file.</param>
    /// <param name="file">The tool's settings file, or null when keypaste can't tell which it is.</param>
    /// <param name="known">Whether keypaste read the entry there.</param>
    internal static string DeleteByHand(string entry, string? file, bool known) =>
        string.Format(CultureInfo.CurrentCulture, known ? Strings.DeleteValueInValue : Strings.IfKeypasteIsThereDeleteValueInValue, entry, file ?? Strings.ItsSettingsFile);

    /// <summary>Something at a place keypaste writes that keypaste did not write, or a quick unlock key it could not check, which a removal leaves, and why.</summary>
    internal static string Leaves(string what, string reason) => string.Format(CultureInfo.CurrentCulture, Strings.KeypasteLeavesValueValue, what, reason);

    /// <summary>A tick's name for a screen reader: its row, then what the tick does, as <c>Activity log: Move to Trash</c>.</summary>
    internal static string RemovalChoice(string row, string does) => string.Format(CultureInfo.CurrentCulture, Strings.RemovalChoiceValue, row, does);

    /// <summary>Why the whole of keypaste's folder stays.</summary>
    internal static string FolderStays(string folder, string reason) => string.Format(CultureInfo.CurrentCulture, Strings.ValueStaysBecauseValue, folder, reason);

    /// <summary>What a removal leaves in keypaste's folder, each file by name.</summary>
    internal static string NotKeypastes(IReadOnlyList<string> names, string folder) =>
        string.Format(CultureInfo.CurrentCulture, names.Count == 1 ? Strings.KeypasteDidntPutValueInValueSoItStays : Strings.KeypasteDidntPutValueInValueSoTheyStay, Listed(names), folder);

    /// <summary>What a removal leaves in keypaste's folder when it is too much to name.</summary>
    internal static string NotKeypastesCounted(int count, string folder) => string.Format(CultureInfo.CurrentCulture, Strings.KeypasteDidntPutNFilesInValue, Count(count), folder);

    /// <summary>The copies of AI tools' settings a removal leaves.</summary>
    internal static string OriginalSettingsStay(IReadOnlyList<string> tools) => string.Format(CultureInfo.CurrentCulture, Strings.TheOriginalSettingsOfValueStay, Listed(tools));

    /// <summary>What the person does to remove the app where keypaste can't, in its row.</summary>
    internal static string YouRemoveIt(InstallRoute route) => route.LastRemovalStep switch
    {
        LastRemovalStep.RunRemoveCommand => string.Format(CultureInfo.CurrentCulture, Strings.YouRunValue, route.RemoveCommand),
        LastRemovalStep.WindowsSettingsApps => Strings.YouRemoveItInSettingsApps,
        LastRemovalStep.MacTrash => Strings.YouDragItToTheTrash,
        LastRemovalStep.DeleteAppImage => Strings.YouDeleteTheAppImage,
        LastRemovalStep.DeleteArchiveFiles => Strings.YouDeleteTheFilesYouUnpacked,
        _ => Strings.YouDeleteIt,
    };

    /// <summary>What removes keypaste itself after a removal, the way this copy was installed.</summary>
    internal static string FinishRemoval(InstallRoute route) => route.LastRemovalStep switch
    {
        LastRemovalStep.RunRemoveCommand => string.Format(CultureInfo.CurrentCulture, Strings.ThenRemoveKeypasteItselfByRunningValue, route.RemoveCommand),
        LastRemovalStep.WindowsSettingsApps => Strings.ThenRemoveKeypasteInSettingsApps,
        LastRemovalStep.MacTrash => Strings.ThenDragKeypasteFromApplicationsToTheTrash,
        LastRemovalStep.DeleteAppImage => Strings.ThenDeleteTheKeypasteAppImage,
        LastRemovalStep.DeleteArchiveFiles => Strings.ThenDeleteTheFilesYouUnpackedFromKeypastesArchive,
        _ => Strings.ThenDeleteTheApp,
    };

    /// <summary>A Security finding's keys: how many, and the item whose notes hold them.</summary>
    internal static string KeysInNotes(int count, string item) => Plural(count, Strings.NKeysInTheNotesOfValueOne, Strings.NKeysInTheNotesOfValue, item);

    /// <summary>"Keys left in 4 notes".</summary>
    internal static string KeysLeftIn(int notes) => Plural(notes, Strings.KeysLeftInNNotesOne, Strings.KeysLeftInNNotes);

    /// <summary>What a suggestion offers of an AI tool, by its own name: "Let Claude Code ask for secrets".</summary>
    internal static string LetAsk(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.LetValueAskForSecrets, tool);

    /// <summary>"keypaste couldn't save that Touch ID is off, so it asks again after your next password", and what to do.</summary>
    internal static string NotTurnedOff(string name) => string.Format(CultureInfo.CurrentCulture, Strings.ValueIsStillOnForYourNextPasswordUnlock, name);

    /// <summary>"Touch ID wasn't turned on".</summary>
    internal static string NotTurnedOn(string name) => string.Format(CultureInfo.CurrentCulture, Strings.ValueWasntTurnedOn, name);

    /// <summary>What the receive sheet asks before fetching a link made on another host.</summary>
    internal static string ShareFromHost(string host) => string.Format(CultureInfo.CurrentCulture, Strings.ShareFromHostValue, host);

    /// <summary>What the receive sheet says before Open spends a view: how many times the link still opens.</summary>
    internal static string ShareOpensWarning(int left) => left <= 1
        ? Strings.ShareOpensOnce
        : string.Format(CultureInfo.CurrentCulture, Strings.ShareOpensValueMoreTimes, left);

    /// <summary>What the receive sheet says once it opened: who sent it, whether the link opens again, and to keep what is needed.</summary>
    internal static string ShareOpenedNote(int left, string from)
    {
        var views = left switch
        {
            <= 0 => Strings.ShareOpenedLastView,
            1 => Strings.ShareOpenedOneMore,
            _ => string.Format(CultureInfo.CurrentCulture, Strings.ShareOpenedValueMore, left),
        };
        var lead = from.Length > 0 ? $"{from}." : Strings.OpenedFromAKeypasteLink;
        return $"{lead} {views}";
    }


    /// <summary>What closing loses once a share's last view is spent.</summary>
    internal static string ShareUsedUp(bool isLogin) => isLogin ? Strings.ShareUsedUpLogin : Strings.ShareUsedUpItem;

    /// <summary>What copies of a vault still open with after a change: all the vault had, and that alone where the change only adds to it.</summary>
    internal static string BackupsStillOpen(IReadOnlyList<string> factors, bool alone)
    {
        var format = (factors.Count > 1, alone) switch
        {
            (false, false) => Strings.BackupsStillOpenWithValue,
            (true, false) => Strings.BackupsStillOpenWithValues,
            (false, true) => Strings.BackupsStillOpenWithValueAlone,
            (true, true) => Strings.BackupsStillOpenWithValuesAlone,
        };
        return string.Format(CultureInfo.CurrentCulture, format, Together(factors));
    }

    private static string Together(IReadOnlyList<string> factors) => factors switch
    {
        [var one] => one,
        [var one, var two] => string.Format(CultureInfo.CurrentCulture, Strings.ValueAndValue, one, two),
        _ => string.Format(CultureInfo.CurrentCulture, Strings.ValueValueAndValue, factors[0], factors[1], factors[2]),
    };

    /// <summary>Everything a vault needs to open, which a copy of its file needs too: "this vault's master password and key file".</summary>
    internal static string FactorsOf(Core.Vault vault)
    {
        List<string> factors = [];

        if (vault.HasPassword)
        {
            factors.Add(Strings.MasterPasswordFactor);
        }

        if (vault.KeyfilePath is not null)
        {
            factors.Add(Strings.KeyFileFactor);
        }

        if (vault.HardwareKey is not null)
        {
            factors.Add(Strings.HardwareKeyFactor);
        }

        return string.Format(CultureInfo.CurrentCulture, Strings.ThisVaultsValue, Together(factors));
    }

    /// <summary>What an exported copy will open with, on the export sheet.</summary>
    internal static string OpensWith(string factors) => string.Format(CultureInfo.CurrentCulture, Strings.OpensWithValue, factors);

    /// <summary>Where the copy went and what opens it.</summary>
    internal static string ExportedTo(string path, string factors) =>
        string.Format(CultureInfo.CurrentCulture, Strings.ExportedToValueOpensWithValue, path, factors);

    /// <summary>Who sent a share, as keypaste's server attests it: "From alice@example.com".</summary>
    internal static string ShareFrom(string sender) => string.Format(CultureInfo.CurrentCulture, Strings.ShareFromValue, sender);

    /// <summary>What opening a share tells its sender: who opened it where the open carries the keypaste sign-in, else only that it was opened.</summary>
    internal static string ShareOpeningTells(string? opensAs) => opensAs is null
        ? Strings.ShareOpeningTellsThemItWasOpened
        : string.Format(CultureInfo.CurrentCulture, Strings.ShareOpeningTellsThemAsValue, opensAs);

    /// <summary>A link's receipt for its sender: "Not opened yet", or each open as "Opened by bob@example.com · 29 Nov" or "Opened (not signed in) · 29 Nov".</summary>
    internal static IReadOnlyList<string> ShareReceipt(IReadOnlyList<Core.Online.ShareOpenReceipt> opens)
    {
        ArgumentNullException.ThrowIfNull(opens);

        return opens.Count == 0
            ? [Strings.ShareNotOpenedYet]
            : [.. opens.Select(open => open.By is { } by
                ? string.Format(CultureInfo.CurrentCulture, Strings.ShareOpenedByValueOnValue, EntryNameSanitizer.SanitizeProse(by).Text, PersonTime.DayMonth(open.At.ToLocalTime().DateTime))
                : string.Format(CultureInfo.CurrentCulture, Strings.ShareOpenedNotSignedInOnValue, PersonTime.DayMonth(open.At.ToLocalTime().DateTime)))];
    }

    /// <summary>"Checked 14:32 · 2 links couldn't be checked", when only some of the links answered a check.</summary>
    internal static string CheckedButNot(int links, string at) => Plural(links, Strings.CheckedAtValueButNotNLinksOne, Strings.CheckedAtValueButNotNLinks, at);

    /// <summary>"It expires in 6 days.", rounded down so it never claims more time than is left, as the link's page says it.</summary>
    internal static string ShareExpiresIn(TimeSpan left) => string.Format(CultureInfo.CurrentCulture, Strings.ShareExpiresInValue, ShareTimeLeft(left));

    /// <summary>A link's time left in the largest whole unit that reads naturally: minutes under two hours, hours under two days, then days.</summary>
    internal static string ShareTimeLeft(TimeSpan left)
    {
        var minutes = (long)Math.Floor(left.TotalMinutes);
        if (minutes < 1)
        {
            return Strings.LessThanAMinute;
        }

        if (minutes < 120)
        {
            return minutes == 1 ? Strings.OneMinute : string.Format(CultureInfo.CurrentCulture, Strings.ValueMinutes, minutes);
        }

        var hours = minutes / 60;
        return hours < 48
            ? string.Format(CultureInfo.CurrentCulture, Strings.ValueHours, hours)
            : string.Format(CultureInfo.CurrentCulture, Strings.ValueDays, hours / 24);
    }

    /// <summary>A lifetime the Share sheet offers for a link, such as "24 hours" for <c>24h</c>.</summary>
    internal static string ShareLifetime(string? ttl) => ttl switch
    {
        "1h" => "1 hour",
        "24h" => "24 hours",
        "7d" => "7 days",
        _ => ttl ?? string.Empty,
    };

    /// <summary>What Add to vault did, with how many fields it left out.</summary>
    internal static string ShareAddedItem(string title, string vault, int skipped) => skipped == 0
        ? string.Format(CultureInfo.CurrentCulture, Strings.ShareAddedItemValueToValue, title, vault)
        : Plural(skipped, Strings.ShareAddedItemValueToValueSkippedOne, Strings.ShareAddedItemValueToValueSkipped, title, vault);

    /// <summary>The waiting line: open the link sent to <paramref name="email"/> on this computer.</summary>
    internal static string SignInWaiting(string email) =>
        string.Format(CultureInfo.CurrentCulture, Strings.OpenTheLinkWeSentToValueOnThisComputer, email);

    /// <summary>Waiting…, and how many whole minutes the emailed link has left.</summary>
    internal static string SignInExpiresIn(TimeSpan left)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(left.TotalMinutes));
        var words = minutes == 1 ? Strings.OneMinute : string.Format(CultureInfo.CurrentCulture, Strings.ValueMinutes, minutes);
        return string.Format(CultureInfo.CurrentCulture, Strings.WaitingExpiresInValue, words);
    }

    /// <summary>Why Send again sent no new link, and that the one before still works.</summary>
    internal static string NoNewLink(string why) => string.Format(CultureInfo.CurrentCulture, Strings.NoNewLinkValue, why);

    internal static string SignedInAs(string email) => string.Format(CultureInfo.CurrentCulture, Strings.SignedInAsValue, email);

    internal static string SignOutEveryComputer(string email) => string.Format(CultureInfo.CurrentCulture, Strings.SignOutEveryComputerSignedInAsValue, email);

    internal static string InNotesOf(string item) => string.Format(CultureInfo.CurrentCulture, Strings.InTheNotesOfValue, item);

    internal static string LeftOutOfChecks(string item) => string.Format(CultureInfo.CurrentCulture, Strings.LeftOutOfChecksValue, item);

    internal static string MovedWeakDismissals(string items) => string.Format(CultureInfo.CurrentCulture, Strings.MovedWeakDismissalsValue, items);

    internal static string PutBackInChecks(string item) => string.Format(CultureInfo.CurrentCulture, Strings.PutBackValue, item);

    internal static string AlsoOn(string items) => string.Format(CultureInfo.CurrentCulture, Strings.AlsoOnValue, items);

    internal static string For(string name) => string.Format(CultureInfo.CurrentCulture, Strings.ForValue, name);

    /// <summary>What a value is for, with its vault where several are open.</summary>
    internal static string InVault(string what, string? vault) => vault is null ? what : $"{what} · {vault}";

    internal static string UsedValuesAreKeptIn(string vault) => string.Format(CultureInfo.CurrentCulture, Strings.UsedValuesAreKeptInValue, vault);

    /// <summary>A separator an item or this device remembers, which has no name of its own.</summary>
    internal static string SavedSeparator(string separator) => string.Format(CultureInfo.CurrentCulture, Strings.SavedSeparatorValue, separator);

    /// <summary>A used or copied value the generator history doesn't hold, and why where that is known.</summary>
    internal static string GeneratedNotKept(bool isPassphrase, string? why)
    {
        var said = isPassphrase ? Strings.GeneratedPassphraseNotKept : Strings.GeneratedValueNotKept;
        return string.IsNullOrEmpty(why) ? said : $"{said} {why}";
    }

    internal static string InBrowser(string browser) => string.Format(CultureInfo.CurrentCulture, Strings.InBrowserValue, browser);

    internal static string UpdateIn(string browser) => string.Format(CultureInfo.CurrentCulture, Strings.UpdateInBrowserValue, browser);

    internal static string NothingFilledOn(string site) => string.Format(CultureInfo.CurrentCulture, Strings.NothingFilledOnValue, site);

    internal static string CopyInto(string vault) => string.Format(CultureInfo.CurrentCulture, Strings.CopyIntoValue, vault);

    internal static string ChangedElsewhere(string vault) => string.Format(CultureInfo.CurrentCulture, Strings.ValueChangedElsewhere, vault);

    internal static string Expired(DateTimeOffset at) => string.Format(CultureInfo.CurrentCulture, Strings.ExpiredValue, PersonTime.Date(at.ToLocalTime()));

    internal static string Expires(DateTimeOffset at) => string.Format(CultureInfo.CurrentCulture, Strings.ExpiresValue, PersonTime.Date(at.ToLocalTime()));

    internal static string Marked(DateTimeOffset at) => string.Format(CultureInfo.CurrentCulture, Strings.MarkedValue, PersonTime.Date(at.ToLocalTime()));

    /// <summary>What moving keys into a stage does: the item joins it with these variables.</summary>
    internal static string JoinsStage(string item, string stage, string variables) => string.Format(CultureInfo.CurrentCulture, Strings.ValueJoinsValueWithValue, item, stage, variables);

    internal static string MovedIntoStage(string keys, string item, string stage) => string.Format(CultureInfo.CurrentCulture, Strings.MovedValueIntoValue, keys, item, stage);

    /// <summary>A project tag whose stage is cased wrong: "Resend's tag env:acme-api:Prod isn't a stage name, so no stage reads it".</summary>
    internal static string TagIsNotAnEnvironment(string item, string tag) => string.Format(CultureInfo.CurrentCulture, Strings.ValuesTagValueIsntAStageName, item, tag);

    /// <summary>"Resend is in prod now.", once its tag names a stage.</summary>
    internal static string ItemIsInStage(string item, string stage) => string.Format(CultureInfo.CurrentCulture, Strings.ItemIsInStageValue, item, stage);

    internal static string ChangeTo(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.ChangeToValue, stage);

    /// <summary>
    /// When a quit may install a ready update, as Settings says it: "after 5:12 today", "after 5:12 tomorrow", "after 5:12 on
    /// Thursday" within the week, else the date and the time; local time, in the person's culture.
    /// </summary>
    internal static string InstallsAfter(DateTimeOffset from, DateTimeOffset now)
    {
        var at = from.ToLocalTime();
        var days = (at.Date - now.ToLocalTime().Date).Days;
        var clock = PersonTime.Clock(at);

        return days switch
        {
            0 => string.Format(CultureInfo.CurrentCulture, Strings.InstallsWhenYouQuitTodayFromValue, clock),
            1 => string.Format(CultureInfo.CurrentCulture, Strings.InstallsWhenYouQuitTomorrowFromValue, clock),
            > 1 and < 7 => string.Format(CultureInfo.CurrentCulture, Strings.InstallsWhenYouQuitOnDayFromValue, PersonTime.WeekdayName(at), clock),
            _ => string.Format(CultureInfo.CurrentCulture, Strings.InstallsWhenYouQuitFromValue, PersonTime.Moment(at)),
        };
    }

    /// <summary>A time as how long ago it was, in its largest whole unit.</summary>
    /// <param name="at">The time.</param>
    /// <param name="now">The time to measure from.</param>
    /// <returns>"just now", "4m ago", "3h ago" or "2d ago".</returns>
    internal static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var elapsed = now - at;

        return elapsed switch
        {
            _ when elapsed < TimeSpan.FromMinutes(1) => Strings.TimeJustNow,
            _ when elapsed < TimeSpan.FromHours(1) => string.Format(CultureInfo.CurrentCulture, Strings.TimeMinutesAgoShort, (int)elapsed.TotalMinutes),
            _ when elapsed < TimeSpan.FromDays(1) => string.Format(CultureInfo.CurrentCulture, Strings.TimeHoursAgoShort, (int)elapsed.TotalHours),
            _ => string.Format(CultureInfo.CurrentCulture, Strings.TimeDaysAgoShort, (int)elapsed.TotalDays),
        };
    }

    /// <summary>A date as the detail pane's metadata rows show it: <c>yyyy-MM-dd · 22 days ago</c>, local time.</summary>
    /// <param name="at">The time, or null.</param>
    /// <param name="now">The time to measure from.</param>
    /// <returns>The row's text, or empty.</returns>
    internal static string Dated(DateTimeOffset? at, DateTimeOffset now)
    {
        if (at is not { } when)
        {
            return string.Empty;
        }

        return $"{PersonTime.Date(when.ToLocalTime())} · {DaysAgo(when, now)}";
    }

    /// <summary>A day as Details' Created row shows it: "12 Aug 2025", local time; empty for none.</summary>
    internal static string Day(DateTimeOffset? at) => at is { } when ? PersonTime.DayMonthYear(when.ToLocalTime()) : string.Empty;

    /// <summary>A time as how long ago it was, in words, in its largest whole unit: "just now", "25 minutes ago", "1 hour ago" or "3 days ago".</summary>
    internal static string AgoInWords(DateTimeOffset at, DateTimeOffset now)
    {
        var elapsed = now - at;

        return elapsed switch
        {
            _ when elapsed < TimeSpan.FromMinutes(1) => Strings.TimeJustNow,
            _ when elapsed < TimeSpan.FromMinutes(2) => Strings.TimeMinuteAgo,
            _ when elapsed < TimeSpan.FromHours(1) => string.Format(CultureInfo.CurrentCulture, Strings.TimeMinutesAgo, (int)elapsed.TotalMinutes),
            _ when elapsed < TimeSpan.FromHours(2) => Strings.TimeHourAgo,
            _ when elapsed < TimeSpan.FromDays(1) => string.Format(CultureInfo.CurrentCulture, Strings.TimeHoursAgo, (int)elapsed.TotalHours),
            _ => DaysAgo(at, now),
        };
    }

    /// <summary>How long ago a time was, in weeks from the second one, and the day itself once four have passed, since a month on the count of days says less than the day.</summary>
    private static string AgoOrDay(DateTimeOffset at, DateTimeOffset now) => (now - at).TotalDays switch
    {
        < 14 => AgoInWords(at, now),
        < 28 and var days => string.Format(CultureInfo.CurrentCulture, Strings.WeeksAgo, (int)days / 7),
        _ => Day(at),
    };

    /// <summary>
    /// Details' Changed row: how long since the item changed and who changed it where that is known, "1 hour ago, by you", "2 days ago, by
    /// Claude Code", "Just now, from a terminal", "3 days ago, merged from another program", or the time alone; the day itself once four weeks have passed.
    /// </summary>
    /// <param name="at">When it changed.</param>
    /// <param name="now">The time to measure from.</param>
    /// <param name="logged">The change the audit log records at that moment, or null.</param>
    /// <param name="byYou">Whether the person made it in this app's pane this run.</param>
    internal static string ChangedAgo(DateTimeOffset at, DateTimeOffset now, EntryChange? logged, bool byYou)
    {
        var ago = Capitalized(AgoOrDay(at, now));

        return logged switch
        {
            { Way: EntryChangeWay.Agent, By: { Length: > 0 } agent } => string.Format(CultureInfo.CurrentCulture, Strings.ValueByValue, ago, EntryNameSanitizer.Sanitize(agent).Text),
            { Way: EntryChangeWay.Terminal } => string.Format(CultureInfo.CurrentCulture, Strings.ValueFromATerminal, ago),
            { Way: EntryChangeWay.Merge } => string.Format(CultureInfo.CurrentCulture, Strings.ValueMergedFromAnotherProgram, ago),
            _ when byYou => ByYou(ago),
            _ => ago,
        };
    }

    /// <summary>"4 Dec 2026, by you": when the person did something in this app.</summary>
    internal static string ByYou(string when) => string.Format(CultureInfo.CurrentCulture, Strings.ValueByYou, when);

    /// <summary>A reason Core words for a line of its own, as the sentence a screen says.</summary>
    internal static string AsSentence(string reason) => Capitalized(reason) + ".";

    /// <summary>A sentence's words inside another one.</summary>
    internal static string InsideSentence(string words) => words.Length == 0 ? words : char.ToLower(words[0], CultureInfo.CurrentCulture) + words[1..];

    /// <summary>Words that complete a sentence, standing as one of their own.</summary>
    internal static string Capitalized(string words) => words.Length == 0 ? words : char.ToUpper(words[0], CultureInfo.CurrentCulture) + words[1..];

    /// <summary>How many whole days ago a time was: "today", "1 day ago" or "22 days ago".</summary>
    internal static string DaysAgo(DateTimeOffset at, DateTimeOffset now) => (int)(now - at).TotalDays switch
    {
        <= 0 => Strings.DayToday,
        1 => Strings.DayOneAgo,
        var days => string.Format(CultureInfo.CurrentCulture, Strings.DaysAgo, days),
    };

    /// <summary>A moment as the detail pane's expiry row shows it: <c>yyyy-MM-dd HH:mm</c>, local time.</summary>
    /// <param name="at">The time, or null.</param>
    /// <returns>The row's text, or empty.</returns>
    internal static string LocalMinute(DateTimeOffset? at) =>
        at is { } moment ? PersonTime.Moment(moment.ToLocalTime()) : string.Empty;

    /// <summary>The Agents card's one line.</summary>
    /// <param name="access">What the card shows.</param>
    /// <param name="seeing">The attached agents that can name the entry without having asked yet.</param>
    /// <returns>
    /// "cursor", "ci-staging · token", "claude-code can see it · nothing released"
    /// or "None active": who, never when, which the lines say.
    /// </returns>
    internal static string Summary(EntryAgentAccess? access, IReadOnlyList<string> seeing)
    {
        ArgumentNullException.ThrowIfNull(seeing);

        if (access is null)
        {
            return "None active";
        }

        if (access.Clients.Count > 0)
        {
            return access.Clients[0].Client;
        }

        if (access.Waiting)
        {
            return "a request is waiting";
        }

        return seeing.Count > 0 ? $"{Listed(seeing)} can see it · nothing released" : "None active";
    }

    /// <summary>Names as one list: <c>Claude Code, Cursor and VS Code</c>.</summary>
    internal static string Listed(IReadOnlyList<string> names) => names.Count == 1
        ? names[0]
        : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";

    /// <summary>How many lines the Agents card lists under its summary.</summary>
    internal const int MaximumLines = 5;

    /// <summary>The Agents row's lines: each client that received the entry, when last and how often.</summary>
    /// <param name="access">What agents did with the entry.</param>
    /// <param name="now">The time to measure from.</param>
    /// <returns>Names, times and counts, never a value; none when no client received it, where the summary speaks.</returns>
    internal static IReadOnlyList<string> Lines(EntryAgentAccess access, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(access);

        if (access.Clients.Count == 0)
        {
            return [];
        }

        var clients = access.Clients.Select(client =>
            string.Join(DetailSeparator, EntryNameSanitizer.Sanitize(client.Client).Text, AgoInWords(client.LastAt, now), Releases(client.Releases)));

        return [.. clients.Take(MaximumLines)];
    }

    /// <summary>A generated password's row in an item: "Generated 2 days ago", "Generated 3 weeks ago" or "Generated 12 Aug 2025".</summary>
    internal static string GeneratedAgo(DateTimeOffset at, DateTimeOffset now) => string.Format(CultureInfo.CurrentCulture, Strings.GeneratedValue, AgoOrDay(at, now));

    /// <summary>A custom field's generated value's row: "PIN, generated 2 days ago".</summary>
    internal static string FieldGeneratedAgo(string field, DateTimeOffset at, DateTimeOffset now) =>
        string.Format(CultureInfo.CurrentCulture, Strings.ValueGeneratedValue, EntryNameSanitizer.Sanitize(field).Text, AgoOrDay(at, now));

    /// <summary>A paste into Add field: "3 lines pasted".</summary>
    internal static string LinesPasted(int count) => Plural(count, Strings.ValueLinesPastedOne, Strings.ValueLinesPasted);

    /// <summary>The paste's button that makes each line a field: "Add 3 fields".</summary>
    internal static string AddFields(int count) => Plural(count, Strings.AddValueFieldsOne, Strings.AddValueFields);

    /// <summary>What to do with a paste's lines before Save: "Add the 3 fields or keep them as one value first."</summary>
    internal static string AddOrKeepFirst(int count) => Plural(count, Strings.AddOrKeepFirstOne, Strings.AddOrKeepFirst);

    /// <summary>A variable's name with a place to wrap after each <c>_</c>, so one too long for its column breaks between its words.</summary>
    internal static string NameToWrap(string name) => name.Replace("_", "_\u200B", StringComparison.Ordinal);

    /// <summary>How often an agent was released an item: "once" or "2 times".</summary>
    internal static string Releases(int count) => count == 1 ? Strings.ReleasedOnce : string.Format(CultureInfo.CurrentCulture, Strings.ReleasedValueTimes, count);

    /// <summary>What reading a file changed or kept in one value, a sentence for each and never the value; empty when nothing, as for a comment after a quoted value, which is whole.</summary>
    internal static string Reading(IReadOnlyList<DotEnvNoteKind> notes) => string.Join(' ', notes.Where(note => note != DotEnvNoteKind.CommentAfterQuotes).Select(note => note switch
    {
        DotEnvNoteKind.InlineCommentRemoved => Strings.ReadingLeftOutComment,
        DotEnvNoteKind.LiteralInterpolation => string.Format(CultureInfo.CurrentCulture, Strings.ReadingKeptLiteral, "$NAME", "${NAME}"),
        _ => throw new ArgumentOutOfRangeException(nameof(notes), note, "a note with no sentence"),
    }));

    /// <summary>"DB_PASSWORD, API_KEY: Text after ' #' is read as a comment…": the lines a comment was cut from, then what that means.</summary>
    internal static string ReadingLeftOutCommentIn(IReadOnlyList<string> names) => string.Format(CultureInfo.CurrentCulture, Strings.LinesReading, string.Join(", ", names), Strings.ReadingLeftOutComment);

    /// <summary>"new. ${...} is stored as written, not filled in.": a line's status, then what reading did to its value, as a screen reader hears them.</summary>
    internal static string StatusThen(string status, string reading) => string.Format(CultureInfo.CurrentCulture, Strings.StatusThenReading, status, reading);

    /// <summary>What a paste's save did, for its toast: "Saved 3 variables in dev."</summary>
    internal static string Saved(int count, string stage) => count == 1
        ? string.Format(CultureInfo.CurrentCulture, Strings.SavedOneVariableInValue, stage)
        : string.Format(CultureInfo.CurrentCulture, Strings.SavedVariablesInValue, count, stage);

    /// <summary>"dev, staging and prod", or the one name there is.</summary>
    internal static string And(IReadOnlyList<string> names) => names.Count < 2
        ? string.Concat(names)
        : string.Format(CultureInfo.CurrentCulture, Strings.ValueAndValue, string.Join(", ", names.Take(names.Count - 1)), names[^1]);

    /// <summary>A file review's heading: "Import .env.staging".</summary>
    internal static string ImportFile(string file) => string.Format(CultureInfo.CurrentCulture, Strings.ImportFileValue, file);

    /// <summary>"Delete acme-api?"</summary>
    internal static string DeleteEnvironment(string name) => string.Format(CultureInfo.CurrentCulture, Strings.DeleteProjectValue, name);

    /// <summary>Where an export's items came, once imported: "Items came into Personal."</summary>
    internal static string ItemsCameInto(string vault) => string.Format(CultureInfo.CurrentCulture, Strings.ItemsCameIntoValue, vault);

    /// <summary>A received share's Save, naming its vault: "Save to Personal".</summary>
    internal static string SaveTo(string vault) => string.Format(CultureInfo.CurrentCulture, Strings.SaveToValue, vault);

    /// <summary>What a made link carries when it is the whole item: "Whole item · 6 fields".</summary>
    internal static string SharedWhole(int count) => $"{Strings.WholeItem} · {FieldsCount(count)}";

    internal static string SharePassphraseLength(int least) => string.Format(CultureInfo.CurrentCulture, Strings.SharePassphraseAtLeastValue, least);

    /// <summary>How many fields Share's Whole item carries: "6 fields".</summary>
    internal static string FieldsCount(int count) => Plural(count, Strings.ValueFieldsOne, Strings.ValueFields);

    /// <summary>A button that deletes what it names: "Delete keypaste-services".</summary>
    internal static string DeleteNamed(string name) => string.Format(CultureInfo.CurrentCulture, Strings.DeleteValue, name);

    /// <summary>What the undo notice says once an item went to Trash: "fabrikam.com moved to Trash".</summary>
    internal static string MovedToTrash(string name) => string.Format(CultureInfo.CurrentCulture, Strings.ValueMovedToTrash, name);

    /// <summary>"1 stage", "3 stages".</summary>
    internal static string Stages(int count) => Plural(count, Strings.OneStage, Strings.StagesValue);

    /// <summary>"Deleted acme-api."</summary>
    internal static string DeletedEnvironment(string name) => string.Format(CultureInfo.CurrentCulture, Strings.DeletedProjectValue, name);

    private static LinkReason Whole(string sentence) => new(string.Empty, sentence, string.Empty);

    // Every language's sentence holds the name as {0}, wherever that falls in it.
    private static LinkReason Around(string sentence, string name, string field = "")
    {
        const string place = "{0}";
        var at = sentence.IndexOf(place, StringComparison.Ordinal);

        return new LinkReason(Filled(sentence[..at]), name, Filled(sentence[(at + place.Length)..]));

        string Filled(string part) => string.Format(CultureInfo.CurrentCulture, part, string.Empty, field);
    }

    /// <summary>"Postgres and Resend", or three names and how many more, so what is said of many stays one sentence.</summary>
    internal static string FirstNames(IReadOnlyList<string> names) => names.Count <= 4
        ? Listed(names)
        : $"{string.Join(", ", names.Take(3))} {AndMore(names.Count - 3)}";

    /// <summary>What <see cref="FirstNames"/> says, of places whose names are drawn apart.</summary>
    /// <param name="places">The places, each by its name.</param>
    internal static IReadOnlyList<Word> FirstPlaces(IReadOnlyList<IReadOnlyList<Word>> places)
    {
        List<Word> words = [];

        var shown = places.Count <= 4 ? places.Count : 3;
        var more = places.Count - shown;

        foreach (var (index, place) in places.Take(shown).Index())
        {
            if (index > 0)
            {
                words.Add(new Word(more == 0 && index == shown - 1 ? string.Format(CultureInfo.CurrentCulture, Strings.ValueAndValue, string.Empty, string.Empty) : ", "));
            }

            words.AddRange(place);
        }

        return more == 0 ? words : [.. words, new Word(" " + AndMore(more))];
    }

    /// <summary>What a list's last line counts: <c>and 2 more</c>.</summary>
    internal static string AndMore(int count) => string.Format(CultureInfo.CurrentCulture, Strings.AndValueMore, Count(count));

    /// <summary>"1 linked value", "4 linked values".</summary>
    internal static string LinkedValues(int count) => Plural(count, Strings.LinkedValuesOne, Strings.LinkedValues);

    /// <summary>"Renamed acme-api to billing."</summary>
    internal static string RenamedEnvironment(string from, string to) => string.Format(CultureInfo.CurrentCulture, Strings.RenamedProjectValue, from, to);

    /// <summary>"Line 3", for a line of a file or a paste.</summary>
    internal static string Line(int line) => string.Format(CultureInfo.CurrentCulture, Strings.LineValue, line);

    /// <summary>"also changes dev and staging", under a pasted name whose item other stages read.</summary>
    internal static string AlsoChanges(IReadOnlyList<string> stages) =>
        string.Format(CultureInfo.CurrentCulture, Strings.AlsoChangesValue, stages.Count switch
        {
            1 => stages[0],
            _ => string.Format(CultureInfo.CurrentCulture, Strings.ValueAndValue, string.Join(", ", stages.Take(stages.Count - 1)), stages[^1]),
        });

    /// <summary>What Copy as .env asks before a protected stage's values leave.</summary>
    internal static string CopyProtected(string stage, int count) => count == 1
        ? string.Format(CultureInfo.CurrentCulture, Strings.CopyOneProtectedValue, stage)
        : string.Format(CultureInfo.CurrentCulture, Strings.CopyProtectedValues, stage, count);

    /// <summary>What the copy ask says of a protected stage: "prod is protected; the clipboard clears shortly."</summary>
    internal static string ProtectedClipboardClears(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.ValueIsProtectedClipboardClears, stage);

    /// <summary>The copy ask's button: "Copy 7 values", or "Copy value" for one.</summary>
    internal static string CopyValues(int count) => count == 1 ? Strings.CopyTheValue : string.Format(CultureInfo.CurrentCulture, Strings.CopyCountValues, count);

    /// <summary>Where first run's terminal line goes: "Add it to ~/.zshrc yourself. keypaste never edits that file."</summary>
    internal static string AddThisLineTo(string file) => string.Format(CultureInfo.CurrentCulture, Strings.AddThisLineToValue, file);

    /// <summary>The days a certificate has left at its row's end: "20 days", "Under a day" or "Expired".</summary>
    internal static string DaysLeft(int days) => days < 0 ? Strings.Expired : days == 0 ? Strings.UnderADay : Days(days);

    /// <summary>The same in full, for the row's tip and a screen reader: "expires in 20 days", "expires in under a day" or "Expired".</summary>
    internal static string CertificateExpiresIn(int days) => days == 0 ? Strings.ExpiresInUnderADay : ExpiresIn(days);

    /// <summary>How far off a day is: "in 20 days", "in 1 day", or "expired 3 days ago" once past.</summary>
    internal static string InDays(int days) => days switch
    {
        < 0 => string.Format(CultureInfo.CurrentCulture, Strings.ExpiredDaysAgo, -days),
        1 => Strings.InOneDay,
        _ => string.Format(CultureInfo.CurrentCulture, Strings.InDays, days),
    };

    /// <summary>When a database user's item expires, as the server card says it: "Expired", "expires tomorrow" or "expires in 5 days".</summary>
    internal static string ExpiresIn(int days) => days switch
    {
        <= 0 => Strings.Expired,
        1 => Strings.ExpiresInOneDay,
        _ => string.Format(CultureInfo.CurrentCulture, Strings.ExpiresInValueDays, days),
    };

    /// <summary>How many users the vault keeps on a database server.</summary>
    internal static string UsersOnServer(int count) => count == 1
        ? Strings.OneUserOnThisServer
        : string.Format(CultureInfo.CurrentCulture, Strings.ValueUsersOnThisServer, count);

    /// <summary>What Edit's offer to move a server's other users to the new host and port says.</summary>
    internal static string UpdateOtherUsers(int count) => Plural(count, Strings.UpdateTheOtherUsersValueOne, Strings.UpdateTheOtherUsersValue);

    /// <summary>What a screen reader says of a fold in Items' list: what it holds, how many, and whether it is folded.</summary>
    internal static string Fold(bool folded, string title, string count) =>
        string.Format(CultureInfo.CurrentCulture, folded ? Strings.FoldedSpoken : Strings.OpenSpoken, title, count);

    /// <summary>"Show …" for a folded fold, "Hide …" for an open one.</summary>
    internal static string ShowOrHide(bool folded, string what) =>
        string.Format(CultureInfo.CurrentCulture, folded ? Strings.ShowValue : Strings.HideValue, what);

    internal static string CommandsUsed(int count) => Plural(count, Strings.ACommandUsed, Strings.CommandsUsedValue);

    /// <summary>A count as the app shows it, in the person's culture and grouped as it groups thousands; nothing for zero where <paramref name="hideZero"/>, as a sidebar place shows no empty count.</summary>
    internal static string Count(long count, bool hideZero = false) =>
        hideZero && count == 0 ? string.Empty : count.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>
    /// A phrase or sentence round a count: its one-form for one, its other form for every other count, zero included, with the count as
    /// {0} and what follows it after. Its forms are a pair of labels, or wording a rule keeps in code, such as a request card's.
    /// </summary>
    internal static string Plural(long count, string one, string other, params object[] after) =>
        string.Format(CultureInfo.CurrentCulture, Form(count, one, other), [Count(count), .. after]);

    // Which of a sentence's two forms a count takes, for a sentence that agrees with a count it doesn't show.
    private static string Form(long count, string one, string other) => count == 1 ? one : other;

    /// <summary>After how many denials a request shows no card: "After 2 denials".</summary>
    internal static string AfterDenials(int count) => Plural(count, Strings.AfterOneDenial, Strings.AfterDenials);

    /// <summary>"1 item", "341 items".</summary>
    internal static string Items(int count) => Plural(count, Strings.ItemCountOne, Strings.ItemCount);

    /// <summary>"2 open", how many vaults a search of all vaults covers.</summary>
    internal static string VaultsOpen(int count) => string.Format(CultureInfo.CurrentCulture, Strings.ValueOpen, count);

    /// <summary>"2 requests waiting", the tray menu's count of those waiting for an answer.</summary>
    internal static string RequestsWaiting(int count) => Plural(count, Strings.RequestsWaitingOne, Strings.RequestsWaiting);

    /// <summary>"keypaste, 2 requests waiting", what the tray icon says of itself.</summary>
    internal static string TrayWaiting(int count) => Plural(count, Strings.TrayRequestsWaitingOne, Strings.TrayRequestsWaiting);

    /// <summary>"1 project", "3 projects".</summary>
    internal static string Projects(int count) => Plural(count, Strings.ProjectCountOne, Strings.ProjectCount);

    /// <summary>"1 vault", "2 vaults".</summary>
    internal static string Vaults(int count) => Plural(count, Strings.VaultCountOne, Strings.VaultCount);

    /// <summary>"1 byte", "512 bytes".</summary>
    internal static string Bytes(long count) => Plural(count, Strings.ByteCountOne, Strings.ByteCount);

    /// <summary>"1 second", "30 seconds".</summary>
    internal static string Seconds(long count) => Plural(count, Strings.SecondCountOne, Strings.SecondCount);

    /// <summary>"1 minute", "15 minutes".</summary>
    internal static string Minutes(long count) => Plural(count, Strings.OneMinute, Strings.ValueMinutes);

    /// <summary>"1 hour", "24 hours".</summary>
    internal static string Hours(long count) => Plural(count, Strings.ValueHoursOne, Strings.ValueHours);

    /// <summary>"1 day", "7 days".</summary>
    internal static string Days(long count) => Plural(count, Strings.ValueDaysOne, Strings.ValueDays);

    /// <summary>"1 variable", "6 variables".</summary>
    internal static string Variables(int count) => Plural(count, Strings.VariableCountOne, Strings.VariableCount);

    /// <summary>"1 value", "3 values".</summary>
    internal static string Values(int count) => Plural(count, Strings.ValueCountOne, Strings.ValueCount);

    /// <summary>How many times a share link opens: "1 view", "3 views".</summary>
    internal static string Views(int count) => Plural(count, Strings.ViewCountOne, Strings.ViewCount);

    /// <summary>"1 link", "3 links".</summary>
    internal static string Links(int count) => Plural(count, Strings.LinkCountOne, Strings.LinkCount);

    /// <summary>Keys found in an item's notes: "1 key", "4 keys".</summary>
    internal static string EnvironmentsAndKeys(int environments, int keys) => string.Format(CultureInfo.CurrentCulture, Strings.EnvironmentsAndKeysValue, Plural(environments, Strings.OneEnvironment, Strings.EnvironmentsCount), Keys(keys));

    internal static string Keys(int count) => Plural(count, Strings.KeyCountOne, Strings.KeyCount);

    /// <summary>The activity log's records an integrity check read: "1 record", "4,812 records".</summary>
    internal static string Records(int count) => Plural(count, Strings.RecordCountOne, Strings.RecordCount);

    /// <summary>Folders a log line names: "1 group", "3 groups".</summary>
    internal static string Groups(int count) => Plural(count, Strings.GroupCountOne, Strings.GroupCount);

    /// <summary>Secrets a log line names: "1 secret", "5 secrets".</summary>
    internal static string Secrets(int count) => Plural(count, Strings.SecretCountOne, Strings.SecretCount);

    /// <summary>The items past those a list names: "1 more item", "4 more items".</summary>
    internal static string MoreItems(int count) => Plural(count, Strings.MoreItemCountOne, Strings.MoreItemCount);

    /// <summary>The items past those a finding names: "1 other item", "4 other items".</summary>
    internal static string OtherItems(int count) => Plural(count, Strings.OtherItemCountOne, Strings.OtherItemCount);

    /// <summary>What Trash asks before deleting the chosen items: "Delete 1 item forever?".</summary>
    internal static string DeleteItemsForeverQuestion(int count) => Plural(count, Strings.DeleteItemsForeverQuestionOne, Strings.DeleteItemsForeverQuestion);

    /// <summary>The button that deletes from Trash for good: "Delete forever" for one item, "Delete 4 items forever" for more.</summary>
    internal static string DeleteItemsForever(int count) => Plural(count, Strings.DeleteForever, Strings.DeleteItemsForeverValue);

    /// <summary>What Trash says once items were restored: "1 item is back.".</summary>
    internal static string ItemsAreBack(int count) => Plural(count, Strings.ItemsAreBackOne, Strings.ItemsAreBack);

    /// <summary>What Trash says once emptied.</summary>
    internal static string TrashEmptied(int count) => Plural(count, Strings.TrashEmptiedOne, Strings.TrashEmptied);

    /// <summary>
    /// What the app says after a vault's one-time upgrade: that other devices need updating, then a line for each thing it changed; when only this
    /// computer's agent rules were reset, that alone. Blocks are named only beside what was reset, since on their own nothing changed for them. Null when nothing was.
    /// </summary>
    internal static string? Upgraded(UnlockUpgrade upgrade)
    {
        List<string> lines = upgrade.Vault is null ? [] : [Strings.VaultUpgraded];

        if (upgrade.Vault is { FieldsTyped: > 0 } typed)
        {
            lines.Add(Plural(typed.FieldsTyped, Strings.FieldsGotATypeOne, Strings.FieldsGotAType));
        }

        if (upgrade.Vault is { VariablesSplit: > 0 } split)
        {
            lines.Add(Plural(split.VariablesSplit, Strings.VariablesBecameItemsOne, Strings.VariablesBecameItems));
        }

        if (upgrade.RulesReset > 0)
        {
            var reset = Plural(upgrade.RulesReset, Strings.AgentPermissionsWereResetOne, Strings.AgentPermissionsWereReset);
            lines.Add(upgrade.KeepsBlocks ? $"{reset} {Strings.YourBlocksStayed}" : reset);
        }

        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    /// <summary>A merge's notice, past the changes it names: "One more was merged the same way.".</summary>
    internal static string MoreMergedTheSameWay(int count) => Plural(count, Strings.MoreMergedTheSameWayOne, Strings.MoreMergedTheSameWay);

    /// <summary>What a moved vault's notice says of the tools repointed to it: "Cursor now reaches this vault in its new place.".</summary>
    internal static string NowReachThisVault(int count, string tools) => string.Format(CultureInfo.CurrentCulture, Form(count, Strings.NowReachesThisVaultOne, Strings.NowReachesThisVault), tools);

    /// <summary>What deleting a folder does, as its question says it: "The folder is deleted, with the folder Work / AWS inside it. Its 3 items go to Trash."</summary>
    /// <param name="items">How many items it and the folders inside it hold.</param>
    /// <param name="inside">How many folders are inside it.</param>
    /// <param name="folders">Their names.</param>
    internal static string DeletingFolder(int items, int inside, string folders)
    {
        var deleted = inside == 0 ? Strings.TheFolderIsDeleted : string.Format(CultureInfo.CurrentCulture, Strings.TheFolderIsDeletedValue, WithFoldersInside(inside, folders));
        return items == 0 ? $"{deleted} {Strings.ItHoldsNoItems}" : $"{deleted} {Plural(items, Strings.ItsItemGoesToTrash, Strings.ItsItemsGoToTrash)}";
    }

    /// <summary>"Deleted the folder. Its 3 items are in Trash."</summary>
    internal static string DeletedFolder(int items) => items == 0 ? Strings.DeletedTheFolder : $"{Strings.DeletedTheFolder} {Plural(items, Strings.ItsItemIsInTrash, Strings.ItsItemsAreInTrash)}";

    /// <summary>The folders a deleted folder holds, as its question names them: "with the folder AWS inside it".</summary>
    internal static string WithFoldersInside(int count, string folders) => string.Format(CultureInfo.CurrentCulture, Form(count, Strings.WithFoldersInsideOne, Strings.WithFoldersInside), folders);

    /// <summary>"1 folder", "3 folders".</summary>
    internal static string Folders(int count) => Plural(count, Strings.FolderCountOne, Strings.FolderCount);

    /// <summary>Project stages a log line names: "1 set", "3 sets".</summary>
    internal static string Sets(int count) => Plural(count, Strings.SetCountOne, Strings.SetCount);

    /// <summary>The tray's status with several vaults open: "2 vaults unlocked".</summary>
    internal static string VaultsUnlocked(int count) => Plural(count, Strings.VaultsUnlockedOne, Strings.VaultsUnlocked);

    /// <summary>Why a vault that won't open can still be had back: how many backups are kept beside it, after <paramref name="why"/>.</summary>
    internal static string BackupsKeptBeside(int count, string why) =>
        string.Format(CultureInfo.CurrentCulture, Form(count, Strings.BackupsKeptBesideOne, Strings.BackupsKeptBeside), why, Count(count));

    /// <summary>The activity log's note on lines it could not read as records.</summary>
    internal static string UnreadableLogLines(int count) => Plural(count, Strings.OneLineOfThisLogCouldNotBeRead, Strings.LinesOfThisLogCouldNotBeRead);

    /// <summary>Why an item is on the reminders list: its expiry date is within the days the reminder looks ahead.</summary>
    internal static string ExpiryWithinNextDays(int days) => Plural(days, Strings.ExpiryWithinTheNextDayOne, Strings.ExpiryWithinTheNextDays);

    /// <summary>The warning for activity records this version cannot check.</summary>
    internal static string NewerRecordWarning(int count) => Plural(count, Strings.NewerRecordWarningOne, Strings.NewerRecordWarning);

    /// <summary>The integrity check's headline when records were edited.</summary>
    internal static string RecordsWereEdited(int count) => Plural(count, Strings.ActivityCheckedOneRecordWasEdited, Strings.ActivityCheckedRecordsWereEdited);

    /// <summary>What a saved search's editor says of what meets it: "1 item matches", "3 items match".</summary>
    internal static string ItemsMatch(int count) => Plural(count, Strings.ItemsMatchOne, Strings.ItemsMatch);

    /// <summary>What is left once a one-time code is set up: "Enter the current code on github.com to finish".</summary>
    internal static string EnterTheCurrentCodeOn(string host) => string.Format(CultureInfo.CurrentCulture, Strings.EnterTheCurrentCodeOnXToFinish, host);

    /// <summary>An item's history heading, the current version counted: "History · 5 versions".</summary>
    internal static string HistoryHeading(int count) => Plural(count, Strings.HistoryVersionsOne, Strings.HistoryVersions);

    /// <summary>What was done to fields to make a version, by their names: "Changed A, B", "Added A", "Renamed A to B" or "Removed A".</summary>
    internal static string FieldsChanged(FieldChangeKind kind, string names) => string.Format(
        CultureInfo.CurrentCulture,
        kind switch
        {
            FieldChangeKind.Added => Strings.AddedValue,
            FieldChangeKind.Removed => Strings.RemovedValue,
            FieldChangeKind.Renamed => Strings.RenamedValue,
            _ => Strings.ChangedValue,
        },
        names);

    /// <summary>A field's old and new name, "STAGING_KEY to PROD_KEY".</summary>
    internal static string NameToName(string from, string to) => string.Format(CultureInfo.CurrentCulture, Strings.ValueToValue, from, to);

    /// <summary>How long ago, starting a cell: "Just now" or "1 hour ago".</summary>
    internal static string AgoAtStart(DateTimeOffset at, DateTimeOffset now) => Capitalized(AgoInWords(at, now));

    /// <summary>What deleting from Trash erases, for one item or several, and the vault it leaves.</summary>
    internal static string ErasedForever(int count, string vault) =>
        string.Format(CultureInfo.CurrentCulture, Form(count, Strings.ErasedForeverOne, Strings.ErasedForever), vault);

    /// <summary>When a deleted item last changed, where nothing else tells it from another.</summary>
    internal static string ChangedAt(string moment) => string.Format(CultureInfo.CurrentCulture, Strings.ChangedAtValue, moment);

    /// <summary>What Trash says once several items were deleted for good.</summary>
    internal static string ItemsGoneForever(int count) => Plural(count, Strings.ItemsGoneForeverOne, Strings.ItemsGoneForever);

    /// <summary>What Trash's detail says while several items are chosen: "3 items selected".</summary>
    internal static string ItemsSelected(int count) => Plural(count, Strings.ItemsSelectedOne, Strings.ItemsSelected);

    /// <summary>Diagnostics' line on the crash reports waiting: "2 crash reports are waiting to be sent.".</summary>
    internal static string CrashReportsWaiting(int count) => Plural(count, Strings.CrashReportsWaitingOne, Strings.CrashReportsWaiting);

    /// <summary>What a screen reader says of a Group by choice, and whether it is the one chosen.</summary>
    internal static string GroupBy(string way, bool chosen) =>
        string.Format(CultureInfo.CurrentCulture, chosen ? Strings.GroupBySpokenChosen : Strings.GroupBySpoken, way);

    /// <summary>The agent mark's words on a row: that an agent used the item, and when.</summary>
    internal static string AgentUsedIt(string when) => string.Format(CultureInfo.CurrentCulture, Strings.AgentUsedItValue, when);

    /// <summary>What a screen reader says of Ascending or Descending, and whether it is the way the sort runs.</summary>
    internal static string SortWay(string way, bool chosen) =>
        string.Format(CultureInfo.CurrentCulture, chosen ? Strings.SortWaySpokenChosen : Strings.SortWaySpoken, way);

    /// <summary>The search field's menu row that keeps the search in effect: Save this search “env”.</summary>
    internal static string SaveThisSearch(string query) => string.Format(CultureInfo.CurrentCulture, Strings.SaveThisSearchValue, query);

    /// <summary>The search field's menu row that runs what is typed: Search “env”.</summary>
    internal static string SearchFor(string query) => string.Format(CultureInfo.CurrentCulture, Strings.SearchForValue, query);

    /// <summary>The line under a new project's name: the vault it is made in.</summary>
    internal static string NewProjectIn(string vault) => string.Format(CultureInfo.CurrentCulture, Strings.NewProjectInValue, vault);

    /// <summary>The folder start's line while the folder is read for its <c>.env</c> files.</summary>
    internal static string ReadingFolder(string folder) => string.Format(CultureInfo.CurrentCulture, Strings.ReadingFolderValue, folder);

    /// <summary>Under a new project's name that names a project already in the vault.</summary>
    internal static string ProjectExists(string project) => string.Format(CultureInfo.CurrentCulture, Strings.ProjectExistsValue, project);

    /// <summary>
    /// Under a new project's name that core's rule refuses, in the screen's words: the separator it holds, or a control character; any other
    /// refusal in core's own words.
    /// </summary>
    internal static string ProjectNameRefused(string project, string refusal)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(refusal);

        var separator = project.IndexOfAny(['/', '\\']);

        return separator >= 0
            ? string.Format(CultureInfo.CurrentCulture, Strings.ProjectNameCantContainValue, project[separator])
            : project.Any(char.IsControl) ? Strings.ProjectNameControlCharacters
            : refusal.Length > 0 ? char.ToUpper(refusal[0], CultureInfo.CurrentCulture) + refusal[1..]
            : refusal;
    }

    /// <summary>The search field's placeholder, naming how many items the vault in view holds: Search 341 items.</summary>
    internal static string SearchVault(string vault) => string.Format(CultureInfo.CurrentCulture, Strings.SearchValue, vault);

    internal static string SearchItems(int count) => Plural(count, Strings.SearchValueItemsOne, Strings.SearchValueItems);

    /// <summary>An item suggestion's copy button while the search hands back: the keys that copy its password, username and one-time code.</summary>
    internal static string CopyWithKeys(string password, string username, string oneTimeCode) =>
        string.Format(CultureInfo.CurrentCulture, Strings.CopyWithKeysValue, password, username, oneTimeCode);

    /// <summary>An item suggestion's copy button in the window's own search: the keys that copy its password and that open it.</summary>
    internal static string CopyOrOpenWithKeys(string password, string open) =>
        string.Format(CultureInfo.CurrentCulture, Strings.CopyOrOpenWithKeysValue, password, open);

    /// <summary>The search bar's words with what they name.</summary>
    internal static string SearchScope(string scope) => string.Format(CultureInfo.CurrentCulture, Strings.SearchScopeValue, scope);

    /// <summary>What joins the parts of a suggestion's second line.</summary>
    public const string DetailSeparator = " · ";

    /// <summary>What stands between a project and its stages.</summary>
    public const string StageMark = " › ";

    /// <summary>A folder's, tag's or website's suggestion's second line: the term it writes and how many items it holds.</summary>
    internal static string TermWithCount(string term, int count) => Plural(count, Strings.TermWithOneValue, Strings.TermWithCountValue, term);

    /// <summary>What Trash says of restored items whose folder is gone: one by its title, several by their count.</summary>
    internal static string RestoredWithoutFolder(IReadOnlyList<string> titles) => titles is [var title]
        ? string.Format(CultureInfo.CurrentCulture, Strings.RestoredWithoutFolderValue, title, Strings.NoFolder)
        : string.Format(CultureInfo.CurrentCulture, Strings.SeveralRestoredWithoutFolder, Count(titles.Count), Strings.NoFolder);

    /// <summary>The folder a search found an item by, such as "in Work".</summary>
    internal static string InFolder(string folder) => string.Format(CultureInfo.CurrentCulture, Strings.InFolderValue, folder);

    /// <summary>A project's stage as a line names it, such as "billing › prod".</summary>
    internal static string ProjectStage(ProjectMembership stage) =>
        string.Format(CultureInfo.CurrentCulture, Strings.ProjectStageValue, EntryNameSanitizer.Sanitize(stage.Project).Text, EntryNameSanitizer.Sanitize(stage.Environment).Text);

    /// <summary>Where a variable is on one line, such as "billing › prod", "2 stages in billing" or "3 stages in 2 projects".</summary>
    internal static string StageLine(StageSummary where) => where switch
    {
        { Project: { } project, Stage: { } stage } => ProjectStage(new ProjectMembership(project, stage)),
        { Project: { } project } => string.Format(CultureInfo.CurrentCulture, Strings.StagesInProjectValue, where.Stages, EntryNameSanitizer.Sanitize(project).Text),
        _ => string.Format(CultureInfo.CurrentCulture, Strings.StagesInProjectsValue, where.Stages, where.Projects),
    };

    /// <summary>"username hostmaster", the username a search found an item by.</summary>
    internal static string MatchedUsername(string username) => string.Format(CultureInfo.CurrentCulture, Strings.MatchedUsernameValue, username);

    /// <summary>The tags a search found an item by, such as "tag work" or "tags work, aws".</summary>
    internal static string MatchedTags(IEnumerable<string> tags)
    {
        var listed = tags.ToList();
        return string.Format(CultureInfo.CurrentCulture, listed.Count == 1 ? Strings.MatchedTagValue : Strings.MatchedTagsValue, string.Join(", ", listed));
    }

    /// <summary>The fields whose names a search found an item by, such as "field Region" or "fields Region, Account".</summary>
    internal static string MatchedFields(IReadOnlyList<string> names) =>
        string.Format(CultureInfo.CurrentCulture, names.Count == 1 ? Strings.MatchedFieldValue : Strings.MatchedFieldsValue, string.Join(", ", names));

    /// <summary>The attachments whose names a search found an item by, such as "attachment lease.pdf".</summary>
    internal static string MatchedAttachments(IReadOnlyList<string> names) =>
        string.Format(CultureInfo.CurrentCulture, names.Count == 1 ? Strings.MatchedAttachmentValue : Strings.MatchedAttachmentsValue, string.Join(", ", names));

    /// <summary>The search field's tooltip, with the chord that reaches it.</summary>
    internal static string SearchWithKeys(string keys) => string.Format(CultureInfo.CurrentCulture, Strings.SearchWithKeysValue, keys);

    /// <summary>Why an import did nothing: a refused one's reason already says that nothing was imported, a failed copy's or save's doesn't.</summary>
    internal static string ImportNotDone(string reason, bool refused) =>
        refused ? reason : $"{reason} Nothing was imported. Correct that, then choose the file again.";

    /// <summary>Why an export can't come in while the vault has its folder twice, and what to do.</summary>
    internal static string FolderNamedMoreThanOnce(string folder, int count) => string.Format(CultureInfo.CurrentCulture, Strings.FolderNamedMoreThanOnceValue, count, folder);

    /// <summary>The search field's accessible name, with the scope the hidden pill would name.</summary>
    internal static string SearchWithScope(string scope) => string.Format(CultureInfo.CurrentCulture, Strings.SearchWithScopeValue, scope);

    /// <summary>How many items a search found, as a screen reader is told.</summary>
    internal static string Results(int count) => count switch
    {
        0 => Strings.NoResults,
        1 => Strings.OneResult,
        _ => string.Format(CultureInfo.CurrentCulture, Strings.ValueResults, count),
    };

    // "dev", "dev and prod", "dev, staging and prod".
    private static string Sentence(IReadOnlyList<string> names) => names.Count switch
    {
        0 => string.Empty,
        1 => names[0],
        _ => And(names),
    };

    /// <summary>A certificate's expiry date and how long until it, as its field row says them.</summary>
    internal static string ExpiresOn(string date, string inDays) => string.Format(CultureInfo.CurrentCulture, Strings.ExpiresOnXInY, date, inDays);

    /// <summary>How many days before expiry a certificate's row warns.</summary>
    internal static string WarnsAt(int days) => Plural(days, Strings.WarnsAtXDaysOne, Strings.WarnsAtXDays);

    /// <summary>A field typed outside this app, which agents still get as its confirmed type.</summary>
    internal static string TypedElsewhere(string type, string heldAs) => string.Format(CultureInfo.CurrentCulture, Strings.TypedXElsewhereAgentsGetItAsYUntilYouConfirm, type, heldAs);

    /// <summary>The button that confirms a field's type on this computer.</summary>
    internal static string ConfirmType(string type) => string.Format(CultureInfo.CurrentCulture, Strings.ConfirmX, type);

    /// <summary>The question before one field's type changes.</summary>
    internal static string ChangeFieldType(string field, string type) => string.Format(CultureInfo.CurrentCulture, Strings.MakeXY, field, type);

    /// <summary>The question before several fields' types change.</summary>
    internal static string ChangeFieldsTypes(int count) => Plural(count, Strings.ChangeXFieldsTypesOne, Strings.ChangeXFieldsTypes);

    /// <summary>The button that changes one field's type.</summary>
    internal static string MakeIt(string type) => string.Format(CultureInfo.CurrentCulture, Strings.MakeItX, type);

    /// <summary>What a change lets agents do more with a value, from what they had to what they get.</summary>
    /// <param name="gain">Who gets more, and what a request got and gets then.</param>
    /// <param name="field">The field.</param>
    internal static string NowGet(AgentGain gain, string field)
    {
        var who = gain.Who.Name is { } named ? EntryNameSanitizer.Sanitize(named, AgentNames.MaximumLength).Text : null;
        var value = EntryNameSanitizer.Sanitize(field).Text;
        var words = (gain.Before, gain.After) switch
        {
            (AccessRule.Block, AccessRule.Ask) => who is null ? Strings.AgentsCouldNeverGetNowAskValue : Strings.AgentCouldNeverGetNowAsksValue,
            (AccessRule.Block, _) => who is null ? Strings.AgentsCouldNeverGetNowGetValue : Strings.AgentCouldNeverGetNowGetsValue,
            _ => who is null ? Strings.AgentsHadToAskNowGetValue : Strings.AgentHadToAskNowGetsValue,
        };

        return who is null ? string.Format(CultureInfo.CurrentCulture, words, value) : string.Format(CultureInfo.CurrentCulture, words, who, value);
    }

    /// <summary>What agents get from a Reference: what its source gives.</summary>
    internal static string AgentsGetWhatGives(string source) => string.Format(CultureInfo.CurrentCulture, Strings.AgentsGetWhatXGives, source);

    /// <summary>A new item's kind button, as a screen reader says it.</summary>
    internal static string ChangeKind(string kind) => string.Format(CultureInfo.CurrentCulture, Strings.ChangeKindOfNewItem, kind);

    /// <summary>The fields a new item kept when its kind changed.</summary>
    internal static string KeptFrom(string kind, string fields) => string.Format(CultureInfo.CurrentCulture, Strings.KeptFromXY, kind, fields);

    /// <summary>A pasted line's type chip when keypaste guessed the type.</summary>
    internal static string Guessed(string type) => string.Format(CultureInfo.CurrentCulture, Strings.GuessedType, type);

    /// <summary>A pasted line's type, as a screen reader says it.</summary>
    internal static string TypeOf(string key, string type) => string.Format(CultureInfo.CurrentCulture, Strings.TypeOfXIsY, key, type);

    /// <summary>Which agent can get a one-time code's setup key, as the person allowed it.</summary>
    internal static string CanGetItsSetupKey(string who) => string.Format(CultureInfo.CurrentCulture, Strings.XCanGetItsSetupKeyYouAllowedItInKeypaste, who);

    /// <summary>Which agent can get a field's value, as the person allowed it.</summary>
    internal static string CanGetItsValue(string who) => string.Format(CultureInfo.CurrentCulture, Strings.XCanGetItsValueYouAllowedItInKeypaste, who);

    /// <summary>What the notice after the unlock says about an item whose changes a lock dropped, naming the item, never a value.</summary>
    internal static string ChangesNotSavedAtLock(string item) => string.Format(CultureInfo.CurrentCulture, Strings.ChangesToItemNotSavedAtLock, item);

    /// <summary>What a quit asks about when it would lose more than one form: <c>what you typed in 2 items</c>.</summary>
    internal static string WhatYouTypedIn(int items) => string.Format(CultureInfo.CurrentCulture, Strings.WhatYouTypedInItems, Items(items));

    /// <summary>What the notice after the unlock says of an import a lock lost, naming the file it came from.</summary>
    internal static string ImportNotSavedAtLock(string file) => string.Format(CultureInfo.CurrentCulture, Strings.ImportNotSavedAtLock, file);

    /// <summary>What the notice after the unlock says of a merge a lock lost, naming the conflicted copy it took from.</summary>
    internal static string MergeNotSavedAtLock(string file) => string.Format(CultureInfo.CurrentCulture, Strings.MergeNotSavedAtLock, file);

    /// <summary>What stands under a field whose save another device's changes refused, while their conflicted copy waits beside the vault.</summary>
    internal static string NotSavedReviewCopy(string file) => string.Format(CultureInfo.CurrentCulture, Strings.NotSavedReviewConflictedCopy, file);

    /// <summary>What Delete asks before a field goes: <c>Delete API_TOKEN?</c>.</summary>
    internal static string DeleteField(string? field) => string.Format(CultureInfo.CurrentCulture, Strings.DeleteFieldPrompt, field);

    /// <summary>What the undo notice says once an empty field takes a key.</summary>
    internal static string FieldAdded(string field) => string.Format(CultureInfo.CurrentCulture, Strings.FieldAddedNotice, field);

    /// <summary>What the undo notice says once a key or a certificate is replaced.</summary>
    internal static string FieldReplaced(string field, bool kept) => string.Format(CultureInfo.CurrentCulture, kept ? Strings.FieldReplacedKeptInHistory : Strings.FieldReplaced, field);

    /// <summary>What the undo notice says once a field is deleted.</summary>
    internal static string FieldDeleted(string field, bool kept) => string.Format(CultureInfo.CurrentCulture, kept ? Strings.FieldDeletedKeptInHistory : Strings.FieldDeleted, field);

    /// <summary>The stages that read a value: "keypaste-services › prod reads it.", two by name, then how many more; empty for none.</summary>
    internal static string StagesReadIt(IReadOnlyList<ProjectMembership> stages) => stages switch
    {
        [] => string.Empty,
        [var only] => string.Format(CultureInfo.CurrentCulture, Strings.StageReadsIt, ProjectStage(only)),
        [var first, var second] => string.Format(CultureInfo.CurrentCulture, Strings.TwoStagesReadIt, ProjectStage(first), ProjectStage(second)),
        [var first, var second, ..] => string.Format(CultureInfo.CurrentCulture, Strings.MoreStagesReadIt, ProjectStage(first), ProjectStage(second), stages.Count - 2),
    };

    /// <summary>The line under one switch of what an agent can find.</summary>
    /// <param name="row">The switch.</param>
    /// <param name="items">How many items the vault holds.</param>
    internal static string About(ScopeSwitch row, int items) => row.Kind switch
    {
        ScopeKind.Everything => Plural(items, Strings.AllValueItemsAndLaterOne, Strings.AllValueItemsAndLater),
        ScopeKind.Projects => row.State == SwitchState.Partly ? Plural(row.On, Strings.ValueProjectsNamesOne, Strings.ValueProjectsNames) : Strings.EveryProjectsNames,
        ScopeKind.Others => Strings.OtherItemsSearchedByName,
        ScopeKind.ReadValues => Strings.PutsAValueIntoTheConversation,
        _ => Strings.SearchedByName,
    };

    /// <summary>A folder the person picked and how much is in it: <c>Folder, 8 items</c>.</summary>
    internal static string FolderWith(int items) => string.Format(CultureInfo.CurrentCulture, Strings.FolderWithValue, Items(items));

    /// <summary>What an answer for a row covers, as its menu says before it is chosen.</summary>
    /// <param name="row">The row.</param>
    /// <param name="cover">What a change of it is about.</param>
    /// <param name="agent">What the agent is called, or null for all agents.</param>
    /// <param name="maker">The company that made it, or null where nobody can say.</param>
    internal static IReadOnlyList<Word> Covers(AccessNode row, AccessCover cover, string? agent, string? maker)
    {
        return row.Kind switch
        {
            AccessNodeKind.Everything when agent is null => Said(string.Format(CultureInfo.CurrentCulture, cover.IsForLater ? Strings.EverythingAgentsCanSee : Strings.EverythingAgentsCanSeeNow, Strings.ProdIncluded)),
            AccessNodeKind.Everything => Said(string.Format(CultureInfo.CurrentCulture, cover.IsForLater ? Strings.EverythingValueCanSee : Strings.EverythingValueCanSeeNow, agent, Strings.ProdIncluded)),
            AccessNodeKind.Projects => Said(cover.IsForLater ? string.Format(CultureInfo.CurrentCulture, Strings.EveryProjectAndLater, Strings.ProdIncluded) : Plural(cover.Projects, Strings.ProjectsTickedNowOne, Strings.ProjectsTickedNow, Strings.ProdIncluded)),
            AccessNodeKind.Production => Said(cover.IsForLater ? Strings.ProductionAndLater : Strings.ProductionTickedNow),
            AccessNodeKind.PrivateKeys when row.Place.InSight && row.Actions == AccessActions.Use => Said(Strings.EveryPrivateKeyAndPasskey),
            AccessNodeKind.ReadValues => Said(maker is null ? Strings.ShowsValuesWhereItsCompanyGetsThem : string.Format(CultureInfo.CurrentCulture, Strings.ShowsValuesWhereValueGetsThem, maker)),
            AccessNodeKind.Change when row.Place.InSight => [.. row.Name, new Word(Strings.InEverythingItCanSee)],
            _ when row.Actions != AccessActions.Use => row.Name,
            AccessNodeKind.Project => [.. row.Name, new Word(Strings.InCommandsAllEnvironments)],
            AccessNodeKind.Environment => [.. SettingWords.Place(row.Place), new Word(Strings.InCommandsAndKeysAddedLater)],
            AccessNodeKind.Outside => [.. row.Name, new Word(Strings.AndWhatYouAddLater)],
            AccessNodeKind.Folder => [.. SettingWords.Place(row.Place), new Word(Strings.AndWhatYouAddLater)],
            AccessNodeKind.Item or AccessNodeKind.Field => [.. row.Name, new Word(Strings.InCommands)],
            _ => row.Name,
        };

        static IReadOnlyList<Word> Said(string words) => [new Word(words)];
    }

    /// <summary>That a row's answer was given for all agents, on the page of one.</summary>
    internal static string SetForAllAgents(string agent) => string.Format(CultureInfo.CurrentCulture, Strings.SetForAllAgentsValueAlone, agent);

    /// <summary>What a tool about to be connected finds outside projects.</summary>
    internal static string CanFind(IReadOnlyList<string> names) => string.Format(CultureInfo.CurrentCulture, Strings.ItCanFindValue, FirstNames(names));

    /// <summary>Over what is set for one agent alone.</summary>
    internal static string OnlyFor(string agent) => string.Format(CultureInfo.CurrentCulture, Strings.OnlyForValue, agent);

    /// <summary>How many things are set for one agent alone.</summary>
    internal static string Overrides(int count) => Plural(count, Strings.OneOverride, Strings.ValueOverrides);

    /// <summary>How many values an agent may ask for in one request: <c>One at a time</c>, <c>Up to 4</c>.</summary>
    internal static string ValuesAtOnce(int most) => Plural(most, Strings.OneAtATime, Strings.UpToValue);

    /// <summary>Why a tool can't be let ask for more values at once yet, and what to do first.</summary>
    internal static string UpToUntilAllowed(int most) => string.Format(CultureInfo.CurrentCulture, Strings.UpToValueUntilYouAllowSomething, Count(most));

    /// <summary>How many values a card is about, where not all of them are in view.</summary>
    internal static string ValuesAskedFor(int asked) => Plural(asked, Strings.ValueAskedForScroll, Strings.ValuesAskedForScroll);

    /// <summary>How many of them are ticked: <c>2 of 3</c>.</summary>
    internal static string SomeOf(int some, int all) => string.Format(CultureInfo.CurrentCulture, Strings.XOfYLabel, Count(some), Count(all));

    /// <summary>What loads keypaste in a tool that has nothing to type for it.</summary>
    internal static string StartAgain(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.StartValueAgainToLoadIt, tool);

    /// <summary>What the connect sheet says over the command that adds keypaste to a tool.</summary>
    internal static string CommandAddsKeypasteTo(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.ThisCommandAddsKeypasteToValue, tool);

    /// <summary>The same where only keypaste can run the command.</summary>
    internal static string OnlyCommandAddsKeypasteTo(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.ThisCommandAddsKeypasteToValueItself, tool);

    /// <summary>What keypaste makes before it runs the command.</summary>
    internal static string MakesTheLinkFirst(string link) => string.Format(CultureInfo.CurrentCulture, Strings.KeypasteFirstMakesTheLinkItUsesValue, link);

    /// <summary>What repairing a connection does.</summary>
    internal static string RemovesAndAdds(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.ThisRemovesKeypasteFromValueAndAddsItAgain, tool);

    /// <summary>The title of the sheet that repairs a tool's connection.</summary>
    internal static string RepairTool(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.RepairToolValue, tool);

    /// <summary>What a vault does with a tool that is set up and not connected in it.</summary>
    internal static string IsSetUpNotHere(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.ValueIsSetUpNotInThisVault, tool);

    /// <summary>What stands over the lines of what a tool would get here.</summary>
    /// <param name="tool">The tool.</param>
    /// <param name="isAsOthers">Whether another tool gets the same.</param>
    internal static string WouldGet(string tool, bool isAsOthers) => string.Format(CultureInfo.CurrentCulture, isAsOthers ? Strings.ValueWouldGetWhatOtherToolsGet : Strings.ValueWouldGetWhatAllAgentsGet, tool);

    /// <summary>One thing a tool would get: <c>Use without asking: Development, until lock</c>.</summary>
    /// <param name="row">What it may do there.</param>
    /// <param name="end">When it ends, or nothing where that says nothing.</param>
    internal static string Gets(AccessNode row, string end)
    {
        var place = Word.Join(row.Kind is AccessNodeKind.ReadValues or AccessNodeKind.Changes or AccessNodeKind.Change or AccessNodeKind.Project or AccessNodeKind.Environment or AccessNodeKind.Folder ? SettingWords.Place(row.Place) : row.Name);
        var way = row.Answers.Contains(AccessRule.Allow) ? Strings.ValueWithoutAskingForValue : Strings.ValueIfYouAllowItForValue;
        var words = string.Format(CultureInfo.CurrentCulture, way, row.Actions == AccessActions.Use ? Strings.UseKeys : row.Kind == AccessNodeKind.Changes ? Strings.AddAndChangeItems : SettingWords.Action(row.Actions), place);
        return end.Length > 0 ? $"{words}, {end}" : words;
    }

    /// <summary>That a tool reads keys marked not secret.</summary>
    internal static string ReadsMarked => string.Format(CultureInfo.CurrentCulture, Strings.ValueWithoutAskingForValue, SettingWords.Action(AccessActions.Read), Strings.KeysMarkedNotSecret);

    /// <summary>The question a tool asks by itself.</summary>
    internal static string OwnQuestionOf(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.ValuesOwnQuestion, tool);

    /// <summary>What taking out the lines that stop a tool's own question does.</summary>
    /// <param name="tool">The tool's name.</param>
    internal static string TakeOutToAskAgain(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.TakeTheseLinesOutAndValueMayAskAgain, tool);

    /// <summary>What it says over the lines that go into a file.</summary>
    internal static string LinesAddKeypasteTo(string tool, string file) => string.Format(CultureInfo.CurrentCulture, Strings.TheseLinesAddKeypasteToValue, tool, file);

    /// <summary>The wait while a tool is looked for.</summary>
    internal static string LookingFor(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.LookingForValue, tool);

    /// <summary>What to do once keypaste is added.</summary>
    internal static string Then(string next) => string.Format(CultureInfo.CurrentCulture, Strings.ThenValue, next);

    /// <summary>What to paste into a tool so that it adds keypaste itself.</summary>
    /// <param name="lines">The command it runs, or the lines it adds.</param>
    /// <param name="file">The file the lines go into, or null for a command.</param>
    /// <param name="next">What the person does afterwards, or null for nothing.</param>
    internal static string SetUpPrompt(string lines, string? file, string? next)
    {
        var end = next is null ? Strings.ThenTellMeItIsDone : string.Format(CultureInfo.CurrentCulture, Strings.ThenTellMeToValue, next);
        var start = file is null ? Strings.SetUpPromptCommand : string.Format(CultureInfo.CurrentCulture, Strings.SetUpPromptLines, file);
        return $"{start}\n\n{lines}\n\n{end}";
    }

    /// <summary>What to type in a connected tool that hasn't loaded keypaste yet.</summary>
    internal static string TypeIn(string command, string tool) => string.Format(CultureInfo.CurrentCulture, Strings.TypeValueInTool, command, tool);

    /// <summary>That agents can't reach the vault, and why.</summary>
    internal static string AgentsCantReach(string? reason) =>
        reason is null ? Strings.AgentsCantReachThisVault : string.Format(CultureInfo.CurrentCulture, Strings.AgentsCantReachThisVaultValue, reason.TrimEnd('.'));

    /// <summary>That every request is refused, and why.</summary>
    internal static string EveryRequestIsRefused(string? reason) =>
        reason is null ? Strings.EveryRequestIsRefused : string.Format(CultureInfo.CurrentCulture, Strings.EveryRequestIsRefusedValue, reason.TrimEnd('.'));

    /// <summary>Where a vault was and is: its folders, or its files where the folder is the same or its name is another.</summary>
    /// <param name="vault">What it is called.</param>
    /// <param name="from">The file it was, or null where nobody knows.</param>
    /// <param name="now">The file it is.</param>
    internal static IReadOnlyList<Word> WhereItWas(string vault, string? from, string now)
    {
        var isFolder = from is null || (Path.GetFileName(from) == Path.GetFileName(now) && Path.GetDirectoryName(from) != Path.GetDirectoryName(now));
        return from is null
            ? Words(Strings.IsNowInValue, 0, Shown(now))
            : Words(Strings.WasInAndIsNowInValue.Replace("{0}", vault, StringComparison.Ordinal), 1, Shown(from), Shown(now));

        string Shown(string path) => ShownPath.Of(isFolder ? Path.GetDirectoryName(path)! : path);

        // Its paths stand apart from keypaste's words.
        static IReadOnlyList<Word> Words(string format, int first, params string[] paths)
        {
            List<Word> words = [];
            var rest = format;

            foreach (var (index, path) in paths.Index())
            {
                var parts = rest.Split(string.Create(CultureInfo.InvariantCulture, $"{{{first + index}}}"), 2);
                words.AddRange([new Word(parts[0]), new Word(path, IsName: true)]);
                rest = parts[1];
            }

            return [.. words, new Word(rest)];
        }
    }

    /// <summary>That nobody can check a tool, and what that ends.</summary>
    internal static string NobodyCanCheck(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.AnyProgramCanUseTheNameEndsValue, tool);

    /// <summary>That any program that uses a tool's name has what is set for it.</summary>
    internal static string AnyProgramGets(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.AnyProgramGetsWhatYouSetValue, tool);

    /// <summary>That the person will be asked whether a tool is still theirs, and what waits for that.</summary>
    internal static string AsksIfStillYours(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.AsksIfStillYoursValue, tool);

    /// <summary>What the person said of a tool that isn't theirs.</summary>
    internal static string IsntYours(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.YouSaidThisIsntYourValue, tool);

    /// <summary>An agent and what it wants to do, as "use your shopfront dev keys".</summary>
    internal static string WantsTo(string agent, string act) => string.Format(CultureInfo.CurrentCulture, Strings.ValueWantsTo, agent, act);

    /// <summary>An agent that wants keys from two projects.</summary>
    internal static string WantsKeysFromBoth(string agent, string project, string other) => string.Format(CultureInfo.CurrentCulture, Strings.ValueWantsKeysFromBoth, agent, project, other);

    /// <summary>An agent that wants one value in its conversation.</summary>
    internal static string WantsToReadAValue(string agent) => string.Format(CultureInfo.CurrentCulture, Strings.ValueWantsToReadAValue, agent);

    /// <summary>An agent that wants values in its conversation.</summary>
    internal static string WantsToReadValues(string agent, int count) => count == 1 ? WantsToReadAValue(agent) : string.Format(CultureInfo.CurrentCulture, Strings.ValueWantsToReadValues, agent, Count(count));

    /// <summary>An agent that wants a key the person is to pick.</summary>
    internal static string WantsToUseAKey(string agent) => string.Format(CultureInfo.CurrentCulture, Strings.ValueWantsToUseAKey, agent);

    /// <summary>How much longer a request waits, as "Waits 58 minutes more".</summary>
    internal static string WaitsMore(long minutes) => string.Format(CultureInfo.CurrentCulture, Strings.WaitsValueMore, Minutes(minutes));

    /// <summary>A request allowed after its agent's call had ended.</summary>
    internal static string GoesThroughWhenItAsksAgain(string agent) => string.Format(CultureInfo.CurrentCulture, Strings.GoesThroughWhenValueAsksAgain, agent);

    /// <summary>What a request let through means for those after it.</summary>
    /// <param name="ends">When that ends, inside a sentence.</param>
    internal static string LaterOnesGoThroughToo(string ends) => string.Format(CultureInfo.CurrentCulture, Strings.LaterOnesGoThroughTooValue, ends);

    /// <summary>The same once the agent's call had ended.</summary>
    /// <param name="ends">When that ends, inside a sentence.</param>
    internal static string ItStoppedWaitingLaterOnesGoThroughToo(string ends) => string.Format(CultureInfo.CurrentCulture, Strings.ItStoppedWaitingLaterOnesGoThroughTooValue, ends);

    /// <summary>The parts of a command drawn as giving a secret away, for a screen reader; nothing where none is.</summary>
    internal static string Marked(IReadOnlyList<Word> words) => string.Join(", ", words.Where(word => word.Reveals).Select(word => word.Text)) is { Length: > 0 } parts
        ? string.Format(CultureInfo.CurrentCulture, Strings.MarkedPartValue, parts) : string.Empty;

    /// <summary>That an agent doesn't learn of a key it can't see.</summary>
    internal static string IsntToldYouHaveIt(string agent) => Capitalized(string.Format(CultureInfo.CurrentCulture, Strings.ValueIsntToldYouHaveIt, agent));

    /// <summary>The title of the sheet that connects a tool the person said isn't theirs.</summary>
    internal static string ConnectToolAgain(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.ConnectValueAgain, tool);

    /// <summary>Why nothing can be allowed for a tool that isn't connected.</summary>
    internal static string StartFirst(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.StartValueFirst, tool);

    /// <summary>That the program that runs under a tool's name isn't known to be the tool, though its maker can be checked, and what to do.</summary>
    internal static string CantTellWhoMadeTheRunning(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.CantTellWhoMadeTheRunningValue, tool);

    /// <summary>Why nothing can be allowed for one the system says nothing of.</summary>
    internal static string CantTellWhich(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.CantTellWhichProgramValue, tool);

    /// <summary>Why nothing can be allowed for one the person hasn't been asked about.</summary>
    internal static string SayFirstIfStillYours(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.SayFirstIfStillYoursValue, tool);

    /// <summary>A setting's end in its menu.</summary>
    internal static string Until(string end) => string.Format(CultureInfo.CurrentCulture, Strings.UntilValue, end);

    /// <summary>A row of settings as a screen reader says it, with whether the rows it is made of show.</summary>
    internal static string WithParts(string row, bool show) => string.Format(CultureInfo.CurrentCulture, show ? Strings.PartsShow : Strings.PartsHidden, row);

    // A project's table.

    /// <summary>One cell in words: its key, its environment and what is particular to it.</summary>
    internal static string CellIs(string key, string environment, IReadOnlyList<string> said) => string.Format(CultureInfo.CurrentCulture, Strings.CellIsValue, key, environment, string.Join(", ", said));

    internal static string KeyIn(string key, string environment) => string.Format(CultureInfo.CurrentCulture, Strings.KeyInEnvironmentValue, key, environment);

    internal static string SameAs(IReadOnlyList<string> environments) => string.Format(CultureInfo.CurrentCulture, Strings.SameAsValue, And(environments));

    internal static string SameAsShort(IReadOnlyList<string> environments) => string.Format(CultureInfo.CurrentCulture, Strings.SameAsShortValue, And(environments));

    internal static string AddKeyIn(string key, string environment) => string.Format(CultureInfo.CurrentCulture, Strings.AddKeyInValue, key, environment);

    internal static string FromLogin(string login) => string.Format(CultureInfo.CurrentCulture, Strings.FromLoginValue, login);

    internal static string ChangesToo(IReadOnlyList<string> places) => string.Format(CultureInfo.CurrentCulture, Strings.ChangesTooValue, And(places));

    internal static string NoKeyMatches(string query) => string.Format(CultureInfo.CurrentCulture, Strings.NoKeyMatchesValue, query);

    internal static string AddKeyNamed(string key) => string.Format(CultureInfo.CurrentCulture, Strings.AddKeyNamedValue, key);

    internal static string UndoKey(string key) => string.Format(CultureInfo.CurrentCulture, Strings.UndoKeyValue, key);

    internal static string AlreadyHere(string name) => string.Format(CultureInfo.CurrentCulture, Strings.AlreadyHereValue, name);

    internal static string KeyEverywhere(string key) => string.Format(CultureInfo.CurrentCulture, Strings.KeyEverywhereValue, key);

    internal static string OpenKeyInAll(string key) => string.Format(CultureInfo.CurrentCulture, Strings.OpenKeyInAllValue, key);

    internal static string SameSecret(int count) => string.Format(CultureInfo.CurrentCulture, Strings.SameSecretValue, Count(count));

    internal static string In(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.InEnvironmentValue, environment);

    internal static string CountIn(int count, string environment) => string.Format(CultureInfo.CurrentCulture, Strings.CountInEnvironmentValue, Count(count), environment);

    internal static string DeleteEnvironmentLabel(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.DeleteEnvironmentLabelValue, environment);

    internal static string EnvironmentStays(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.EnvironmentStaysValue, environment);

    internal static string RenameHint(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.RenameHintValue, environment);

    internal static string CreatedEnvironment(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.CreatedEnvironmentValue, environment);

    internal static string FileStaysOnDisk(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.FileStaysOnDiskValue, environment);

    internal static string UsedWithoutAsking(string environment, bool ends) => string.Format(CultureInfo.CurrentCulture, ends ? Strings.UsedWithoutAskingValue : Strings.UsedWithoutAskingStaysValue, environment);

    internal static string ValuesCounted(int count) => Plural(count, Strings.ValuesCountedValueOne, Strings.ValuesCountedValue);

    internal static string FilesCounted(int count) => Plural(count, Strings.FilesCountedValueOne, Strings.FilesCountedValue);

    internal static string UnsavedCounted(int count) => Plural(count, Strings.UnsavedCountedValueOne, Strings.UnsavedCountedValue);

    internal static string StillOnDisk(IReadOnlyList<string> files) => string.Format(CultureInfo.CurrentCulture, files.Count == 1 ? Strings.StillOnDiskValueOne : Strings.StillOnDiskValue, And(files));

    internal static string PutItIn(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.PutItInValue, environment);

    internal static string ValueOf(string key) => string.Format(CultureInfo.CurrentCulture, Strings.ValueOfValue, key);

    internal static string NoValuesYet(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.NoValuesYetValue, environment);

    internal static string CopyKeyFrom(string key, string environment) => string.Format(CultureInfo.CurrentCulture, Strings.CopyKeyFromValue, key, environment);

    internal static string CopyValuesTo(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.CopyValuesToValue, environment);

    internal static string MissingIn(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.MissingInValue, environment);

    internal static string ReplacesValue(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.ReplacesValueValue, environment);

    internal static string ReplacesLink(string environment, string login) => string.Format(CultureInfo.CurrentCulture, Strings.ReplacesLinkValue, environment, login);

    internal static string LinkedInBoth(string login) => string.Format(CultureInfo.CurrentCulture, Strings.LinkedInBothValue, login);

    internal static string LaterChangesStay(string source, string environment) => string.Format(CultureInfo.CurrentCulture, Strings.LaterChangesStayValue, source, environment);

    internal static string LinkedReachBoth(string logins, string source, string environment) => string.Format(CultureInfo.CurrentCulture, Strings.LinkedReachBothValue, logins, source, environment);

    internal static string UsesRealSecrets(string environment, string source) => string.Format(CultureInfo.CurrentCulture, Strings.UsesRealSecretsValue, environment, source);

    internal static string SharesSecrets(string environment, string source) => string.Format(CultureInfo.CurrentCulture, Strings.SharesSecretsValue, environment, source);

    internal static string SameSecretAsPicked(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.SameSecretAsPickedValue, environment);

    internal static string FromARealSecret(string source, string environment) => string.Format(CultureInfo.CurrentCulture, Strings.FromARealSecretValue, source, environment);

    internal static string HoldsThemOnDisk(IReadOnlyList<string> files) => string.Format(CultureInfo.CurrentCulture, files.Count == 1 ? Strings.HoldsThemOnDiskValueOne : Strings.HoldsThemOnDiskValue, And(files));

    internal static string AlreadyTheSame(int count) => Plural(count, Strings.AlreadyTheSameValueOne, Strings.AlreadyTheSameValue);

    internal static string CopyCounted(int count) => Plural(count, Strings.CopyCountedValueOne, Strings.CopyCountedValue);

    /// <summary>"Delete staging?"</summary>
    internal static string DeletePlace(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.DeletePlaceValue, environment);

    internal static string MoreEnvironments(int count) => string.Format(CultureInfo.CurrentCulture, Strings.MoreEnvironmentsValue, Count(count));

    internal static string EnvironmentInView(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.EnvironmentInViewValue, environment);

    internal static string KeepsEnvironmentIn(string environment, string files) => string.Format(CultureInfo.CurrentCulture, Strings.KeepsEnvironmentInValue, environment, files);

    internal static string CopyKeyIn(string key, string environment) => string.Format(CultureInfo.CurrentCulture, Strings.CopyKeyInValue, key, environment);

    internal static string KeyIsGoing(string key) => string.Format(CultureInfo.CurrentCulture, Strings.KeyIsGoingValue, key);

    internal static string KeepKey(string key) => string.Format(CultureInfo.CurrentCulture, Strings.KeepKeyValue, key);

    internal static string UseValueFrom(string when) => string.Format(CultureInfo.CurrentCulture, Strings.UseValueFromValue, when);

    internal static string ValueIn(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.ValueInValue, environment);

    internal static string OnItems(int count) => string.Format(CultureInfo.CurrentCulture, Strings.OnItemsValue, Count(count));

    internal static string RemoveFromEnvironment(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.RemoveFromEnvironmentValue, environment);

    internal static string KeyIsNotSecret(string key) => string.Format(CultureInfo.CurrentCulture, Strings.KeyIsNotSecretValue, key);

    internal static string AgentsHereMayGet(string key) => string.Format(CultureInfo.CurrentCulture, Strings.AgentsHereMayGetValue, key);

    internal static string KeyIsSecretAgain(string key) => string.Format(CultureInfo.CurrentCulture, Strings.KeyIsSecretAgainValue, key);

    internal static string MoreLines(int count) => Plural(count, Strings.MoreLinesValueOne, Strings.MoreLinesValue);

    internal static string PlusLines(int count) => Plural(count, Strings.PlusLinesValueOne, Strings.PlusLinesValue);

    internal static string Changes(int count) => Plural(count, Strings.ChangesValueOne, Strings.ChangesValue);

    internal static string SavedChanges(int count) => Plural(count, Strings.SavedChangesValueOne, Strings.SavedChangesValue);

    internal static string DiscardedChanges(int count) => Plural(count, Strings.DiscardedChangesValueOne, Strings.DiscardedChangesValue);

    internal static string MissingKeys(int count) => Plural(count, Strings.MissingKeysValueOne, Strings.MissingKeysValue);

    internal static string SaveChangesTo(int count, string project) => Plural(count, Strings.SaveChangesToValueOne, Strings.SaveChangesToValue, project);

    /// <summary>The other environments with the same secret, by name while there is one: "= staging", "= 3 others".</summary>
    internal static string EqualTo(IReadOnlyList<string> environments) => environments.Count == 1
        ? string.Format(CultureInfo.CurrentCulture, Strings.EqualToValue, environments[0])
        : string.Format(CultureInfo.CurrentCulture, Strings.EqualToOthersValue, Count(environments.Count));
    internal static string Replaces(IReadOnlyList<string> environments) => string.Format(CultureInfo.CurrentCulture, Strings.ReplacesValue, And(environments));

    internal static string ThatWasntDone(string why) => string.Format(CultureInfo.CurrentCulture, Strings.ThatWasntDoneValue, why);

    internal static string CantBeTaken(string why) => string.Format(CultureInfo.CurrentCulture, Strings.CantBeTakenValue, why);

    internal static string LeftOut(string key, string why) => string.Format(CultureInfo.CurrentCulture, Strings.LeftOutValue, key, why);

    internal static string OverridesEnv(string file, string keys) => string.Format(CultureInfo.CurrentCulture, Strings.OverridesEnvValue, file, keys);

    internal static string UsesOtherKeys(string keys) => string.Format(CultureInfo.CurrentCulture, Strings.UsesOtherKeysValue, keys);

    internal static string PrivateKeyInIt(string keys) => string.Format(CultureInfo.CurrentCulture, Strings.PrivateKeyInItValue, keys);

    internal static string KeysLeftOutOfEnvIn(string folder) => string.Format(CultureInfo.CurrentCulture, Strings.KeysLeftOutOfEnvInValue, folder);

    internal static string FolderUses(string programs) => string.Format(CultureInfo.CurrentCulture, Strings.FolderUsesValue, programs);

    internal static string FolderIsCopiedBy(string service) => string.Format(CultureInfo.CurrentCulture, Strings.FolderIsCopiedByValue, service);

    internal static string GoOnWithEnvIn(string folder) => string.Format(CultureInfo.CurrentCulture, Strings.GoOnWithEnvInValue, folder);

    internal static string NoRecordOfIt(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.NoRecordOfItValue, environment);

    internal static string OtherFolderHere(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.OtherFolderHereValue, environment);

    internal static string WhichEnvironmentIn(string folder) => string.Format(CultureInfo.CurrentCulture, Strings.WhichEnvironmentInValue, folder);

    internal static string OtherEnvironmentChosen(string chosen, string held) => string.Format(CultureInfo.CurrentCulture, Strings.OtherEnvironmentChosenValue, chosen, held);

    internal static string Use(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.UseValue, environment);

    internal static string GitSavesEnvIn(string folder) => string.Format(CultureInfo.CurrentCulture, Strings.GitSavesEnvInValue, folder);

    internal static string GitDidntSayIn(string folder) => string.Format(CultureInfo.CurrentCulture, Strings.GitDidntSayInValue, folder);

    internal static string TakingChangesToo(string others) => string.Format(CultureInfo.CurrentCulture, Strings.TakingChangesTooValue, others);

    internal static string CantReadEnv(string why) => string.Format(CultureInfo.CurrentCulture, Strings.CantReadEnvValue, why);

    internal static string EnvWasntUpdatedIn(string folder, string why) => string.Format(CultureInfo.CurrentCulture, Strings.EnvWasntUpdatedInValue, folder, why);

    internal static string NoEnvGetsIt(string why) => string.Format(CultureInfo.CurrentCulture, Strings.NoEnvGetsItValue, why);

    internal static string SecretsStayInFile(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.SecretsStayInFileValue, environment);

    internal static string SecretsOnThisDisk(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.SecretsOnThisDiskValue, environment);

    internal static string NotInIt(string keys) => string.Format(CultureInfo.CurrentCulture, Strings.NotInItValue, keys);

    internal static string EnvHolds(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.EnvHoldsValue, environment);

    internal static string EnvNowHolds(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.EnvNowHoldsValue, environment);

    internal static string More(int count) => string.Format(CultureInfo.CurrentCulture, Strings.MoreValue, Count(count));

    internal static string KeepEnvIn(string folder) => string.Format(CultureInfo.CurrentCulture, Strings.KeepEnvInValue, folder);

    internal static string StopUpdatingEnvIn(string folder) => string.Format(CultureInfo.CurrentCulture, Strings.StopUpdatingEnvInValue, folder);

    internal static string UnlinkNamed(string folder) => string.Format(CultureInfo.CurrentCulture, Strings.UnlinkNamedValue, folder);

    internal static string IfYouLeaveTheEnv(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.IfYouLeaveTheEnvValue, environment);

    internal static string ThenEnvChangesTo(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.ThenEnvChangesToValue, environment);

    internal static string TakenInto(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.TakenIntoValue, environment);

    internal static string EnvironmentIn(string path, string environment) => string.Format(CultureInfo.CurrentCulture, Strings.EnvironmentInValue, path, environment);

    internal static string AgentsCanReadFile(string folder, string environment) => string.Format(CultureInfo.CurrentCulture, Strings.AgentsCanReadFileValue, folder, environment);

    internal static string NoEnvIn(string folder) => string.Format(CultureInfo.CurrentCulture, Strings.NoEnvInValue, folder);

    internal static string NotAnEnvFile(string file) => string.Format(CultureInfo.CurrentCulture, Strings.NotAnEnvFileValue, file);

    internal static string CouldntReadFile(string file) => string.Format(CultureInfo.CurrentCulture, Strings.CouldntReadFileValue, file);

    internal static string ImportKeys(int count) => Plural(count, Strings.ImportKeysValueOne, Strings.ImportKeysValue);

    internal static string ImportedKeys(int count) => Plural(count, Strings.ImportedKeysValueOne, Strings.ImportedKeysValue);

    /// <summary>"Line 7 couldn't be read", or the lines, those that follow one another as "7–12".</summary>
    internal static string LinesLeftOut(IReadOnlyList<(int First, int Last)> lines)
    {
        List<(int First, int Last)> runs = [];

        foreach (var (first, last) in lines.Order())
        {
            if (runs is [.., var before] && first <= before.Last + 1)
            {
                runs[^1] = (before.First, Math.Max(before.Last, last));
            }
            else
            {
                runs.Add((first, last));
            }
        }

        var isOne = runs is [var only] && only.First == only.Last;
        return string.Format(CultureInfo.CurrentCulture, isOne ? Strings.LinesLeftOutValueOne : Strings.LinesLeftOutValue,
            FirstNames([.. runs.Select(run => run.First == run.Last ? Count(run.First) : $"{Count(run.First)}–{Count(run.Last)}")]));
    }

    /// <summary>"Line 4 is left out: API_KEY holds …."</summary>
    internal static string LineRefused(string line, string why) => string.Format(CultureInfo.CurrentCulture, Strings.LineRefusedValue, line, why);

    /// <summary>What agents may then do with items that leave an environment.</summary>
    internal static string AgentsMayDoMoreWith(IReadOnlyList<string> items) => string.Format(CultureInfo.CurrentCulture, Strings.AgentsMayDoMoreWithValue, FirstNames(items));

    /// <summary>What "Discard …?" names for a project whose save hasn't ended.</summary>
    internal static string YourChangesTo(string project) => string.Format(CultureInfo.CurrentCulture, Strings.YourChangesToValue, project);

    /// <summary>Why some changes wait after a save, naming where: "PORT in staging".</summary>
    internal static string ChangedSinceEdited(IReadOnlyList<string> where) => string.Format(CultureInfo.CurrentCulture, Strings.ChangedSinceEditedValue, FirstNames(where));

    /// <summary>Why an Undo did nothing: something its save changed was changed since.</summary>
    internal static string CantBeUndone(string changed) => string.Format(CultureInfo.CurrentCulture, Strings.CantBeUndoneValue, changed);

    internal static string CountMissing(int count) => string.Format(CultureInfo.CurrentCulture, Strings.CountMissingValue, Count(count));

    internal static string From(string place) => string.Format(CultureInfo.CurrentCulture, Strings.ShareFromValue, place);
    internal static string RenameEnvironment(string environment) => string.Format(CultureInfo.CurrentCulture, Strings.RenameEnvironmentValue, environment);

    internal static string HoldsNoEnvText(string item) => string.Format(CultureInfo.CurrentCulture, Strings.HoldsNoEnvTextValue, item);
    internal static string Plus(int count) => string.Format(CultureInfo.CurrentCulture, Strings.PlusValue, Count(count));

    internal static string AnotherCopyChanged(IReadOnlyList<string> keys) => Plural(keys.Count, Strings.AnotherCopyChangedValueOne, Strings.AnotherCopyChangedValue, And(keys));

    internal static string EnvUpdatedIn(IReadOnlyList<string> folders) => string.Format(CultureInfo.CurrentCulture, Strings.EnvUpdatedInValue, And(folders));

    internal static string AddressSpoken(string address) => string.Format(CultureInfo.CurrentCulture, Strings.AddressSpoken, address);

    internal static string AddressThroughSsh(string server) => string.Format(CultureInfo.CurrentCulture, Strings.AddressThroughSsh, server);

    internal static string AnotherUserOn(string host) => string.Format(CultureInfo.CurrentCulture, Strings.AnotherUserOn, host);

    internal static string ConnectionStringStaysUsedBy(string users) => string.Format(CultureInfo.CurrentCulture, Strings.ConnectionStringStaysUsedBy, users);

    internal static string EmptyMeansValue(string port) => string.Format(CultureInfo.CurrentCulture, Strings.EmptyMeansValue, port);

    internal static string FilledValue(string what) => string.Format(CultureInfo.CurrentCulture, Strings.FilledValue, what);

    internal static string FilledValueNoSignIn(string what, string missing) => string.Format(CultureInfo.CurrentCulture, Strings.FilledValueNoSignIn, what, missing);

    internal static string FilledValueNoSignInBoth(string what) => string.Format(CultureInfo.CurrentCulture, Strings.FilledValueNoSignInBoth, what);

    internal static string FilledValueOptions(string what, int count) => string.Format(CultureInfo.CurrentCulture, count == 1 ? Strings.FilledValueOption : Strings.FilledValueOptions, what, count);

    internal static string OtherOptionsCount(int count) => Plural(count, Strings.OtherOptionsOne, Strings.OtherOptionsCount);

    internal static string PutValueInDatabase(string database) => string.Format(CultureInfo.CurrentCulture, Strings.PutValueInDatabase, database);

    internal static string PutValueInPort(string port) => string.Format(CultureInfo.CurrentCulture, Strings.PutValueInPort, port);

    internal static string PutValueInPortAndDatabase(string port, string database) => string.Format(CultureInfo.CurrentCulture, Strings.PutValueInPortAndDatabase, port, database);

    internal static string ServersCount(int count, string first) => string.Format(CultureInfo.CurrentCulture, Strings.ServersCount, count, first);

    internal static string SslHasItsOwnRow(string options) => string.Format(CultureInfo.CurrentCulture, Strings.SslHasItsOwnRow, options);

    internal static string SslKept(string mode) => string.Format(CultureInfo.CurrentCulture, Strings.SslKept, mode);

    internal static string SslNotCarried(string engine, string mode, string chosen) => string.Format(CultureInfo.CurrentCulture, Strings.SslNotCarried, engine, mode, chosen);

    internal static string SslOptionNotTaken(string engine, string options, string chosen) => string.Format(CultureInfo.CurrentCulture, Strings.SslOptionNotTaken, engine, options, chosen);

    internal static string ThroughServer(string server) => string.Format(CultureInfo.CurrentCulture, Strings.ThroughServer, server);

    internal static string ValueAndValue(string first, string last) => string.Format(CultureInfo.CurrentCulture, Strings.ValueAndValue, first, last);

    internal static string WasEngineCheckBoth(string engine) => string.Format(CultureInfo.CurrentCulture, Strings.WasEngineCheckBoth, engine);

    internal static string ConnectionComesFrom(string title) => string.Format(CultureInfo.CurrentCulture, Strings.ConnectionComesFrom, title);

    internal static string ConnectionComesFromKept(string title) => string.Format(CultureInfo.CurrentCulture, Strings.ConnectionComesFromKept, title);

    internal static string ConnectionComesFromWithout(string title) => string.Format(CultureInfo.CurrentCulture, Strings.ConnectionComesFromWithout, title);

    internal static string ThePasswordInItIsCleared(int seconds) => string.Format(CultureInfo.CurrentCulture, Strings.ThePasswordInItIsCleared, Seconds(seconds));

    internal static string AddressMayHoldPassword(int seconds) => string.Format(CultureInfo.CurrentCulture, Strings.AddressMayHoldPassword, Seconds(seconds));

    internal static string SavingTakesRows(string rows) => string.Format(CultureInfo.CurrentCulture, Strings.SavingTakesRows, rows);

    internal static string SavingTakesRowsForGood(string rows) => string.Format(CultureInfo.CurrentCulture, Strings.SavingTakesRowsForGood, rows);
}
