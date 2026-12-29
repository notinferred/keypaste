using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A record prints every property it has unless it says otherwise, so one that holds a value would put it in a log line, an error or a terminal
/// that only meant to name it.
/// </summary>
/// <remarks>It goes by the names below: a value kept under another name isn't seen, nor is one a record's own <c>ToString</c> prints.</remarks>
[Trait("Level", "Rules")]
public sealed class RecordPrintingRulesTests
{
    private static readonly HashSet<string> _values = new(StringComparer.Ordinal)
    {
        "Value", "EnvValue", "Password", "Passphrase", "Secret", "Notes", "Link", "PrivateKeyPem",
    };

    /// <summary>Records with such a name that hold no vault's value: a tool's settings, a search, a smart folder's rule and the update feed.</summary>
    private static readonly HashSet<string> _others = new(StringComparer.Ordinal) { "ListItem", "SearchTerm", "SmartCondition", "UpdateFeed" };

    [Fact]
    public void No_record_prints_a_value() => Assert.Equal(string.Empty, string.Join(", ", Printing(typeof(Vault).Assembly.GetTypes())));

    [Fact]
    public void A_record_that_prints_its_value_is_found() => Assert.NotEmpty(Printing([typeof(Printed)]));

    private static IEnumerable<string> Printing(IEnumerable<Type> types) =>
        from type in types
        where type.GetMethod("ToString", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, Type.EmptyTypes)?.IsDefined(typeof(CompilerGeneratedAttribute)) == true
        where !_others.Contains(type.Name)
        from property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
        where _values.Contains(property.Name) && property.PropertyType == typeof(string)
        orderby type.FullName
        select $"{type.FullName}.{property.Name}";

    private sealed record Printed(string Value);
}
