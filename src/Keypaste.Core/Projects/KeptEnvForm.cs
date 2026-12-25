using System.Diagnostics.CodeAnalysis;

namespace Keypaste.Core.Projects;

/// <summary>What reads a folder's <c>.env</c>, where the person or the folder says, since the programs that read one disagree about <c>$</c> and <c>\</c>.</summary>
public enum KeptEnvReader
{
    /// <summary>Neither the person nor the folder says, so only a form every reader takes alike is written.</summary>
    Any = 0,

    /// <summary>One that takes <c>$</c> in single quotes as it is: dotenv, <c>node --env-file</c>, Ruby's dotenv, godotenv, Docker Compose or a shell.</summary>
    Literal = 1,

    /// <summary>One that fills in <c>$NAME</c> whatever the quotes: Vite, Next.js or dotenv-expand.</summary>
    Expanding = 2,

    /// <summary>python-dotenv, which fills in <c>${NAME}</c> whatever the quotes and reads <c>\\</c> as one backslash.</summary>
    Python = 3,

    /// <summary>One of <see cref="Literal"/>'s and python-dotenv both, as a Python app with Docker Compose has.</summary>
    LiteralAndPython = 4,
}

/// <summary>Why a value has no form that the folder's readers take as it is.</summary>
public enum KeptEnvFormProblem
{
    /// <summary>It has one.</summary>
    None = 0,

    /// <summary>It holds <c>$</c> before a name, which some readers fill in; saying what reads the file settles most of these.</summary>
    Dollar = 1,

    /// <summary>It holds two backslashes together, or ends with one; saying what reads the file settles some of these.</summary>
    Backslash = 2,

    /// <summary>It holds a single quote together with a double quote, a backslash or a backtick.</summary>
    Quotes = 3,

    /// <summary>It holds a carriage return, as text with Windows line endings does.</summary>
    CarriageReturn = 4,

    /// <summary>It holds a NUL character or isn't valid text, which no <c>.env</c> can carry.</summary>
    NotText = 5,
}

/// <summary>How a value is written in a <c>.env</c> so that the programs reading it get exactly that value.</summary>
/// <remarks>
/// The rules are what the readers did with made-up values (<c>EnvReadersTests</c>, which runs the real ones): single quotes are read
/// alike by all of them but for <c>$NAME</c>, <c>\\</c> and a last <c>\</c>, and double quotes when nothing inside needs an escape. An
/// unquoted form that more readers would take is never written where a shell sourcing the file could run part of the value.
/// </remarks>
internal static class KeptEnvForm
{
    /// <summary>The value as written after the <c>=</c>.</summary>
    /// <param name="value">The value.</param>
    /// <param name="reader">What reads the file.</param>
    /// <param name="written">Its written form.</param>
    /// <param name="problem">Why it has none.</param>
    /// <returns>Whether it has a form.</returns>
    internal static bool TryWrite(string value, KeptEnvReader reader, [NotNullWhen(true)] out string? written, out KeptEnvFormProblem problem)
    {
        written = null;
        problem = Judge(value, reader);

        if (problem != KeptEnvFormProblem.None)
        {
            return false;
        }

        // Go's readers take a comment after an empty value as the value.
        if (value.Length > 0 && DotEnvWriter.IsSafeUnquoted(value))
        {
            written = value;
            return true;
        }

        var inside = reader switch
        {
            KeptEnvReader.Expanding when HoldsName(value) => value.Replace("$", "\\$", StringComparison.Ordinal),
            KeptEnvReader.Python => value.Replace("\\", "\\\\", StringComparison.Ordinal),
            _ => value,
        };
        var quote = value.Contains('\'', StringComparison.Ordinal) ? '"' : '\'';
        written = quote + inside + quote;
        return true;
    }

    /// <summary>What a reader gets from a line that keypaste reads as <paramref name="value"/>, where the two differ.</summary>
    internal static string ReadAs(string value, string written, KeptEnvReader reader) => reader switch
    {
        KeptEnvReader.Expanding => value.Replace("\\$", "$", StringComparison.Ordinal),
        KeptEnvReader.Python when written is ['\'', ..] => value.Replace("\\\\", "\\", StringComparison.Ordinal),
        _ => value,
    };

    private static KeptEnvFormProblem Judge(string value, KeptEnvReader reader)
    {
        if (value.Contains('\0', StringComparison.Ordinal) || DotEnvWriter.HasLoneSurrogate(value))
        {
            return KeptEnvFormProblem.NotText;
        }

        if (value.Contains('\r', StringComparison.Ordinal))
        {
            return KeptEnvFormProblem.CarriageReturn;
        }

        // A backtick or a backslash in double quotes is an escape or a command to one reader or another.
        var apostrophe = value.Contains('\'', StringComparison.Ordinal);

        if (apostrophe && value.AsSpan().ContainsAny('"', '\\', '`'))
        {
            return KeptEnvFormProblem.Quotes;
        }

        var dollars = HoldsName(value) && reader switch
        {
            KeptEnvReader.Literal => apostrophe,
            KeptEnvReader.Expanding => value.Contains("\\$", StringComparison.Ordinal),
            KeptEnvReader.Python => value.Contains("${", StringComparison.Ordinal),
            KeptEnvReader.LiteralAndPython => apostrophe || value.Contains("${", StringComparison.Ordinal),
            _ => true,
        };

        // In double quotes a shell and Ruby run $( ).
        if (dollars || (apostrophe && value.Contains("$(", StringComparison.Ordinal)))
        {
            return KeptEnvFormProblem.Dollar;
        }

        return reader != KeptEnvReader.Python && (value.EndsWith('\\', StringComparison.Ordinal)
                || (reader is KeptEnvReader.Any or KeptEnvReader.LiteralAndPython && value.Contains("\\\\", StringComparison.Ordinal)))
            ? KeptEnvFormProblem.Backslash
            : KeptEnvFormProblem.None;
    }

    /// <summary>Whether a <c>$</c> stands before what some reader takes as a variable's name.</summary>
    private static bool HoldsName(string value)
    {
        for (var i = 0; i + 1 < value.Length; i++)
        {
            if (value[i] == '$' && (char.IsAsciiLetterOrDigit(value[i + 1]) || value[i + 1] is '_' or '{'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The ways a person's own line writes a value that keypaste can write again exactly, by the letter each is kept as.</summary>
    private static readonly (char Kind, Func<string, string> Write)[] _own =
    [
        ('b', value => value),
        ('s', value => $"'{value}'"),
        ('d', value => $"\"{value}\""),
        ('k', value => $"`{value}`"),
        ('n', value => $"\"{value.Replace("\n", "\\n", StringComparison.Ordinal)}\""),
        ('q', value => $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)}\""),
        ('e', value => $"\"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal).Replace("\t", "\\t", StringComparison.Ordinal)}\""),
    ];

    /// <summary>The letter for how a line writes its value, or null when no letter writes it again exactly.</summary>
    internal static char? KindOf(string value, string written)
    {
        foreach (var (kind, write) in _own)
        {
            if (string.Equals(write(value), written, StringComparison.Ordinal))
            {
                return kind;
            }
        }

        return null;
    }

    /// <summary>The value written the way a letter from <see cref="KindOf"/> says.</summary>
    internal static string? WriteAs(char kind, string value) => _own.FirstOrDefault(own => own.Kind == kind).Write?.Invoke(value);
}
