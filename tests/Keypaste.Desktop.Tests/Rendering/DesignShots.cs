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

        ["101-welcome"] = "00a-first-run-welcome",
        ["102-tour"] = "62-tour-3-agent",
        ["103-terms"] = "00e-terms-window",
        ["104-create-vault"] = "82-lock-create",
        ["105-open-keepass"] = "00b-first-run-keepassxc",
        ["106-unlock-method"] = "00g-first-run-windows-hello",
        ["111-lock"] = "00-unlock-touch-id",
        ["112-lock-keys"] = "00-unlock-key-file",
        ["113-lock-waiting"] = "00-unlock-waiting",
        ["115-lock-wrong"] = "00-unlock-wrong-password",
        ["122-account"] = "04-settings-account",
        ["131-settings-general"] = "04-settings-general",
        ["132-settings-vault"] = "04-settings-this-vault",
        ["134-settings-browser"] = "04-settings-browser",
        ["135-settings-about"] = "04-settings-about",
        ["133-settings-security"] = "04-settings-locking-and-privacy",
        ["141-terms"] = "00h-settings-terms-asked",
        ["142-migration"] = "91b6-migration-summary",
        ["144-uninstall-confirm"] = "04f-uninstall-over-the-window",

        ["201-share-sheet"] = "12-items-share-made",
        ["202-shared-links"] = "03-security-shared-links",
        ["203-receive-share"] = "12-items-share-receive",
        ["204-import-sheet"] = "import-menu-open",
        ["205-import-review"] = "94-import-mapped",
        ["206-export-sheet"] = "9a-export-preview",
        ["207-trash"] = "93-trash-rows",
        ["208-item-history"] = "14-secrets-history",
        ["209-generator"] = "13b-secrets-generate",
        ["210-findings"] = "96-recommendations",
        ["211-activity-log"] = "03-security-activity-log-verify",
        ["212-update-ready"] = "04d-settings-update-ready",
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
}
