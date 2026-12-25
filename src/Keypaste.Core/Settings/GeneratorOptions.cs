using System.Globalization;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Settings;

/// <summary>The last valid choices in each mode of the desktop generator, shared by this device's vaults.</summary>
public sealed record GeneratorOptions
{
    private GeneratorOptions()
    {
    }

    /// <summary>The generator's starting choices until changed.</summary>
    public static GeneratorOptions Default { get; } = new();

    /// <summary>Whether the generator opens in passphrase mode.</summary>
    public bool UseWords { get; private init; }

    /// <summary>The settings of the password controls.</summary>
    public PasswordRecipe Password { get; private init; } = PasswordRecipe.Default;

    /// <summary>The settings of the passphrase controls.</summary>
    public PassphraseRecipe Passphrase { get; private init; } = PassphraseRecipe.Default;

    /// <summary>Remembers a valid choice in its mode, leaving the other mode's settings alone.</summary>
    /// <param name="recipe">The settings of the visible controls.</param>
    /// <returns>The updated options, or the existing ones when the recipe is invalid or the controls cannot express it.</returns>
    public GeneratorOptions WithRecipe(SecretRecipe recipe)
    {
        if ((recipe.Kind == SecretRecipeKind.Characters && !MinimumsFit(recipe.Characters)) || !recipe.TryValidate(out _))
        {
            return this;
        }

        if (recipe.Kind == SecretRecipeKind.Words)
        {
            return char.IsSurrogate(recipe.Words.Separator) ? this : this with { UseWords = true, Passphrase = recipe.Words };
        }

        var password = recipe.Characters;
        if ((password.Alphabet & ~PasswordAlphabet.Default) != 0 || password.MaximumRepeating != 0 || password.MaximumSequential != 0)
        {
            return this;
        }

        var excluded = SetOf(password.Excluded + (password.ExcludeLookalikes ? PasswordGenerator.Lookalikes : string.Empty));
        return this with
        {
            UseWords = false,
            Password = password with
            {
                ExcludeLookalikes = false,
                SymbolSet = password.SymbolSet is { } symbols ? Characters(SetOf(symbols)) : null,
                Excluded = excluded != 0 ? Characters(excluded) : null,
            },
        };
    }

    internal const string Section = "generator";
    internal static bool Known(string key) => key is "options" or "length" or "minimum_digits" or "minimum_symbols" or "symbols" or "leave_out" or "words" or "separator";

    private static readonly (PasswordAlphabet Kind, string Name)[] _kinds =
    [
        (PasswordAlphabet.Uppercase, "uppercase"),
        (PasswordAlphabet.Lowercase, "lowercase"),
        (PasswordAlphabet.Digits, "digits"),
        (PasswordAlphabet.Symbols, "symbols"),
    ];

    internal void Write(TomlWriter writer)
    {
        List<string> options = [.. _kinds.Where(kind => Password.Alphabet.HasFlag(kind.Kind)).Select(kind => kind.Name)];
        if (UseWords)
        {
            options.Add("passphrase");
        }

        if (Passphrase.Capitalize)
        {
            options.Add("capitalize");
        }

        if (Passphrase.AddNumber)
        {
            options.Add("number");
        }

        writer.BlankLine().Table(Section)
            .Strings("options", options)
            .Number("length", Password.Length)
            .Number("minimum_digits", Password.MinimumDigits)
            .Number("minimum_symbols", Password.MinimumSymbols)
            .Number("words", Passphrase.WordCount)
            .Number("separator", Passphrase.Separator, "the separator's character code");

        if (Password.SymbolSet is { } symbols)
        {
            writer.Text("symbols", SetOf(symbols).ToString("X24", CultureInfo.InvariantCulture));
        }

        if (Password.Excluded is { } excluded)
        {
            writer.Text("leave_out", SetOf(excluded).ToString("X24", CultureInfo.InvariantCulture));
        }
    }

    internal static GeneratorOptions? Read(TomlTable table)
    {
        int Number(string key) => table.TryGet(key, out var pair) && pair.Value.Kind == TomlValueKind.Number ? pair.Value.Number : -1;
        var separator = Number("separator");
        if (separator is < 0 or > char.MaxValue || char.IsSurrogate((char)separator) ||
            !table.TryGet("options", out var written) || written.Value.Kind != TomlValueKind.Array ||
            !TryReadSet(table, "symbols", out var symbols) || !TryReadSet(table, "leave_out", out var excluded))
        {
            return null;
        }

        var options = written.Value.Items.ToHashSet(StringComparer.Ordinal);
        var alphabet = PasswordAlphabet.None;
        foreach (var (kind, name) in _kinds)
        {
            if (options.Remove(name))
            {
                alphabet |= kind;
            }
        }

        var useWords = options.Remove("passphrase");
        var phrase = new PassphraseRecipe
        {
            WordCount = Number("words"),
            Separator = (char)separator,
            Capitalize = options.Remove("capitalize"),
            AddNumber = options.Remove("number"),
        };
        var password = new PasswordRecipe
        {
            Alphabet = alphabet,
            Length = Number("length"),
            MinimumDigits = Number("minimum_digits"),
            MinimumSymbols = Number("minimum_symbols"),
            SymbolSet = symbols,
            Excluded = excluded,
        };

        return options.Count == 0 && MinimumsFit(password) && password.TryValidate(out _) && phrase.TryValidate(out _)
            ? new GeneratorOptions { UseWords = useWords, Password = password, Passphrase = phrase }
            : null;
    }

    // Bound hand-edited numbers before the recipe adds the minimums together.
    private static bool MinimumsFit(PasswordRecipe password) =>
        password.MinimumDigits <= PasswordGenerator.MaximumLength && password.MinimumSymbols <= PasswordGenerator.MaximumLength;

    // Both controls describe sets over printable ASCII. A bit per possible character keeps no pasted sequence.
    private static UInt128 SetOf(string input)
    {
        UInt128 set = 0;
        foreach (var character in input)
        {
            if (character is >= '!' and <= '~')
            {
                set |= UInt128.One << (character - '!');
            }
        }

        return set;
    }

    private static string Characters(UInt128 set)
    {
        var characters = new StringBuilder();
        for (var character = '!'; character <= '~'; character++)
        {
            if ((set & (UInt128.One << (character - '!'))) != 0)
            {
                characters.Append(character);
            }
        }

        return characters.ToString();
    }

    private static bool TryReadSet(TomlTable table, string key, out string? result)
    {
        result = null;
        if (!table.TryGet(key, out var pair))
        {
            return true;
        }

        if (pair.Value.Kind != TomlValueKind.Text || pair.Value.Text.Length != 24 ||
            !UInt128.TryParse(pair.Value.Text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var set) || (set >> 94) != 0)
        {
            return false;
        }

        result = Characters(set);
        return true;
    }
}
