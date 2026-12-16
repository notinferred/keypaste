namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The ratified design's screens, each by its shot name, and the frame the renderer draws for it today, so a comparison sets each
/// design beside the app's own drawing of it.
/// </summary>
/// <remarks>
/// A shot named <c>app-NN-…</c> is one of the ten app screens drawn at 2560 by 1600; the rest are numbered as the final pass numbered
/// them. A frame drawn before the design keeps its own name here until the part that rebuilds its screen draws it under the shot's
/// name, and a shot the app has no frame for yet is absent, so a comparison lists it as not built.
/// </remarks>
internal static class DesignShots
{
    /// <summary>Each shot and the frame that draws it.</summary>
    internal static IReadOnlyDictionary<string, string> Frames { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["app-01-main"] = "10-secrets-login",
        ["app-02-no-access"] = "01-all-items",
        ["app-03-hover"] = "10h-secrets-hover",
        ["app-04-editing"] = "20-secrets-edit",
        ["app-05-editing-secret"] = "20s-secrets-edit-secret",
        ["app-06-rename"] = "19-secrets-edit-title",
        ["app-07-search"] = "18e-search-results",
        ["app-08-approval"] = "91-approval",
        ["app-09-agents"] = "21-agents-full",

        ["101-welcome"] = "101-welcome",
        ["102-tour"] = "102-tour",
        ["103-terms"] = "103-terms",
        ["104-create-vault"] = "104-create-vault",
        ["105-open-keepass"] = "105-open-keepass",
        ["106-unlock-method"] = "106-unlock-method",
        ["111-lock"] = "111-lock",
        ["112-lock-keys"] = "112-lock-keys",
        ["113-lock-waiting"] = "113-lock-waiting",
        ["115-lock-wrong"] = "115-lock-wrong",
        ["121-sign-in"] = "12-items-share-signing-in",
        ["122-account"] = "04-settings-account",
        ["131-settings-general"] = "04-settings-general",
        ["132-settings-vault"] = "04-settings-this-vault",
        ["134-settings-browser"] = "04-settings-browser",
        ["135-settings-about"] = "04-settings-about",
        ["133-settings-security"] = "04-settings-locking-and-privacy",
        ["141-terms"] = "00e-terms-window",
        ["142-migration"] = "91b6-migration-summary",
        ["143-uninstall"] = "04i-help-uninstall-keypaste-menus",
        ["144-uninstall-confirm"] = "04f-uninstall-over-the-window",
        ["150-settings-surface"] = "04-settings-general",
        ["151a-settings-accessibility"] = "04-settings-accessibility",
        ["151b-focus-labels"] = "06-focus-list",

        ["201-share-sheet"] = "12-items-share-made",
        ["202-shared-links"] = "03-security-shared-links",
        ["203-receive-share"] = "12-items-share-receive",
        ["204-import-sheet"] = "import-menu-open",
        ["205-import-review"] = "9a-export-preview",
        ["207-trash"] = "93-trash-rows",
        ["208-item-history"] = "14-secrets-history",
        ["209-generator"] = "13b-secrets-generate",
        ["210-findings"] = "96-recommendations",
        ["211-activity-log"] = "03-security-activity-log-verify",
        ["212-update-ready"] = "04p-update-ready-strip",
        ["213-save-failed-conflict"] = "61-title-changed-on-disk",
        ["215-agents-empty"] = "60-empty-agents",
        ["216-connect-tool"] = "24-agents-connect",

        ["301-cards-pick-clash"] = "91v-clash-picker",
        ["302-cards-edit-save-value"] = "91g-item-change",
        ["303-cards-run-prod"] = "91c-run-approval",
        ["304-cards-shell-terminal"] = "91b2-shell-approval",
        ["305-cards-folder-stage"] = "91b3-folder-allow",
        ["310-menu-new"] = "13i-items-add-menu",
        ["311-menu-item-more"] = "12-secrets-menu",
        ["313-delete-undo"] = "18-secrets-delete",
        ["314-confirm-delete"] = "94-trash-confirm",
        ["315-confirm-loosen"] = "rules-2-confirm-sheet",

        ["401-empty-vault"] = "60-empty-items",
        ["403-search-no-results"] = "18f-search-no-results",
        ["404-empty-project"] = "41i-env-empty-project",
        ["410-narrow-1100"] = "16-secrets-1100",
        ["411-narrow-820"] = "16b-secrets-820",
        ["412-all-kinds-menu"] = "17f-items-all-kinds-menu",
        ["413-recent-menu"] = "17h-items-sort-menu",
        ["415-vault-switcher"] = "95b-vault-menu",
        ["420-card-linked-set"] = "91l-linked-set",
        ["421-stage-unset-missing"] = "40-env-staging",
        ["422a-delete-project"] = "49b-env-delete",
        ["422c-rename-project"] = "49-env-rename",
        ["406b-focus-field"] = "10k-secrets-key-hints",
        ["414-key-hints"] = "10k-secrets-key-hints",
        ["423-field-deleted-undo"] = "23-secrets-field-deleted-undo",
        ["424-copied-countdown"] = "61-clipboard-countdown",
        ["425-saved-searches"] = "18n-search-save-this-search",

        ["501-windows-main"] = "10w-secrets-windows",
        ["503-linux-main"] = "10l-secrets-linux",

        ["1101a-add-field-menu"] = "fields-add-field-type-menu",
        ["1101b-add-field-row"] = "20h-secrets-add-field-row",
        ["1102-add-field-guess"] = "fields-add-field-guessed",
        ["1105-new-login"] = "13-secrets-new",
        ["1106-templates"] = "13k-items-new-templates",
        ["1107-types-states"] = "fields-every-type-rest",
        ["1112-certificate"] = "fields-hover-certificate",
        ["1113-reference"] = "fields-reference-picker",
        ["1114a-one-time-code"] = "fields-hover-one-time-code",
        ["1114b-one-time-setup"] = "fields-one-time-code-setup",
        ["1116a-type-rules-field"] = "fields-type-and-rules",
        ["1117-env-import-types"] = "finding-1-guessed-types",
    };

