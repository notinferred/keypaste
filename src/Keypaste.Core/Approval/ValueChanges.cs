using System.Globalization;

namespace Keypaste.Core.Approval;

/// <summary>What a prompt says about when a field's value last changed, and by whom where the vault records it; never the value.</summary>
internal static class ValueChanges
{
    /// <summary>
    /// <c>supplied by claude-code on 3 Dec 2026</c> or <c>typed for claude-code on 3 Dec 2026</c> while the field still holds that
    /// value; otherwise <c>item changed 3 Dec 2026</c>, since KeePass keeps one change time for the whole item; empty for an item not here.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item.</param>
    /// <param name="field">The field, by the name an agent asks for it.</param>
    /// <returns>The words.</returns>
    internal static string Of(Vault vault, EntryName name, string field)
    {
        if (vault.SuppliedBy(name, field) is { } supplied)
        {
            return $"supplied by {Who(supplied)} on {Day(supplied.On)}";
        }

        if (vault.TypedFor(name, field) is { } typed)
        {
            return $"typed for {Who(typed)} on {Day(typed.On)}";
        }

        return ItemChanged(vault, name);
    }

    /// <summary><c>item changed 3 Dec 2026</c>, the item's own last change on this computer's calendar; empty for an item not here.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item.</param>
    /// <returns>The words.</returns>
    internal static string ItemChanged(Vault vault, EntryName name) =>
        vault.ModifiedAt(name) is { } at ? $"item changed {Day(DateOnly.FromDateTime(at.ToLocalTime().DateTime))}" : string.Empty;

    /// <summary>The origin a field records while it still holds an agent's value, such as <c>supplied by claude-code; a model has seen it</c>; empty otherwise.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item.</param>
    /// <param name="field">The field.</param>
    /// <returns>The words.</returns>
    internal static string SuppliedOrigin(Vault vault, EntryName name, string field)
    {
        try
        {
            return vault.SuppliedBy(name, field) is { } supplied ? SuppliedValuePrompt.OriginOf(Who(supplied)) : string.Empty;
        }
        catch (VaultException)
        {
            // Two items under one path: neither origin can be told apart by name, so none is claimed.
            return string.Empty;
        }
    }

    private static string Who(TypedMark mark) => EntryNameSanitizer.Sanitize(mark.Agent.Length > 0 ? mark.Agent : mark.Client).Text;

    private static string Day(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
}
