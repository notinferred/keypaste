using Keypaste.Core;
using Keypaste.Core.Recommendations;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>The names of the items holding one password, put in order once for all of them; each item's line names the others.</summary>
internal sealed class SharerNames
{
    private const int _named = 3;

    private readonly Lazy<IReadOnlyList<(CheckedItem Holder, string Name)>> _names;

    /// <param name="shared">The password's items.</param>
    /// <param name="named">An item's title as a sentence names it.</param>
    internal SharerNames(SharedPassword shared, Func<EntryName, string> named)
    {
        ArgumentNullException.ThrowIfNull(shared);
        ArgumentNullException.ThrowIfNull(named);

        _names = new(() => [.. shared.Holders.Select(holder => (holder, named(holder.Entry))).OrderBy(holder => holder.Item2, StringComparer.Ordinal)]);
    }

    /// <summary>The other items holding the password: every one up to three, or two and how many more.</summary>
    internal string Beside(PasswordFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);

        var others = _names.Value.Count - 1;
        List<string> names = [.. _names.Value.Where(sharer => !ReferenceEquals(sharer.Holder, finding.Holder)).Take(_named).Select(sharer => sharer.Name)];

        if (others > _named)
        {
            return $"{names[0]}, {names[1]} and {UseText.OtherItems(others - 2)}";
        }

        return names.Count == 1 ? names[0] : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";
    }
}
