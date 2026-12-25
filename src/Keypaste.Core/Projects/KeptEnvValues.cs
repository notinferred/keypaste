namespace Keypaste.Core.Projects;

/// <summary>A variable a folder's <c>.env</c> doesn't hold though its stage has it, and why, never with its value.</summary>
/// <param name="Name">The variable.</param>
/// <param name="Reason">What is wrong, in words, or how its value reads.</param>
public sealed record KeptEnvLeftOut(string Name, string Reason)
{
    /// <summary>Why no form suits its value, or <see cref="KeptEnvFormProblem.None"/> when keypaste gives it to no file.</summary>
    public KeptEnvFormProblem Form { get; init; }
}

/// <summary>What a folder's <c>.env</c> holds for one stage.</summary>
internal sealed class KeptEnvValues
{
    /// <summary>Why a one-time code isn't written.</summary>
    internal const string OneTimeCode = "is a one-time code, which changes every 30 seconds";

    /// <summary>Why a File variable isn't written.</summary>
    internal const string File = "is a file, which a .env can't hold";

    private KeptEnvValues(IReadOnlyList<KeptEnvValue> values, IReadOnlyList<KeptEnvLeftOut> leftOut, IReadOnlySet<string> missing)
    {
        Values = values;
        LeftOut = leftOut;
        Missing = missing;
        ByName = values.ToDictionary(value => value.Name, StringComparer.Ordinal);
    }

    /// <summary>The variables with a value to write, in ordinal order.</summary>
    internal IReadOnlyList<KeptEnvValue> Values { get; }

    /// <summary><see cref="Values"/> by name.</summary>
    internal IReadOnlyDictionary<string, KeptEnvValue> ByName { get; }

    /// <summary>The variables keypaste gives to no file, in ordinal order.</summary>
    internal IReadOnlyList<KeptEnvLeftOut> LeftOut { get; }

    /// <summary>The names another stage of the project has and this one doesn't, and those this one has without a value.</summary>
    internal IReadOnlySet<string> Missing { get; }

    /// <summary>Judges a stage's variables one at a time, so that one unusable variable leaves out itself alone.</summary>
    /// <param name="all">The vault read.</param>
    /// <param name="snapshot">What of it is this project's (<see cref="KeptEnvPlace.Own"/>).</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="now">What expiry is judged against.</param>
    /// <returns>What the file holds.</returns>
    internal static KeptEnvValues Of(EnvSnapshot all, EnvSnapshot snapshot, string project, string stage, DateTimeOffset now)
    {
        var members = Picked(snapshot, project, stage);
        snapshot = snapshot with { Entries = [.. snapshot.Entries.Select(WithPrivateKeys)] };
        var names = members.Select(member => member.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        List<KeptEnvValue> values = [];
        List<KeptEnvLeftOut> leftOut =
        [
            .. EnvResolution.Members(all, project, stage, out _, files: true).Select(member => member.Key).Distinct(StringComparer.Ordinal).Except(names, StringComparer.Ordinal)
                .Select(name => new KeptEnvLeftOut(name, "belongs to another project of the same name")),
        ];

        foreach (var name in names)
        {
            if (names.Find(other => !string.Equals(other, name, StringComparison.Ordinal) && string.Equals(other, name, StringComparison.OrdinalIgnoreCase)) is { } alike)
            {
                leftOut.Add(new KeptEnvLeftOut(name, $"differs only in case from {alike}"));
                continue;
            }

            var holders = members.FindAll(each => string.Equals(each.Key, name, StringComparison.Ordinal));
            var member = holders[0];
            var followed = member.Entry.References.GetValueOrDefault(member.Field);
            var type = followed?.Type ?? member.Entry.TypeOf(member.Field);

            // Several that differ and nobody picked from are refused below, whatever their types.
            if (holders.Count == 1 && (member.IsFile || FieldTypes.Of(type).Release == ReleaseForm.CurrentCode))
            {
                leftOut.Add(new KeptEnvLeftOut(name, member.IsFile ? File : OneTimeCode));
                continue;
            }

            if (followed is null && holders.Count == 1 && member.Value.Length == 0)
            {
                values.Add(new KeptEnvValue(name, string.Empty, IsSecret: false) { IsUnfilled = true });
                continue;
            }

            var resolved = EnvResolution.Resolve(snapshot, project, stage, [name], now);

            if (resolved.VariableOf(name) is { } variable && resolved.Outcome == EnvOutcome.Resolved)
            {
                values.Add(new KeptEnvValue(name, variable.Value, FieldTypes.Of(type).Group != FieldMenuGroup.CanBeShown && FieldTypeGuesser.ShowsSecret(name, variable.Value)) { IsPrivateKey = type == FieldType.PrivateKey });
                continue;
            }

            var reason = resolved.Problems.Count > 0 ? string.Join("; ", resolved.Problems.Select(problem => problem.Reason)) : resolved.Refusal;

            leftOut.Add(new KeptEnvLeftOut(name, reason));
        }

        var unfilled = values.Where(value => value.IsUnfilled || value.Value.Length == 0).Select(value => value.Name);
        var elsewhere = snapshot.Entries
            .Where(entry => !entry.IsInReservedGroup && entry.IsTaggedInto(project))
            .SelectMany(entry => entry.VariableFields(project).Select(field => field.Key).Concat(entry.VariableFiles(project).Select(file => file.Name)))
            .Except(names, StringComparer.Ordinal)
            .Except(leftOut.Select(each => each.Name), StringComparer.Ordinal);

        return new KeptEnvValues(values, leftOut, new SortedSet<string>(elsewhere.Concat(unfilled), StringComparer.Ordinal));
    }

    /// <summary>A stage's variables, each from the item that is used where several hold it.</summary>
    internal static List<EnvMember> Picked(EnvSnapshot snapshot, string project, string stage) =>
        EnvResolution.Settle(snapshot, project, stage, EnvResolution.Members(snapshot, project, stage, out _, files: true), [], []);

    /// <summary>The entry with its private keys as secrets, since this file alone holds them as they are, by every other rule for a value.</summary>
    private static EnvEntry WithPrivateKeys(EnvEntry entry) => entry with
    {
        FieldTypes = entry.FieldTypes.ToDictionary(each => each.Key, each => each.Value == FieldType.PrivateKey ? FieldType.Secret : each.Value, StringComparer.Ordinal),
        References = entry.References.ToDictionary(each => each.Key, each => each.Value.Type == FieldType.PrivateKey ? each.Value.As(FieldType.Secret) : each.Value, StringComparer.Ordinal),
    };
}

/// <summary>One variable's value for a folder's <c>.env</c>.</summary>
/// <param name="Name">The variable.</param>
/// <param name="Value">Its value, with a linked field followed.</param>
/// <param name="IsSecret">Whether it is seen to be a secret, so a comment holding it goes with it.</param>
internal sealed record KeptEnvValue(string Name, string Value, bool IsSecret)
{
    /// <summary>Whether its item has no value yet, so it is never written.</summary>
    internal bool IsUnfilled { get; init; }

    /// <summary>Whether it is a private key, which the person is told of once.</summary>
    internal bool IsPrivateKey { get; init; }

    /// <summary>Its name only, so a log line or a debugger never shows its value.</summary>
    public override string ToString() => Name;
}
