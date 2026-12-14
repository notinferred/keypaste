
using Keypaste.Core.Requests;

namespace Keypaste.Core.Editing;

/// <summary>
/// The item <c>keypaste share &lt;item&gt;</c> names, found the same way by the CLI on a vault it opened and by the app that
/// holds the vault for it: an entry path, a title naming one item, or a <c>kp://</c> reference.
/// </summary>
public static class ShareTarget
{
    /// <summary>The item <paramref name="item"/> names, outside keypaste's own groups.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="item">An entry path, a bare title, or a <c>kp://</c> reference, as typed.</param>
    /// <param name="refusal">Why no one item is named, in the CLI's words; its lines list the items a shared title names.</param>
    /// <returns>The item, or null.</returns>
    public static EntryName? Resolve(Vault vault, string item, out EditRefusal? refusal)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(item);

        if (!item.StartsWith(KpReferences.Scheme, StringComparison.Ordinal))
        {
            return ResolveOperand(vault, item, out refusal);
        }

        if (!KpReferences.TryParse(item, out var reference, out var error))
        {
            refusal = new EditRefusal(EditRefusalKind.Invalid, error);
            return null;
        }

        return reference switch
        {
            EnvReference env => ResolveVariable(vault, env, out refusal),
            EntryReference named => ResolveNamed(vault, named, out refusal),
            _ => Refused(EditRefusalKind.Invalid, "a shared env value's reference names its stage: kp://<project>/<stage>/<KEY>", out refusal),
        };
    }

    private static EntryName? ResolveNamed(Vault vault, EntryReference reference, out EditRefusal? refusal)
    {
        var name = reference.Entry;

        if (ReservedGroups.IsReserved(name.GroupPath))
        {
            return Refused(EditRefusalKind.Invalid, "keypaste's own records cannot be shared", out refusal);
        }

        VaultEntry? found;
        try
        {
            // A reference with the item's UUID finds that item whatever its name is now.
            found = reference.Item is { } item ? vault.EntryNameOf(item) is { } current ? vault.Find(current) : null : vault.Find(name);
        }
        catch (VaultException)
        {
            return Refused(EditRefusalKind.Invalid, $"{Clean(reference.ToString())} names more than one item", out refusal);
        }

        if (found is null)
        {
            return Refused(EditRefusalKind.NotFound, $"no item at {Clean(reference.ToString())}", out refusal);
        }

        refusal = null;
        return EntryName.Of(found);
    }

    /// <summary>The entry whose field holds a variable in its environment, refusing none and several.</summary>
    private static EntryName? ResolveVariable(Vault vault, EnvReference env, out EditRefusal? refusal)
    {
        var holding = EnvResolution.List(vault, env.Project, env.Profile).Sources
            .Where(source => string.Equals(source.Key, env.Key, StringComparison.Ordinal))
            .ToList();

        switch (holding.Count)
        {
            case 1:
                refusal = null;
                return holding[0].Entry;

            case 0:
                return Refused(EditRefusalKind.NotFound, $"no item holds {Clean(env.ToString())}", out refusal);

            default:
                var entries = string.Join(", ", holding.Select(source => EntryName.Shown(source.Entry)).Order(StringComparer.Ordinal));
                return Refused(
                    EditRefusalKind.Invalid,
                    $"{Clean(env.ToString())} is on more than one item ({entries}); share it from one: keypaste share <item> --field {Clean(env.Key)}",
                    out refusal);
        }
    }

    /// <summary>An entry path, or a bare title that names exactly one entry outside keypaste's own groups.</summary>
    private static EntryName? ResolveOperand(Vault vault, string operand, out EditRefusal? refusal)
    {
        VaultEntry? byPath;
        try
        {
            byPath = vault.Find(operand);
        }
        catch (VaultException)
        {
            byPath = null;
        }

        if (byPath is not null && !ReservedGroups.IsReserved(byPath.GroupPath))
        {
            refusal = null;
            return EntryName.Of(byPath);
        }

        if (byPath is not null || ReservedGroups.IsReserved(operand))
        {
            return Refused(EditRefusalKind.Invalid, "keypaste's own records cannot be shared", out refusal);
        }

        var titled = vault.ReadEntries()
            .Where(entry => string.Equals(entry.Title, operand, StringComparison.Ordinal))
            .ToList();

        switch (titled.Count)
        {
            case 1:
                refusal = null;
                return EntryName.Of(titled[0]);

            case 0:
                return Refused(EditRefusalKind.NotFound, $"no item '{Clean(operand)}'", out refusal);

            default:
                refusal = new EditRefusal(EditRefusalKind.Invalid, $"more than one item is called '{Clean(operand)}'; name one by its path:")
                {
                    Then = [.. titled.Select(entry => "  " + EntryNameSanitizer.SanitizePath(entry.Path).Text)],
                };
                return null;
        }
    }

    private static EntryName? Refused(EditRefusalKind kind, string reason, out EditRefusal? refusal)
    {
        refusal = new EditRefusal(kind, reason);
        return null;
    }

    private static string Clean(string text) => EntryNameSanitizer.SanitizeProse(text).Text;
}
