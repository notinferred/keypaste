namespace Keypaste.Core.Launch;

/// <summary>
/// Builds the environment a child process is started with: everything the launching process
/// inherited, plus the project's variables on top, less the names it was left without.
/// </summary>
/// <remarks>
/// This is the code that decides which credential a program receives, so docs/development.md
/// attaches here more than anywhere else, and it is written to be asserted directly rather than
/// inferred from what a child printed.
/// </remarks>
public static class EnvironmentMerge
{
    /// <summary>
    /// How environment variable names are compared: case-insensitively on Windows, exactly
    /// everywhere else.
    /// </summary>
    /// <remarks>
    /// Named and tested rather than left to a <see cref="Dictionary{TKey,TValue}"/> default,
    /// because it is the difference between a vault's <c>Path</c> replacing the inherited
    /// <c>PATH</c> and quietly sitting beside it.
    /// </remarks>
    public static StringComparer Comparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The environment this process would hand a child, before any project is added.</summary>
    /// <returns>Every variable of this process, with <c>TMP</c> and <c>TEMP</c> as it started with them.</returns>
    /// <remarks>
    /// Filled by indexer rather than through the dictionary copy constructor: on Windows the
    /// comparer is case-insensitive, and a parent block that holds two names differing only in
    /// case would make the constructor throw on a duplicate key.
    /// </remarks>
    public static IReadOnlyDictionary<string, string> Inherited()
    {
        var values = new Dictionary<string, string>(Comparer);

        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && entry.Value is string value)
            {
                values[name] = value;
            }
        }

        // A child is the user's own program, so it gets the user's temporary directory - not the
        // private one saves were redirected into, which is deleted when this process exits.
        foreach (var (name, value) in ProcessTemporaryDirectory.OriginalTemporaryVariables)
        {
            if (value is null)
            {
                values.Remove(name);
            }
            else
            {
                values[name] = value;
            }
        }

        return values;
    }

    /// <summary>Merges <paramref name="variables"/> over <paramref name="parent"/>.</summary>
    /// <param name="parent">The environment the child would otherwise inherit.</param>
    /// <param name="variables">A set <see cref="EnvResolution"/> released whole, each File variable already the path it is served at (<see cref="ServedFiles.Over"/>).</param>
    /// <param name="leftOut">The names the child runs without, whichever side holds them.</param>
    /// <returns>The child's complete environment.</returns>
    /// <exception cref="ArgumentException">A File variable still holds its content, which never goes into an environment (law 4).</exception>
    public static IReadOnlyDictionary<string, string> Build(
        IReadOnlyDictionary<string, string> parent,
        IReadOnlyList<EnvVariable> variables,
        IReadOnlyList<string> leftOut)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(variables);
        ArgumentNullException.ThrowIfNull(leftOut);

        if (variables.FirstOrDefault(variable => variable.IsFile) is { } unserved)
        {
            throw new ArgumentException($"the file variable {unserved.Key} is not served", nameof(variables));
        }

        var result = new Dictionary<string, string>(parent, Comparer);

        foreach (var variable in variables)
        {
            // The project wins. That is the point of asking for it: a stale DATABASE_URL left in
            // your shell must not beat the one you deliberately stored. An empty value is a value.
            result[variable.Key] = variable.Value;
        }

        // Last, so a name reported as left out is absent even when the parent holds a value of its own under it.
        foreach (var name in leftOut)
        {
            result.Remove(name);
        }

        return result;
    }
}
