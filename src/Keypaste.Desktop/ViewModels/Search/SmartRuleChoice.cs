using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>One of a condition's rules as the editor's menu names it, in the drawing's order (A15).</summary>
internal sealed record SmartRuleChoice(SmartRule Rule, string Label)
{
    internal static IReadOnlyList<SmartRuleChoice> All =>
    [
        new(SmartRule.SearchFinds, Strings.SearchFinds),
        new(SmartRule.TagIs, Strings.TagIs),
        new(SmartRule.KindIs, Strings.KindIs),
        new(SmartRule.TitleContains, Strings.TitleContains),
        new(SmartRule.UsernameContains, Strings.UsernameContains),
        new(SmartRule.WebsiteContains, Strings.WebsiteContains),
        new(SmartRule.FolderIs, Strings.FolderIs),
        new(SmartRule.HasField, Strings.HasField),
        new(SmartRule.HasOneTimeCode, Strings.HasAOneTimeCode),
        new(SmartRule.HasAttachment, Strings.HasAnAttachment),
        new(SmartRule.ChangedWithin, Strings.ChangedWithinDays),
        new(SmartRule.ExpiresWithin, Strings.ExpiresWithinDays),
    ];

    public override string ToString() => Label;
}
