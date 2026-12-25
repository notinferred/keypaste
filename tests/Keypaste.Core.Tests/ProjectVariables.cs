namespace Keypaste.Core.Tests;

/// <summary>
/// Writes a project's variables for tests that need a project as their fixture: one item per stage, <see cref="Home"/>, tagged into
/// it and holding each new variable as a protected field, as a person or another KeePass app may keep several variables on one item.
/// It is titled as no home item keypaste 1.0.2 made, <c>.env</c> or <c>.env.&lt;stage&gt;</c>, which the vault upgrade splits.
/// </summary>
/// <remarks>
/// keypaste itself gives each new variable an item of its own (<see cref="EnvStore"/>); a fixture keeps a stage's variables together so a
/// test can expire, recycle or edit them as one item.
/// </remarks>
internal static class ProjectVariables
{
    /// <summary>Adds or replaces a variable of a project's <c>dev</c> environment. The caller saves.</summary>
    internal static void Set(Vault vault, string project, string key, string value) =>
        Set(vault, project, EnvProfileNames.Default, key, value);

    /// <summary>Replaces a variable of one environment where it lives, or adds it to the stage's <see cref="Home"/>. The caller saves.</summary>
    internal static void Set(Vault vault, string project, string environment, string key, string value)
    {
        var store = new EnvStore(vault);

        if (EnvResolution.List(vault, project, environment).Variables.Any(variable => string.Equals(variable.Key, key, StringComparison.Ordinal)))
        {
            if (store.Set(project, environment, key, value).Refusal is { } refusal)
            {
                throw new InvalidOperationException(refusal);
            }

            return;
        }

        var home = Home(project, environment);

        if (!ProjectTag.TryFor(project, environment, out var tag, out var invalid))
        {
            throw new InvalidOperationException(invalid);
        }

        if (vault.Find(home) is null)
        {
            vault.CreateVariableItem(home, tag, new FieldWrite(key, value, Protect: true));
        }
        else if (!vault.SetFields(home, [new FieldWrite(key, value, Protect: true)]))
        {
            throw new InvalidOperationException($"{home} could not be written");
        }
    }

    /// <summary>
    /// Adds an item of the stage's <see cref="Home"/>'s name beside it, tagged into the stage and holding one variable, as another KeePass
    /// app's duplicate leaves two items of one name in a group. The caller saves.
    /// </summary>
    /// <returns>The added item, by its UUID.</returns>
    internal static EntryName AddTwin(Vault vault, string project, string environment, string key, string value)
    {
        var home = Home(project, environment);
        var held = vault.ReadEntries().Select(entry => entry.Uuid).ToHashSet(StringComparer.Ordinal);
        vault.AddEntry(new VaultEntry { GroupPath = home.GroupPath, Title = home.Title });
        var twin = home with { Uuid = vault.ReadEntries().Single(entry => !held.Contains(entry.Uuid)).Uuid };

        if (!ProjectTag.TryFor(project, environment, out var tag, out var invalid) || !vault.SetFields(twin, [new FieldWrite(key, value, Protect: true)]) || !vault.AddTag(twin, tag))
        {
            throw new InvalidOperationException($"{twin} could not be written {invalid}");
        }

        return twin;
    }

    /// <summary>The item a fixture keeps a stage's variables on: <c>env/&lt;project&gt;/variables</c>, or <c>variables &lt;stage&gt;</c> for another stage.</summary>
    internal static EntryName Home(string project, string environment = EnvProfileNames.Default) =>
        new(EnvConvention.GroupPath(project), string.Equals(environment, EnvProfileNames.Default, StringComparison.Ordinal) ? "variables" : "variables " + environment);
}
