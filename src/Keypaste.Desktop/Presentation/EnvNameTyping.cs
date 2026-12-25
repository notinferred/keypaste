using System.Text;

namespace Keypaste.Desktop.Presentation;

/// <summary>
/// What a variable's name, and a stage's, become as they are typed: a variable's letters in capitals, a space or a dash as
/// <c>_</c>, a leading digit after a <c>_</c>, and anything else left out, so whatever is typed is a name a shell can export
/// and nothing has to be refused.
/// </summary>
internal static class EnvNameTyping
{
    /// <summary>The longest name a field takes, as <see cref="Core.EnvConvention.IsEnvNamedField"/> allows.</summary>
    internal const int MostLength = 128;

    /// <summary>What a stage's name becomes as it is typed: lower case, a space or <c>_</c> as <c>-</c>, never a dash first, at most <see cref="Core.EnvProfileNames.MaximumLength"/> long.</summary>
    internal static string Stage(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);

        var stage = new StringBuilder(typed.Length);

        foreach (var c in typed)
        {
            if (char.IsAsciiLetter(c) || char.IsAsciiDigit(c))
            {
                stage.Append(char.ToLowerInvariant(c));
            }
            else if ((c is ' ' or '_' or '-') && stage.Length > 0)
            {
                stage.Append('-');
            }
        }

        return stage.Length > Core.EnvProfileNames.MaximumLength ? stage.ToString(0, Core.EnvProfileNames.MaximumLength) : stage.ToString();
    }

    /// <summary>For an import, keep rejected input visible so it cannot silently select a different stage.</summary>
    internal static string ReviewStage(string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);

        var stage = Stage(typed);
        return stage.Length == typed.Length ? stage : typed;
    }

    /// <summary>Normalizes a whole name.</summary>
    internal static string Normalize(string typed) => Inserted(string.Empty, 0, typed);

    /// <summary>What <paramref name="typed"/> becomes when it is typed at <paramref name="at"/> in <paramref name="name"/>, which is already normal.</summary>
    internal static string Inserted(string name, int at, string typed)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(typed);

        var inserted = new StringBuilder(typed.Length);

        foreach (var c in typed)
        {
            if (char.IsAsciiLetter(c))
            {
                inserted.Append(char.ToUpperInvariant(c));
            }
            else if (char.IsAsciiDigit(c) || c == '_')
            {
                inserted.Append(c);
            }
            else if (c is ' ' or '-')
            {
                inserted.Append('_');
            }
        }

        if (at == 0 && inserted.Length > 0 && char.IsAsciiDigit(inserted[0]))
        {
            inserted.Insert(0, '_');
        }

        var room = Math.Max(0, MostLength - name.Length);
        return inserted.Length > room ? inserted.ToString(0, room) : inserted.ToString();
    }
}
