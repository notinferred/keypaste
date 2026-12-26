using System.Globalization;
using Keypaste.Core;
using Keypaste.Core.Activity;
using Keypaste.Core.Install;
using Keypaste.Desktop.Globalization;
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

    /// <summary>The Connect sheet's primary action with several tools ticked: <c>Connect 2 tools</c>.</summary>
    internal static string ConnectTools(int count) => string.Format(CultureInfo.CurrentCulture, Strings.ConnectToolsValue, count);

    /// <summary>The accessible name of what opens or closes one tool's lines among several: <c>Show lines for Cursor</c>.</summary>
    internal static string LinesFor(string tool, bool shown) => string.Format(CultureInfo.CurrentCulture, shown ? Strings.HideLinesForValue : Strings.ShowLinesForValue, tool);

    /// <summary>What heads the entry to paste by hand: <c>Add these lines to Cursor’s settings</c>.</summary>
    internal static string AddTheseLinesTo(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.AddTheseLinesToValue, tool);

    /// <summary>A saved rule's row before its project's name, for a rule that names a type: <c>Secrets in</c>.</summary>
    internal static string TypeIn(string type) => string.Format(CultureInfo.CurrentCulture, Strings.TypeInValue, type);

    /// <summary>How many saved rules the agent also has, before the strip's Review: <c>+ 2 saved rules ·</c>.</summary>
    internal static string SavedRules(int count) => count == 1 ? Strings.OneSavedRule : string.Format(CultureInfo.CurrentCulture, Strings.SavedRulesValue, count);

    /// <summary>The disconnect form's title: <c>Disconnect Cursor?</c>.</summary>
    internal static string DisconnectAsked(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.DisconnectAskedValue, tool);

    /// <summary>The disconnect form's action, named for it: <c>Disconnect Cursor</c>.</summary>
    internal static string Disconnect(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.DisconnectValue, tool);

    /// <summary>The disconnect form's boxed statement of exactly what Disconnect removes.</summary>
    internal static string DisconnectStatement(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.DisconnectStatementValue, tool);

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

    internal static string LastAsked(string when) => string.Format(CultureInfo.CurrentCulture, Strings.LastAskedValue, when);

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

    /// <summary>A value an agent asks for, by its field and the item it is in: <c>VERCEL_TOKEN from .env.release</c>.</summary>
    internal static string FieldFrom(string field, string item) => string.Format(CultureInfo.CurrentCulture, Strings.ValueFromValue, field, item);

    /// <summary>Who wants what, as Agents' waiting row says it.</summary>
    internal static string Wants(string who, string what) => string.Format(CultureInfo.CurrentCulture, Strings.WantsValue, who, what);

    /// <summary>A waiting request as the unlock card's row says it to a screen reader: who asked and what for.</summary>
    internal static string Waits(string wording, string who, string what) => string.Format(CultureInfo.CurrentCulture, wording, who, what);

    /// <summary>A request waiting to unlock in one sentence: who asked for a thing, such as a value, or to do what it said.</summary>
    internal static string Asked(bool forAThing, string who, string what) => string.Format(CultureInfo.CurrentCulture, forAThing ? Strings.AskedForValue : Strings.AskedToValue, who, what);

    /// <summary>Seconds left, as <c>42 s</c>.</summary>
    internal static string SecondsShort(int seconds) => string.Format(CultureInfo.CurrentCulture, Strings.SecondsShortValue, seconds);

    /// <summary>Where a tool's configuration file is, under the entry to paste into it.</summary>
    internal static string GoesIn(string path) => string.Format(CultureInfo.CurrentCulture, Strings.GoesInValue, path);

    /// <summary>The line under a connected tool's name, naming the file keypaste's entry is in.</summary>
    internal static string ConnectedThrough(string path) => string.Format(CultureInfo.CurrentCulture, Strings.ConnectedThroughValue, path);

    /// <summary>The Connect sheet's line over the tools it found, naming the computer as the sidebar does.</summary>
    public static string FoundTheseHere => OperatingSystem.IsMacOS() ? Strings.KeypasteFoundTheseOnThisMac : Strings.KeypasteFoundTheseOnThisPc;

    /// <summary>Where AI tools were found, as the sidebar names this computer: this Mac, or this PC.</summary>
    public static string FoundHere => OperatingSystem.IsMacOS() ? Strings.FoundOnThisMac : Strings.FoundOnThisPc;

    /// <summary>An agent's When it asks row, naming the agent.</summary>
    internal static string WhenAsks(string agent) => string.Format(CultureInfo.CurrentCulture, Strings.WhenValueAsks, agent);

    /// <summary>The title of the sheet that changes which vaults a tool reaches, naming the tool.</summary>
    internal static string VaultsCanReach(string tool) => string.Format(CultureInfo.CurrentCulture, Strings.VaultsValueCanReach, tool);

    /// <summary>A project's own group as Group by Folder titles its section, apart from a folder of the same name.</summary>
    internal static string ProjectSection(string project) => string.Format(CultureInfo.CurrentCulture, Strings.ProjectSection, project);

    /// <summary>A sentence of the app's updates naming a version, such as Update to 1.0.1.</summary>
    internal static string Version(string label, string version) => string.Format(CultureInfo.CurrentCulture, label, version);

    /// <summary>Who updates a package manager's copy: "Homebrew installed this copy, so Homebrew updates it."</summary>
    internal static string InstalledThisCopy(string packageManager) => string.Format(CultureInfo.CurrentCulture, Strings.ValueInstalledThisCopy, packageManager);

    /// <summary>A menu entry marked as the default Agents › Every agent sets.</summary>
    internal static string Default(string entry) => string.Format(CultureInfo.CurrentCulture, Strings.ValueDefault, entry);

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

    internal static string PasswordQuality(string strength) => string.Format(CultureInfo.CurrentCulture, Strings.PasswordQuality, strength);

    /// <summary>The strength meter's bits beside it.</summary>
    internal static string Bits(uint bits) => Plural(bits, Strings.BitsCountOne, Strings.BitsCount);

    /// <summary>The strength meter's bits, said of the value rather than of the settings.</summary>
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

    internal static string RotatePassword(string item, string? host) => host is null
        ? string.Format(CultureInfo.CurrentCulture, Strings.RotateValuePassword, item)
        : string.Format(CultureInfo.CurrentCulture, Strings.RotateValuePasswordOnValue, item, host);

    internal static string CopyInto(string vault) => string.Format(CultureInfo.CurrentCulture, Strings.CopyIntoValue, vault);

    internal static string ChangedElsewhere(string vault) => string.Format(CultureInfo.CurrentCulture, Strings.ValueChangedElsewhere, vault);

    internal static string Expired(DateTimeOffset at) => string.Format(CultureInfo.CurrentCulture, Strings.ExpiredValue, PersonTime.Date(at.ToLocalTime()));

    internal static string Expires(DateTimeOffset at) => string.Format(CultureInfo.CurrentCulture, Strings.ExpiresValue, PersonTime.Date(at.ToLocalTime()));

    internal static string Marked(DateTimeOffset at) => string.Format(CultureInfo.CurrentCulture, Strings.MarkedValue, PersonTime.Date(at.ToLocalTime()));

    /// <summary>What moving keys into a stage does: the item joins it with these variables.</summary>
    internal static string JoinsStage(string item, string stage, string variables) => string.Format(CultureInfo.CurrentCulture, Strings.ValueJoinsValueWithValue, item, stage, variables);

    internal static string MovedIntoStage(string keys, string item, string stage) => string.Format(CultureInfo.CurrentCulture, Strings.MovedValueIntoValue, keys, item, stage);

    /// <summary>A project tag whose stage is cased wrong: "Resend's tag env:acme-api:Prod isn't a stage name, so no stage reads it".</summary>
    internal static string TagIsNotAStage(string item, string tag) => string.Format(CultureInfo.CurrentCulture, Strings.ValuesTagValueIsntAStageName, item, tag);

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

    /// <summary>A paste's save button, counting what it adds and replaces: "Add 2, replace 1", "Add 1" or "Replace 3"; "Save" when it would write nothing.</summary>
    internal static string SaveCounts(int added, int replaced) =>
        (added, replaced) switch
        {
            ( > 0, > 0) => string.Format(CultureInfo.CurrentCulture, Strings.AddValueReplaceValue, added, replaced),
            ( > 0, _) => string.Format(CultureInfo.CurrentCulture, Strings.AddValue, added),
            (_, > 0) => string.Format(CultureInfo.CurrentCulture, Strings.ReplaceCountValue, replaced),
            _ => Strings.Save,
        };

    /// <summary>A paste's review: "Paste into dev".</summary>
    internal static string PasteInto(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.PasteIntoValue, stage);

    /// <summary>The review of an item's .env text: "Import into dev".</summary>
    internal static string ImportInto(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.ImportIntoValue, stage);

    /// <summary>The review of a typed variable whose name the stage holds: "Replace in dev".</summary>
    internal static string ReplaceIn(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.ReplaceInValue, stage);

    /// <summary>Under a review's heading: the project its stage is in, and that nothing is saved yet.</summary>
    internal static string IntoProjectUntilAdded(string project) => string.Format(CultureInfo.CurrentCulture, Strings.IntoValueUntilAdded, project);

    /// <summary>The same for one variable whose value is replaced.</summary>
    internal static string IntoProjectUntilReplaced(string project) => string.Format(CultureInfo.CurrentCulture, Strings.IntoValueUntilReplaced, project);

    /// <summary>"replaces the current value, also changes prod": a line's status and the other stages it changes.</summary>
    internal static string StatusAnd(string change, string also) => string.Format(CultureInfo.CurrentCulture, Strings.ValueAndAlso, change, also);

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

    /// <summary>What adding one variable did, for its toast: "Saved API_KEY in dev."</summary>
    internal static string SavedVariable(string key, string stage) => string.Format(CultureInfo.CurrentCulture, Strings.SavedVariableInValue, key, stage);

    /// <summary>"Missing in prod", under a variable some stages lack.</summary>
    internal static string MissingIn(IReadOnlyList<string> stages) => string.Format(CultureInfo.CurrentCulture, Strings.MissingInValue, Sentence(stages));

    /// <summary>The line under a protected stage's name: "keypaste-services · protected".</summary>
    internal static string ProtectedStageOf(string project) => string.Format(CultureInfo.CurrentCulture, Strings.ValueProtected, project);

    /// <summary>The variables' label while a stage holds none of them: "Nothing set in qa yet."</summary>
    internal static string NothingSetIn(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.NothingSetInValueYet, stage);

    /// <summary>The stage's menu's way to tag an item into it: "Add an item to dev…".</summary>
    internal static string AddAnItemTo(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.AddAnItemToValue, stage);

    /// <summary>Beside Not set, the stages that hold the variable: "set in prod", "set in staging and prod".</summary>
    internal static string SetIn(IReadOnlyList<string> stages) => string.Format(CultureInfo.CurrentCulture, Strings.SetInValue, Sentence(stages));

    /// <summary>"dev, staging and prod", for two names or more.</summary>
    internal static string And(IReadOnlyList<string> names) =>
        string.Format(CultureInfo.CurrentCulture, Strings.ValueAndValue, string.Join(", ", names.Take(names.Count - 1)), names[^1]);

    /// <summary>A file review's heading: "Import .env.staging".</summary>
    internal static string ImportFile(string file) => string.Format(CultureInfo.CurrentCulture, Strings.ImportFileValue, file);

    /// <summary>The line under it: "From ~/code/acme-api into acme-api."</summary>
    internal static string FromFolderIntoProject(string folder, string project) => string.Format(CultureInfo.CurrentCulture, Strings.FromFolderIntoProjectValue, folder, project);

    internal static string ReviewStageRule => string.Format(CultureInfo.CurrentCulture, Strings.ReviewStageRuleValue, EnvProfileNames.MaximumLength);

    internal static string ImportedIntoStage(string file, string stage) => string.Format(CultureInfo.CurrentCulture, Strings.ImportedIntoStageValue, file, stage);

    internal static string ImportStopped(string file, string stage, string problem, bool imported) =>
        string.Format(CultureInfo.CurrentCulture, imported ? Strings.ConversionStoppedValue : Strings.ImportFailedValue, file, stage, problem);

    internal static string MoveIgnoresFile(string file) => string.Format(CultureInfo.CurrentCulture, Strings.MoveIgnoresFileValue, file);

    /// <summary>What converting loses for good: "Conversion doesn’t keep 3 comment lines or the text after ' #' in 1 value."; empty when nothing.</summary>
    internal static string ConversionLoses(int commentLines, int cutValues)
    {
        var comments = commentLines == 0 ? null : Plural(commentLines, Strings.CommentLinesOne, Strings.CommentLines);
        var cut = cutValues == 0 ? null : Plural(cutValues, Strings.TextCutFromValuesOne, Strings.TextCutFromValues);

        return (comments, cut) switch
        {
            (null, null) => string.Empty,
            ({ }, { }) => string.Format(CultureInfo.CurrentCulture, Strings.ConversionDoesntKeepValue, string.Format(CultureInfo.CurrentCulture, Strings.ValueOrValue, comments, cut)),
            _ => string.Format(CultureInfo.CurrentCulture, Strings.ConversionDoesntKeepValue, comments ?? cut),
        };
    }

    internal static string DeleteSourceWarning(string file, string? repository)
    {
        var warning = string.Format(CultureInfo.CurrentCulture, Strings.DeleteSourceWarningValue, file);
        return repository is null ? warning : warning + " " + string.Format(CultureInfo.CurrentCulture, Strings.GitHistoryWarningValue, file, repository);
    }

    internal static string GitTracksFile(string file) => string.Format(CultureInfo.CurrentCulture, Strings.GitTracksFileValue, file);

    internal static string GitUncheckedFile(string file) => string.Format(CultureInfo.CurrentCulture, Strings.GitUncheckedFileValue, file);

    /// <summary>"Imported prod.env. The file is as it was."</summary>
    internal static string ImportedKeepingFile(string file) => string.Format(CultureInfo.CurrentCulture, Strings.ImportedKeepingFileValue, file);

    /// <summary>"Imported .env and converted it to references in .env.keypaste."</summary>
    internal static string Converted(string file) => string.Format(CultureInfo.CurrentCulture, Strings.ConvertedValue, file);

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

    /// <summary>A project's stages and variables, as Delete project… counts them: "2 stages, 6 variables".</summary>
    internal static string StagesAndVariables(int stages, int variables) => string.Format(CultureInfo.CurrentCulture, Strings.StagesAndVariablesValue, Stages(stages), Variables(variables));

    /// <summary>"1 stage", "3 stages".</summary>
    internal static string Stages(int count) => Plural(count, Strings.OneStage, Strings.StagesValue);

    /// <summary>"Deleted acme-api."</summary>
    internal static string DeletedEnvironment(string name) => string.Format(CultureInfo.CurrentCulture, Strings.DeletedProjectValue, name);

    /// <summary>"More actions for RESEND_API_KEY", a variable's ⋯ menu to a screen reader.</summary>
    internal static string MoreActionsFor(string name) => string.Format(CultureInfo.CurrentCulture, Strings.MoreActionsForValue, name);

    /// <summary>"Open Resend".</summary>
    internal static string OpenNamed(string item) => string.Format(CultureInfo.CurrentCulture, Strings.OpenValue, item);

    /// <summary>"2 items hold it with different values", where no run can use the variable until one is picked.</summary>
    internal static string HeldWithDifferentValues(int items) => string.Format(CultureInfo.CurrentCulture, Strings.HeldWithDifferentValues, Items(items));

    /// <summary>"Resend no longer gives RESEND_API_KEY in this stage, so nothing was shown or copied. Check the list, then try again."</summary>
    /// <param name="item">The item's title.</param>
    /// <param name="variable">The variable's name.</param>
    /// <param name="typing">Whether something half typed keeps the list from being read again, so it can't be checked yet.</param>
    internal static string NoLongerGives(string item, string variable, bool typing) => string.Format(CultureInfo.CurrentCulture, typing ? Strings.NoLongerGivesValueWhileTyping : Strings.NoLongerGivesValue, item, variable);

    /// <summary>"API_KEY expired 2020-01-02 03:04:05Z (work/Stripe). keypaste run refuses it.", each further reason a sentence of its own.</summary>
    /// <param name="problems">One variable's problems, whose reasons each complete a sentence that starts with its name and name the item.</param>
    internal static string RunRefuses(IReadOnlyList<EnvProblem> problems) => string.Format(
        CultureInfo.CurrentCulture,
        Strings.RunRefuses,
        problems.Skip(1).Aggregate($"{problems[0].Key} {problems[0].Reason}", (said, next) => string.Format(CultureInfo.CurrentCulture, Strings.ReasonThenReason, said, next.Reason)));

    /// <summary>"1 value is missing.", "3 values can't be used."</summary>
    internal static string ValuesRefused(int count, bool allMissing) => allMissing
        ? Plural(count, Strings.ValueMissingOne, Strings.ValuesMissing)
        : Plural(count, Strings.ValueUnusableOne, Strings.ValuesUnusable);

    /// <summary>Why a variable's link gives no value: "Missing: Sentry › DSN was deleted" while Trash holds the item, otherwise what the link lacks.</summary>
    internal static LinkReason LinkRefused(FollowedReference followed, string? deleted) => followed switch
    {
        { Problem: ReferenceProblem.ItemGone, Missing: { } missing } when deleted is not null => Around(Strings.MissingWasDeleted, LinkedField(deleted, missing.Field)),
        { Problem: ReferenceProblem.ItemGone, Missing: { Name: { } name } missing } => Around(Strings.MissingNotInThisVault, LinkedField(name.Title, missing.Field)),
        { Problem: ReferenceProblem.ItemGone } => Whole(Strings.MissingItsItem),
        { Problem: ReferenceProblem.FieldGone, Missing: { } missing, Lacking: { } item } => Around(Strings.MissingField, EntryNameSanitizer.Sanitize(item.Title).Text, FieldLabel(missing.Field)),
        { Problem: ReferenceProblem.SeveralItems } => Whole(Strings.LinkNamesSeveral),
        { Problem: ReferenceProblem.Loop } => Whole(Strings.LinkLoops),
        { Problem: ReferenceProblem.TooLong } => Whole(string.Format(CultureInfo.CurrentCulture, Strings.LinkTooLong, FieldReferences.MaximumDepth)),
        _ => Whole(Strings.LinkNotFollowed),
    };

    private static LinkReason Whole(string sentence) => new(string.Empty, sentence, string.Empty);

    // Every language's sentence holds the name as {0}, wherever that falls in it.
    private static LinkReason Around(string sentence, string name, string field = "")
    {
        const string place = "{0}";
        var at = sentence.IndexOf(place, StringComparison.Ordinal);

        return new LinkReason(Filled(sentence[..at]), name, Filled(sentence[(at + place.Length)..]));

        string Filled(string part) => string.Format(CultureInfo.CurrentCulture, part, string.Empty, field);
    }

    /// <summary>"Links API_KEY on services/Stripe, which billing/dev and billing/prod read.", over the fields a link may lead to.</summary>
    /// <param name="variable">The variable's name.</param>
    /// <param name="item">The item whose field is linked.</param>
    /// <param name="stages">", which billing/dev and billing/prod read".</param>
    internal static string LinksFieldReadBy(string variable, string item, string stages) => string.Format(CultureInfo.CurrentCulture, Strings.LinksFieldReadBy, variable, item, stages);

    /// <summary>"Resend › Test key", the item and field a link leads to.</summary>
    internal static string LinkedField(string title, string field) => $"{EntryNameSanitizer.Sanitize(title).Text} › {FieldLabel(field)}";

    /// <summary>A field a reference names, as its item's row labels it.</summary>
    private static string FieldLabel(string field) => field switch
    {
        "title" => Strings.Title,
        "username" => Strings.Username,
        "password" => Strings.Password,
        "url" => Strings.URL,
        "notes" => Strings.Notes,
        _ => EntryNameSanitizer.Sanitize(field).Text,
    };

    /// <summary>"Link SENTRY_DSN to a field", what a screen reader calls a row's Link.</summary>
    internal static string LinkVariable(string name) => string.Format(CultureInfo.CurrentCulture, Strings.LinkValueToAField, name);

    /// <summary>"Restore Sentry".</summary>
    internal static string RestoreNamed(string title) => string.Format(CultureInfo.CurrentCulture, Strings.RestoreValue, title);

    /// <summary>Why a pick linked nothing: the variable's field no longer holds the link its row drew.</summary>
    internal static string ChangedSinceSoNotLinked(string name) => string.Format(CultureInfo.CurrentCulture, Strings.ChangedSinceSoNotLinked, name);

    /// <summary>"Took Resend out of dev. The item and its fields stay."</summary>
    internal static string TookOut(string item, string stage) => string.Format(CultureInfo.CurrentCulture, Strings.TookOutValue, item, stage);

    /// <summary>The same once no protected stage holds the item: whether an agent still has to ask is then its rules' to say, an answer kept with Always allow included.</summary>
    internal static string TookOutOfProtection(string item, string stage) => string.Format(CultureInfo.CurrentCulture, Strings.TookOutOfProtectionValue, item, stage);

    /// <summary>"Tag an item from your vault into dev", over the search that adds one.</summary>
    internal static string TagAnItemInto(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.TagAnItemIntoValue, stage);

    /// <summary>"in staging, prod", the stages that hold an item already; empty for none.</summary>
    internal static string InStages(IReadOnlyList<string> stages) => stages.Count == 0 ? string.Empty : string.Format(CultureInfo.CurrentCulture, Strings.InStagesValue, string.Join(", ", stages));

    /// <summary>"Added Resend to dev: RESEND_API_KEY.", or that it has no variables.</summary>
    internal static string AddedItem(string item, string stage, IReadOnlyList<string> variables) => variables.Count == 0
        ? string.Format(CultureInfo.CurrentCulture, Strings.AddedItemWithoutVariables, item, stage)
        : string.Format(CultureInfo.CurrentCulture, Strings.AddedItemWithVariables, item, stage, FirstNames(variables));

    /// <summary>"Rename prod to release?"</summary>
    internal static string RenameStageQuestion(string stage, string renamed) => string.Format(CultureInfo.CurrentCulture, Strings.RenameStageQuestion, stage, renamed);

    /// <summary>"release isn't protected: agents stop being asked."</summary>
    internal static string StageIsntProtected(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.StageIsntProtected, stage);

    /// <summary>"Postgres and Resend get the new tag."</summary>
    internal static string GetTheNewTag(IReadOnlyList<string> items) =>
        string.Format(CultureInfo.CurrentCulture, items.Count == 1 ? Strings.GetsTheNewTag : Strings.GetTheNewTag, FirstNames(items));

    /// <summary>"Rename to release".</summary>
    internal static string RenameToName(string name) => string.Format(CultureInfo.CurrentCulture, Strings.RenameToName, name);

    /// <summary>"Postgres and Resend", or three names and how many more, so what is said of many stays one sentence.</summary>
    internal static string FirstNames(IReadOnlyList<string> names) => names.Count <= 4
        ? Listed(names)
        : $"{string.Join(", ", names.Take(3))} {AndMore(names.Count - 3)}";

    /// <summary>What Undo of a tag change says when the item is no longer as it was.</summary>
    internal static string CouldNotUndoTags(string item) => string.Format(CultureInfo.CurrentCulture, Strings.CouldNotUndoTagsValue, item);

    /// <summary>"Remove the prod stage?"</summary>
    internal static string RemoveStage(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.RemoveStageValue, stage);

    /// <summary>What removing a stage no value was typed in does.</summary>
    internal static string RemovesStage(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.RemovesStageValue, stage);

    /// <summary>What removing a stage does to the values typed in it.</summary>
    internal static string RemovesStageToTrash(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.RemovesStageToTrashValue, stage);

    /// <summary>The same in a vault that keeps no Trash.</summary>
    internal static string RemovesStageErasing(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.RemovesStageErasingValue, stage);

    /// <summary>A value typed in the stage: "typed in prod · to Trash".</summary>
    internal static string TypedInToTrash(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.TypedInToTrashValue, stage);

    /// <summary>The same in a vault that keeps no Trash: "typed in prod · erased".</summary>
    internal static string TypedInErased(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.TypedInErasedValue, stage);

    /// <summary>"Remove prod", the button.</summary>
    internal static string RemoveNamed(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.RemoveValue, stage);

    /// <summary>"Removed prod."</summary>
    internal static string RemovedStage(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.RemovedStageValue, stage);

    /// <summary>What a list's last line counts: <c>and 2 more</c>.</summary>
    internal static string AndMore(int count) => string.Format(CultureInfo.CurrentCulture, Strings.AndValueMore, Count(count));

    /// <summary>"1 linked value", "4 linked values".</summary>
    internal static string LinkedValues(int count) => Plural(count, Strings.LinkedValuesOne, Strings.LinkedValues);

    /// <summary>"Renamed acme-api to billing."</summary>
    internal static string RenamedEnvironment(string from, string to) => string.Format(CultureInfo.CurrentCulture, Strings.RenamedProjectValue, from, to);

    /// <summary>"Line 3", for a line of a paste that names no variable.</summary>
    internal static string Line(int line) => string.Format(CultureInfo.CurrentCulture, Strings.LineValue, line);

    /// <summary>"→ field on acme-api · dev", beside a name in an import's review: the item and stage its value is written to.</summary>
    internal static string FieldOn(string item, string stage) => string.Format(CultureInfo.CurrentCulture, Strings.FieldOnValueStageValue, item, stage);

    /// <summary>"DATABASE_URL, field on acme-api, stage dev": what a screen reader hears for <see cref="FieldOn"/>'s row.</summary>
    internal static string SpokenFieldOn(string key, string item, string stage) => string.Format(CultureInfo.CurrentCulture, Strings.ValueFieldOnValueStageValue, key, item, stage);

    /// <summary>"also changes dev and staging", under a pasted name whose item other stages read.</summary>
    internal static string AlsoChanges(IReadOnlyList<string> stages) =>
        string.Format(CultureInfo.CurrentCulture, Strings.AlsoChangesValue, stages.Count switch
        {
            1 => stages[0],
            _ => string.Format(CultureInfo.CurrentCulture, Strings.ValueAndValue, string.Join(", ", stages.Take(stages.Count - 1)), stages[^1]),
        });

    /// <summary>The notice over a project whose folder holds a plain .env with names its stage lacks.</summary>
    internal static string FoundDotEnv(int count, string stage) => count == 1
        ? string.Format(CultureInfo.CurrentCulture, Strings.FoundDotEnvWithOneValue, stage)
        : string.Format(CultureInfo.CurrentCulture, Strings.FoundDotEnvWithValue, count, stage);

    /// <summary>What Copy as .env asks before a protected stage's values leave.</summary>
    internal static string CopyProtected(string stage, int count) => count == 1
        ? string.Format(CultureInfo.CurrentCulture, Strings.CopyOneProtectedValue, stage)
        : string.Format(CultureInfo.CurrentCulture, Strings.CopyProtectedValues, stage, count);

    /// <summary>What the copy ask says of a protected stage: "prod is protected; the clipboard clears shortly."</summary>
    internal static string ProtectedClipboardClears(string stage) => string.Format(CultureInfo.CurrentCulture, Strings.ValueIsProtectedClipboardClears, stage);

    /// <summary>The copy ask's button: "Copy 7 values", or "Copy value" for one.</summary>
    internal static string CopyValues(int count) => count == 1 ? Strings.CopyTheValue : string.Format(CultureInfo.CurrentCulture, Strings.CopyCountValues, count);

    /// <summary>Where the shell hook's line goes, and what it does.</summary>
    internal static string ShellHookNote(string file) => string.Format(CultureInfo.CurrentCulture, Strings.ShellHookNoteValue, file);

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

    /// <summary>"1 item", "341 items".</summary>
    internal static string Items(int count) => Plural(count, Strings.ItemCountOne, Strings.ItemCount);

    /// <summary>"2 open", how many vaults a search of all vaults covers.</summary>
    internal static string VaultsOpen(int count) => string.Format(CultureInfo.CurrentCulture, Strings.ValueOpen, count);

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
    /// computer's agent rules were reset, that alone. Null when nothing was.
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
            lines.Add(Plural(upgrade.RulesReset, Strings.AgentRulesWereResetOne, Strings.AgentRulesWereReset));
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

    /// <summary>A stage's variables another stage has: "1 missing value", "3 missing values".</summary>
    internal static string MissingValues(int count) => Plural(count, Strings.MissingValueCountOne, Strings.MissingValueCount);

    /// <summary>Values a stage lacks, as a sentence names them: "a value", "3 values".</summary>
    internal static string SomeValues(int count) => Plural(count, Strings.SomeValuesOne, Strings.SomeValues);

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

    internal static string LoadAutomaticallyIn(string folder) => string.Format(CultureInfo.CurrentCulture, Strings.AutomaticForFolderValue, Strings.LoadAutomatically, folder);

    internal static string FolderPermissionFailed(string problem) => string.Format(CultureInfo.CurrentCulture, Strings.FolderPermissionFailedValue, problem);

    internal static string ImportLinksFolder(string folder, bool automatic) =>
        string.Format(CultureInfo.CurrentCulture, Strings.ImportLinksFolderValue, folder, automatic ? Strings.FolderLoadingOn : Strings.FolderLoadingOff);

    internal static string ConversionLinksFolder(string folder, bool automatic) =>
        string.Format(CultureInfo.CurrentCulture, Strings.ConversionLinksFolderValue, folder, automatic ? Strings.FolderLoadingOn : Strings.FolderLoadingOff);

    internal static string FolderLinkStatus(string folder, bool linked) =>
        string.Format(CultureInfo.CurrentCulture, linked ? Strings.FolderLinkedValue : Strings.FolderNotLinkedValue, folder);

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

    /// <summary>What a field's new type lets an agent get without asking.</summary>
    internal static string AsTypeGetsWithoutAsking(string type, string who, string field, string gives) => string.Format(CultureInfo.CurrentCulture, Strings.AsXYGetsZWithoutAsking, type, who, field, gives);

    /// <summary>What a field's new type has an agent asked for first.</summary>
    internal static string AsTypeIsAsked(string type, string who, string field, string gives) => string.Format(CultureInfo.CurrentCulture, Strings.AsXYIsAskedForZ, type, who, field, gives);

    /// <summary>A field's new type that gives agents nothing.</summary>
    internal static string AsTypeAgentsDontGet(string type, string field) => string.Format(CultureInfo.CurrentCulture, Strings.AsXAgentsDontGetY, type, field);

    /// <summary>What agents get from a Reference: what its source gives.</summary>
    internal static string AgentsGetWhatGives(string source) => string.Format(CultureInfo.CurrentCulture, Strings.AgentsGetWhatXGives, source);

    /// <summary>Which of the person's rules decides a field's release.</summary>
    internal static string YourRuleFor(string scope) => string.Format(CultureInfo.CurrentCulture, Strings.YourRuleForX, scope);

    /// <summary>A type's own default rule, when it decides a field's release.</summary>
    internal static string TypeDefault(string type) => string.Format(CultureInfo.CurrentCulture, Strings.TheXDefault, type);

    /// <summary>What a release hands an agent, when that is not the value.</summary>
    internal static string AReleaseGives(string gives) => string.Format(CultureInfo.CurrentCulture, Strings.AReleaseGivesX, gives);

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

    /// <summary>What an agent gets from a field without asking.</summary>
    internal static string GetsWithoutAsking(string agent, string gives) => string.Format(CultureInfo.CurrentCulture, Strings.XGetsYWithoutAsking, agent, gives);

    /// <summary>What an agent is asked before it gets from a field.</summary>
    internal static string IsAsked(string agent, string gives) => string.Format(CultureInfo.CurrentCulture, Strings.XIsAskedForY, agent, gives);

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
    internal static string FieldReplaced(string field) => string.Format(CultureInfo.CurrentCulture, Strings.FieldReplacedKeptInHistory, field);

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
}