    /// <summary>
    /// Each window the design never drew, by name, with the frame that draws it and the drawn part it was built from, so a comparison
    /// shows it as "undrawn, built from" that part.
    /// </summary>
    internal static IReadOnlyDictionary<string, (string Frame, string Part)> Undrawn { get; } = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["undrawn-diagnostics"] = ("95b-settings-diagnostics", "the Settings place and its boxed tables"),
        ["undrawn-pairing"] = ("91m-pairing", "the approval card family"),
        ["undrawn-kdbx-import"] = ("94-import-mapped", "the sheet"),
        ["undrawn-saved-search-editor"] = ("18o-saved-search-editor", "the sheet"),
        ["undrawn-yubikey-touch"] = ("72-yubikey-save-touch", "the sheet"),
        ["undrawn-generator-history"] = ("13d-generator-history", "the sheet"),
        ["undrawn-terms-agreement"] = ("00h-settings-terms-asked", "the sheet"),
        ["undrawn-file-handed-in"] = ("d8-handed-ask", "the confirmation form"),
        ["undrawn-uninstall-unfinished"] = ("04g-uninstall-unfinished", "the confirmation form"),
    };

    /// <summary>Each drawn shot of the app's own windows with no frame here, and why the headless renderer draws none.</summary>
    internal static IReadOnlyDictionary<string, string> NotDrawnHeadless { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["204-import-sheet"] = "The app has no import chooser sheet: Import opens the system's file picker, which a headless window cannot draw.",
        ["206-export-sheet"] = "The app exports only an encrypted copy, straight to the system's save dialog, so there is no export sheet to draw.",
        ["214-tray-menu"] = "The tray menu is the system's native menu, which the headless renderer does not draw.",
        ["312-move-popover"] = "Move to folder is a submenu of the item's more menu; the drawn popover is not built.",
        ["426a-tool-setup-prompt"] = "No notice offers to connect a tool found but not connected; Connect's behaviour stays with S-0025.",
        ["427-cli-prompts"] = "The command line's output, which the CLI's own tests draw, not the desktop renderer.",
    };
}
