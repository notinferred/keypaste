using System.Text;

namespace Keypaste.Desktop.Presentation;

/// <summary>What an environment's name becomes as it is typed.</summary>
internal static class EnvNameTyping
{
    /// <summary>Lower case, a space or <c>_</c> as <c>-</c>, never a dash first, at most <see cref="Core.EnvProfileNames.MaximumLength"/> long.</summary>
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
}
