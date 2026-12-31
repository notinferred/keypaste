using System.Reflection;
using System.Runtime.CompilerServices;
using Keypaste.Core.Browser;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A record prints every property it has unless it says otherwise, so one that holds a value would put it in a log line, an error or a terminal
/// that only meant to name it.
/// </summary>
/// <remarks>
/// It marks the properties named below in an otherwise empty record and reads its text. A value kept under another name isn't seen, such as a
/// username or an address, which prompts and requests show, nor is part of one that reached another property.
/// </remarks>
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
    public void No_record_prints_a_value() =>
        Assert.Equal(string.Empty, string.Join(", ", Printing([.. typeof(Vault).Assembly.GetTypes(), .. typeof(EntryName).Assembly.GetTypes(), .. typeof(CredentialRequest).Assembly.GetTypes()])));

    [Fact]
    public void An_item_a_page_may_match_prints_only_its_path() => Assert.Equal("web/Bank", new BrowserItem(new EntryName("web", "Bank"), "a-user", "https://bank.example", null).ToString());

    [Fact]
    public void A_record_that_prints_its_value_is_found() => Assert.Equal(2, Printing([typeof(Printed), typeof(PrintedByItself)]).Count());

    private static IEnumerable<string> Printing(IEnumerable<Type> types) =>
        from type in types
        where !type.IsAbstract && !type.ContainsGenericParameters && type.GetMethod("PrintMembers", BindingFlags.NonPublic | BindingFlags.Instance) is not null && !_others.Contains(type.Name)
        from property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
        where _values.Contains(property.Name) && property.PropertyType == typeof(string)
        orderby type.FullName
        where Prints(type, property.Name)
        select $"{type.FullName}.{property.Name}";

    private static bool Prints(Type type, string property)
    {
        const string marker = "a-marked-value";

        if (type.GetField($"<{property}>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance) is not { } field)
        {
            return false;
        }

        var record = Empty(type);
        field.SetValue(record, marker);
        return record.ToString()!.Contains(marker, StringComparison.Ordinal);
    }

    // Its text and the records in it are empty, not null, so a record's own ToString can name them.
    private static object Empty(Type type)
    {
        var record = RuntimeHelpers.GetUninitializedObject(type);

        foreach (var field in type.GetFields(BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (field.FieldType == typeof(string))
            {
                field.SetValue(record, string.Empty);
            }
            else if (field.FieldType != type && !field.FieldType.IsAbstract && field.FieldType.GetMethod("<Clone>$") is not null)
            {
                field.SetValue(record, Empty(field.FieldType));
            }
            else if (field.FieldType is { IsClass: true, IsAbstract: false } && field.FieldType.GetConstructor(Type.EmptyTypes) is not null)
            {
                field.SetValue(record, Activator.CreateInstance(field.FieldType));
            }
            else if (field.FieldType is { IsGenericType: true, IsInterface: true } && field.FieldType.IsAssignableFrom(field.FieldType.GenericTypeArguments[0].MakeArrayType()))
            {
                field.SetValue(record, Array.CreateInstance(field.FieldType.GenericTypeArguments[0], 0));
            }
        }

        return record;
    }

    private sealed record Printed(string Value);

    private sealed record PrintedByItself(string Password)
    {
        public override string ToString() => $"signed in with {Password}";
    }
}
