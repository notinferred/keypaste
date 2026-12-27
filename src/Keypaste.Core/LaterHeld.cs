namespace Keypaste.Core;

/// <summary>What in an item or a group a later keypaste's part belongs to: the whole of it, one field's record, one link, or one element of a project's record.</summary>
/// <param name="Place">The place, by the key or field that holds it.</param>
/// <param name="Name">Which one there, empty for the whole.</param>
internal readonly record struct LaterOwner(string Place, string Name);

/// <summary>One part a later keypaste added.</summary>
/// <param name="Owner">What it belongs to.</param>
/// <param name="Name">Its name there.</param>
internal readonly record struct LaterPart(LaterOwner Owner, string Name);

/// <summary>Every part a later keypaste added to one version of an item or a group, and what of it can hold some: never read for what they mean.</summary>
internal sealed class LaterHeld
{
    private static readonly Dictionary<string, string> _none = new(StringComparer.Ordinal);

    private readonly Dictionary<LaterOwner, IReadOnlyDictionary<string, string>> _parts = [];

    /// <summary>Whether it holds no unknown part.</summary>
    internal bool IsEmpty => _parts.Values.All(parts => parts.Count == 0);

    /// <summary>Notes something that can hold unknown parts, with those it holds. Of two by one name the first counts.</summary>
    internal void Add(LaterOwner owner, IReadOnlyDictionary<string, string> parts) => _parts.TryAdd(owner, parts);

    /// <summary>The unknown parts of one thing, or null when it isn't here.</summary>
    internal IReadOnlyDictionary<string, string>? Of(LaterOwner owner) => _parts.GetValueOrDefault(owner);

    /// <summary>One part's value, or null for none.</summary>
    internal string? ValueOf(LaterPart part) => Of(part.Owner)?.GetValueOrDefault(part.Name);

    /// <summary>
    /// The one rule by which two copies' unknown parts are merged, whichever is merged into which: a part only one copy changed since the
    /// version they share is as that copy has it, removed or not; one both changed is as the later has it; and where nothing tells what was
    /// there before, either copy's stays, the later's first. What is in one copy alone keeps its own parts.
    /// </summary>
    /// <remarks>
    /// What comes from the earlier copy fits in what the later one's leaves of <see cref="LaterParts.MaxLength"/>, counted over the whole,
    /// so no number of merges heaps it up; a part that doesn't fit is left out, never a smaller one after it.
    /// </remarks>
    /// <param name="later">The copy changed later.</param>
    /// <param name="earlier">The other copy.</param>
    /// <param name="wasShared">Whether a part's value, null for none, is the one the shared version has; null where nothing tells.</param>
    /// <param name="stays">Whether the merged version still holds what a part belongs to.</param>
    internal static LaterMerge Merged(LaterHeld later, LaterHeld earlier, Func<LaterPart, string?, bool?> wasShared, Func<LaterOwner, bool> stays)
    {
        Dictionary<LaterOwner, SortedDictionary<string, string>> merged = [];
        List<(LaterPart Part, string? Value, long Growth)> changes = [];
        long left = LaterParts.MaxLength;

        foreach (var owner in later._parts.Keys.Union(earlier._parts.Keys).Where(stays))
        {
            var (last, other) = (later.Of(owner), earlier.Of(owner));
            merged[owner] = new(StringComparer.Ordinal);

            foreach (var (name, value) in last ?? _none)
            {
                merged[owner][name] = value;
                left -= LaterParts.SizeOf(name, value);
            }

            foreach (var name in (last?.Keys ?? []).Union(other?.Keys ?? [], StringComparer.Ordinal))
            {
                LaterPart part = new(owner, name);
                var own = last?.GetValueOrDefault(name);
                var value = last is null ? other![name] : other is null ? own : Kept(part, own, other.GetValueOrDefault(name));

                if (!string.Equals(value, own, StringComparison.Ordinal))
                {
                    changes.Add((part, value, LaterParts.SizeOf(name, value) - LaterParts.SizeOf(name, own)));
                }
            }
        }

        var leftOut = false;
        HashSet<string> changed = new(StringComparer.Ordinal);

        // What makes room goes first, so a part left out for want of it can't fit the next time.
        foreach (var (part, value, growth) in changes.OrderBy(change => change.Growth > 0)
            .ThenBy(change => change.Part.Owner.Place, StringComparer.Ordinal).ThenBy(change => change.Part.Owner.Name, StringComparer.Ordinal).ThenBy(change => change.Part.Name, StringComparer.Ordinal))
        {
            if (growth > 0 && growth > left)
            {
                leftOut = true;
                continue;
            }

            left -= growth;
            changed.Add(part.Owner.Place);

            if (value is null)
            {
                merged[part.Owner].Remove(part.Name);
            }
            else
            {
                merged[part.Owner][part.Name] = value;
            }
        }

        LaterHeld held = new();

        foreach (var (owner, parts) in merged)
        {
            held.Add(owner, parts);
        }

        return new LaterMerge(held, changed, leftOut);

        string? Kept(LaterPart part, string? last, string? other) =>
            string.Equals(last, other, StringComparison.Ordinal) || wasShared(part, other) == true ? last
                : wasShared(part, last) switch { true => other, false => last, null => last ?? other };
    }
}

/// <summary>Two copies' unknown parts as <see cref="LaterHeld.Merged"/> joined them.</summary>
/// <param name="Held">The merged version's.</param>
/// <param name="Changed">Each <see cref="LaterOwner.Place"/> where they are other than the later copy's.</param>
/// <param name="LeftOut">Whether one of the earlier copy's didn't fit.</param>
internal sealed record LaterMerge(LaterHeld Held, IReadOnlySet<string> Changed, bool LeftOut);
