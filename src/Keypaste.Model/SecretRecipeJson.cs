using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Keypaste.Model;

/// <summary>A recipe as a JSON object: the settings an item remembers, and the recipe a terminal's edit carries to the vault's holder.</summary>
/// <remarks>
/// <para>
/// One reader serves both, so the remembered settings and the wire cannot drift into two spellings. A recipe using
/// only what keypaste 1.0 knew is written with the kind <c>characters</c> or <c>words</c>, which a 1.0 holder reads;
/// one using anything newer is written <c>custom-characters</c> or <c>custom-words</c>, which a 1.0 holder refuses,
/// rather than reading the fields it knows and generating a password that breaks a site's rules.
/// </para>
/// <para>Keys are snake_case and a flag is written only when true, as the approver protocol writes them.</para>
/// </remarks>
internal static class SecretRecipeJson
{
    internal const string Characters = "characters";
    internal const string CustomCharacters = "custom-characters";
    internal const string Words = "words";
    internal const string CustomWords = "custom-words";

    /// <summary>The kind word for a recipe.</summary>
    internal static string KindOf(SecretRecipe recipe) => (recipe.Kind, recipe.IsCustom) switch
    {
        (SecretRecipeKind.Words, false) => Words,
        (SecretRecipeKind.Words, true) => CustomWords,
        (_, false) => Characters,
        _ => CustomCharacters,
    };

    /// <summary>The recipe as one JSON object.</summary>
    internal static string Write(SecretRecipe recipe)
    {
        using var stream = new MemoryStream();

        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("kind", KindOf(recipe));

            if (recipe.Kind == SecretRecipeKind.Words)
            {
                var words = recipe.Words;
                writer.WriteNumber("words", words.WordCount);
                writer.WriteString("separator", new string(words.Separator, 1));
                WriteTrue(writer, "capitalize", words.Capitalize);
                WriteTrue(writer, "number", words.AddNumber);
            }
            else
            {
                var characters = recipe.Characters;
                writer.WriteNumber("length", characters.Length);
                writer.WriteNumber("alphabet", (int)characters.Alphabet);
                WriteTrue(writer, "no_lookalikes", characters.ExcludeLookalikes);

                if (characters.SymbolSet is { } symbols)
                {
                    writer.WriteString("symbols", symbols);
                }

                if (!string.IsNullOrEmpty(characters.Excluded))
                {
                    writer.WriteString("exclude", characters.Excluded);
                }

                WritePositive(writer, "min_digits", characters.MinimumDigits);
                WritePositive(writer, "min_symbols", characters.MinimumSymbols);
                WritePositive(writer, "max_repeating", characters.MaximumRepeating);
                WritePositive(writer, "max_sequential", characters.MaximumSequential);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Reads a recipe from JSON text, refusing malformed text or a recipe that cannot be generated.</summary>
    internal static bool TryRead(string json, out SecretRecipe recipe)
    {
        recipe = default;

        try
        {
            using var document = JsonDocument.Parse(json);
            return TryRead(document.RootElement, out recipe);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Reads a recipe from a JSON object, refusing an unknown kind, a missing field or a recipe that cannot be generated.</summary>
    internal static bool TryRead(JsonElement element, out SecretRecipe recipe)
    {
        recipe = default;

        if (element.ValueKind != JsonValueKind.Object || !TryString(element, "kind", out var kind))
        {
            return false;
        }

        if (kind is Characters or CustomCharacters
            && TryInteger(element, "length", out var length)
            && TryInteger(element, "alphabet", out var alphabet)
            && (alphabet & ~(int)PasswordAlphabet.Default) == 0)
        {
            var custom = kind == CustomCharacters;
            recipe = SecretRecipe.For(new PasswordRecipe
            {
                Length = length,
                Alphabet = (PasswordAlphabet)alphabet,
                ExcludeLookalikes = TrueOnly(element, "no_lookalikes"),
                SymbolSet = custom && TryString(element, "symbols", out var symbols) ? symbols : null,
                Excluded = custom && TryString(element, "exclude", out var excluded) ? excluded : null,
                MinimumDigits = custom ? OptionalInteger(element, "min_digits") : 0,
                MinimumSymbols = custom ? OptionalInteger(element, "min_symbols") : 0,
                MaximumRepeating = custom ? OptionalInteger(element, "max_repeating") : 0,
                MaximumSequential = custom ? OptionalInteger(element, "max_sequential") : 0,
            });
        }
        else if (kind is Words or CustomWords
            && TryInteger(element, "words", out var words)
            && TryString(element, "separator", out var separator)
            && separator.Length == 1)
        {
            var custom = kind == CustomWords;
            recipe = SecretRecipe.For(new PassphraseRecipe
            {
                WordCount = words,
                Separator = separator[0],
                Capitalize = custom && TrueOnly(element, "capitalize"),
                AddNumber = custom && TrueOnly(element, "number"),
            });
        }
        else
        {
            return false;
        }

        return recipe.TryValidate(out _);
    }

    private static void WriteTrue(Utf8JsonWriter writer, string name, bool value)
    {
        if (value)
        {
            writer.WriteBoolean(name, true);
        }
    }

    private static void WritePositive(Utf8JsonWriter writer, string name, int value)
    {
        if (value > 0)
        {
            writer.WriteNumber(name, value);
        }
    }

    private static bool TryString(JsonElement element, string name, [NotNullWhen(true)] out string? value)
    {
        value = element.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null;
        return value is not null;
    }

    private static bool TryInteger(JsonElement element, string name, out int value)
    {
        value = 0;
        return element.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.Number && found.TryGetInt32(out value);
    }

    /// <summary>An integer that may be left out, as zero; a present value that is not an integer reads as -1, which validation refuses.</summary>
    private static int OptionalInteger(JsonElement element, string name) =>
        !element.TryGetProperty(name, out _) ? 0 : TryInteger(element, name, out var value) ? value : -1;

    private static bool TrueOnly(JsonElement element, string name) =>
        element.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.True;
}
