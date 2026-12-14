using Keypaste.Core.Agents;

namespace Keypaste.Core.Tests;

/// <summary>Rules by type as a test sets them, each change one the app makes with the person's confirmation.</summary>
internal static class TypeRuleTesting
{
    /// <summary>The rules with a type set to Allow for every agent or one, as the app sets it once the person confirmed.</summary>
    internal static AgentRules Allowing(this AgentRules rules, FieldType type, string? agent = null) =>
        rules.Ruling(type, AccessRule.Allow, agent);

    /// <summary>The rules with a type set to a rule, or its rule removed, for every agent or one, as the app sets it once the person confirmed.</summary>
    internal static AgentRules Ruling(this AgentRules rules, FieldType type, AccessRule? rule, string? agent = null) =>
        rules.Setting(Scope(type, agent), rule, confirmed: true);

    /// <summary>The scope of a rule for one type, every agent or one, every project and vault.</summary>
    internal static TypeRule Scope(FieldType type, string? agent = null) => new(new RuledType(type), agent, ThisVault: false, Project: null, AccessRule.Ask);

    /// <summary>Reads a field with the release form its type gives by default.</summary>
    internal static bool TryReadTyped(this Approval.ICredentialSource source, EntryName name, string field, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Approval.ReleasedField? value, out Approval.CredentialFailure failure, out string unfilled)
    {
        var custom = !CredentialFields.IsStandard(field) && field is not (CredentialFields.Totp or CredentialFields.Attachment);
        var type = FieldTypes.OfRequest(field, source.Kind(name), custom ? source.StoredType(name, field) : null, custom && source.IsProtected(name, field));
        return source.TryRead(name, field, FieldTypes.Of(type).Release, out value, out failure, out unfilled);
    }
}
