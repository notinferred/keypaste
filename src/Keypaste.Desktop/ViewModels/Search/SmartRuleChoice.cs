using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>One of a condition's rules as the editor's pop-up names it.</summary>
internal sealed record SmartRuleChoice(SmartRule Rule, string Label)
{
    internal static IReadOnlyList<SmartRuleChoice> All =>
    [
        new(SmartRule.TagIs, Strings.TagIs),
        new(SmartRule.KindIs, Strings.KindIs),
        new(SmartRule.WebsiteContains, Strings.WebsiteContains),
        new(SmartRule.HasField, Strings.HasField),
        new(SmartRule.ExpiresWithin, Strings.ExpiresWithinDays),
        new(SmartRule.FolderIs, Strings.FolderIs),
        new(SmartRule.TitleContains, Strings.TitleContains),
        new(SmartRule.UsernameContains, Strings.UsernameContains),
        new(SmartRule.ChangedWithin, Strings.ChangedWithinDays),
        new(SmartRule.HasOneTimeCode, Strings.HasAOneTimeCode),
        new(SmartRule.HasAttachment, Strings.HasAnAttachment),
        new(SmartRule.SearchFinds, Strings.SearchFinds),
    ];

    public override string ToString() => Label;
}
