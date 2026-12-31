using System.Globalization;
using Keypaste.Infrastructure;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Agents;

/// <summary>
/// The sentences' sections of a vault's rules file: each <c>[[vault]]</c> they were read in, each <c>[[stage]]</c> that is or was production,
/// what agents may do (<c>[[access]]</c>), see (<c>[[sight]]</c>), suggest (<c>[[suggest]]</c>) and ask for in one request (<c>[[together]]</c>), the rest of a never's item
/// (<c>[[others]]</c>), and the defaults the person replaced (<c>[[without]]</c>). The defaults themselves aren't written, since they are
/// keypaste's, nor is a vault's path, which is read back empty.
/// </summary>
/// <remarks>
/// What a section doesn't know refuses the whole file, never the one sentence, so a never is not read as if it weren't there. A name the
/// file's strings can't hold is written with <c>%</c> and four hex digits for each such character.
/// </remarks>
internal sealed class AccessSentenceSections
{
    /// <summary>The most sentences the file keeps.</summary>
    internal const int Maximum = 1024;

    /// <summary>The most keys one section has.</summary>
    internal const int Keys = 24;

    private const string _vault = "vault";
    private const string _stage = "stage";
    private const string _access = "access";
    private const string _sight = "sight";
    private const string _suggest = "suggest";
    private const string _together = "together";
    private const string _others = "others";
    private const string _without = "without";
    private const string _id = "id";
    private const string _yes = "yes";
    private const string _most = "most";
    private const string _atLock = "lock";
    private const string _endsWithRunOf = "ends_with_run_of";

    // How many names one [[others]] holds, and their length together, so its line stays within a line's.
    private const int _namesPerSection = 28;
    private const int _namesLength = 4096;

    private static readonly (AccessActions Action, string Word)[] _actions =
    [
        (AccessActions.Read, "read"), (AccessActions.Commands, "commands"), (AccessActions.WebRequests, "web-requests"), (AccessActions.Make, "make"),
        (AccessActions.Save, "save"), (AccessActions.Edit, "edit"), (AccessActions.Replace, "replace"), (AccessActions.DeleteForever, "delete-forever"),
    ];

    private static readonly (AccessRule Value, string Word)[] _answers = [(AccessRule.Ask, "ask"), (AccessRule.Allow, "allow"), (AccessRule.Block, "block")];
    private static readonly (Sight Value, string Word)[] _sights = [(Sight.Unlisted, "unlisted"), (Sight.Shown, "shown"), (Sight.Never, "never")];
    private static readonly (SuggestWhen Value, string Word)[] _whens = [(SuggestWhen.BroughtUp, "brought-up"), (SuggestWhen.Anytime, "anytime"), (SuggestWhen.Never, "never")];
    private static readonly (StageKind Value, string Word)[] _stageKinds = [(StageKind.Any, "any"), (StageKind.Development, "development"), (StageKind.Production, "production"), (StageKind.None, "none")];

    private static readonly (FieldGroup Value, string Word)[] _groups =
    [
        (FieldGroup.Passwords, "passwords"), (FieldGroup.ProjectKeys, "project-keys"), (FieldGroup.CardFields, "card"), (FieldGroup.IdentityFields, "identity"), (FieldGroup.CustomFields, "custom"),
    ];

    private readonly List<KnownVault> _vaults = [];
    private readonly List<KnownStage> _stages = [];
    private readonly List<AccessSentence> _said = [];
    private readonly List<SightSentence> _seen = [];
    private readonly List<SuggestSentence> _suggestions = [];
    private readonly List<TogetherSentence> _togethers = [];
    private readonly HashSet<string> _replaced = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<RequestSubject>> _otherFields = new(StringComparer.Ordinal);

    /// <summary>Whether a section of the file is one of these.</summary>
    internal static bool Has(string section) => section is _vault or _stage or _access or _sight or _suggest or _together or _others or _without;

    /// <summary>Writes the sentences' sections, none for the defaults alone.</summary>
    /// <exception cref="ArgumentException">A name is longer than a line may be.</exception>
    internal static void Write(TomlWriter writer, AccessSentences sentences)
    {
        foreach (var known in sentences.Vaults)
        {
            Open(writer, _vault, known.Id).Text("key", known.Key).Text("root", known.Root);
        }

        foreach (var stage in sentences.Stages)
        {
            Open(writer, _stage, stage.Id).Text("production", stage.IsProduction ? _yes : "no");
        }

        var defaults = AccessSentences.Defaults;

        foreach (var replaced in defaults.Access.Cast<AccessStatement>().Except(sentences.Access).Concat(defaults.Seen.Cast<AccessStatement>().Except(sentences.Seen)))
        {
            Open(writer, _without, replaced.Id);
        }

        foreach (var said in sentences.Access.Where(said => !defaults.Access.Contains(said)))
        {
            Who(Open(writer, _access, said.Id), said.Who).Strings("may", [.. _actions.Where(each => said.Actions.HasFlag(each.Action)).Select(each => each.Word)]).Text("answer", Word(_answers, said.Answer));

            if (said.Kind is { } kind)
            {
                writer.Text("type", kind.Token);
            }

            if (said.Picks.Count > 0)
            {
                writer.Strings("picks", [.. said.Picks]);
            }

            if (said.EndsWithRunOf is { } agent)
            {
                writer.Text(_endsWithRunOf, agent);
            }

            Statement(writer, said);
        }

        foreach (var seen in sentences.Seen.Where(seen => !defaults.Seen.Contains(seen)))
        {
            Statement(Who(Open(writer, _sight, seen.Id), seen.Who).Text("sight", Word(_sights, seen.Sight)), seen);
        }

        foreach (var suggest in sentences.Suggestions)
        {
            Who(Open(writer, _suggest, suggest.Id), suggest.Who).Text("when", Word(_whens, suggest.When));
        }

        foreach (var together in sentences.Together)
        {
            Who(Open(writer, _together, together.Id), together.Who).Number(_most, together.Most);
        }
    }

    /// <summary>Takes one section of a file.</summary>
    /// <param name="table">The section, which <see cref="Has"/> knows.</param>
    /// <returns>Whether it reads.</returns>
    internal bool TryAdd(TomlTable table)
    {
        Section section = new(table);

        if (section.Text(_id) is not { Length: > 0 } id)
        {
            return false;
        }

        switch (table.Name)
        {
            case _vault:
                _vaults.Add(new KnownVault(id, section.Needed("key"), section.Needed("root"), Path: string.Empty));
                break;
            case _stage:
                _stages.Add(new KnownStage(id, section.OneOf("production", [(true, _yes), (false, "no")]) ?? section.Wrong<bool>()));
                break;
            case _without:
                _replaced.Add(id);
                break;
            case _others:
                Listed(id).AddRange(section.List("fields").Select(RequestSubject.Parse));
                break;
            case _access:
                var actions = section.List("may").Select(word => _actions.FirstOrDefault(each => each.Word == word).Action).ToList();
                var kind = section.Text("type") is not { } token ? (RuledType?)null : RuledType.TryParse(token, out var type) ? type : section.Wrong<RuledType>();
                _said.Add(Completed(new AccessSentence(id, Asker(section), actions.Aggregate(AccessActions.None, (one, other) => one | other), Place(section), kind, section.OneOf("answer", _answers) ?? section.Wrong<AccessRule>()) { Picks = section.Has("picks") ? section.List("picks") : (IReadOnlyList<string>)[], EndsWithRunOf = section.Text(_endsWithRunOf) }, section));
                section.Refuse(actions.Count == 0 || actions.Contains(AccessActions.None));
                section.Refuse(_said[^1] is { EndsWithRunOf: { } agent } said && !(AgentNames.IsNamed(agent) && said is { Answer: AccessRule.Allow, Who.Kind: AskerKind.AllAgents }));
                break;
            case _sight:
                _seen.Add(Completed(new SightSentence(id, Asker(section), Place(section), section.OneOf("sight", _sights) ?? section.Wrong<Sight>()), section));
                section.Refuse(_seen[^1].Place.InSight);
                break;
            case _together:
                _togethers.Add(new TogetherSentence(id, Asker(section), section.Number(_most, 1, SetRequestRules.MaximumFields)));
                section.Refuse(_togethers[^1].Who == Agents.Who.Terminals);
                break;
            default:
                _suggestions.Add(new SuggestSentence(id, Asker(section), section.OneOf("when", _whens) ?? section.Wrong<SuggestWhen>()));
                break;
        }

        return section.IsRead;
    }

    /// <summary>The sentences the sections said, over the defaults they didn't replace, or null where two have one ID or a section is about none that is there.</summary>
    internal AccessSentences? Read()
    {
        var defaults = AccessSentences.Defaults;
        List<AccessSentence> access = [.. defaults.Access.Where(sentence => !_replaced.Contains(sentence.Id)), .. _said.Select(With)];
        List<SightSentence> seen = [.. defaults.Seen.Where(sentence => !_replaced.Contains(sentence.Id)), .. _seen.Select(With)];
        List<string> ids = [.. access.Select(sentence => sentence.Id), .. seen.Select(sentence => sentence.Id), .. _suggestions.Select(sentence => sentence.Id), .. _togethers.Select(sentence => sentence.Id)];

        return _said.Count + _seen.Count + _suggestions.Count + _togethers.Count > Maximum
            || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count
            || _vaults.DistinctBy(known => known.Id, StringComparer.Ordinal).Count() != _vaults.Count
            || _otherFields.Keys.Except(_said.Select(sentence => sentence.Id).Concat(_seen.Select(sentence => sentence.Id)), StringComparer.Ordinal).Any()
            || _replaced.Except(defaults.Access.Select(sentence => sentence.Id).Concat(defaults.Seen.Select(sentence => sentence.Id)), StringComparer.Ordinal).Any()
            ? null
            : new AccessSentences(access, seen, _suggestions) { Together = _togethers, Vaults = _vaults, Stages = _stages };

        T With<T>(T sentence)
            where T : AccessStatement => _otherFields.TryGetValue(sentence.Id, out var others) ? sentence with { OtherFields = others } : sentence;
    }

    private List<RequestSubject> Listed(string id)
    {
        if (!_otherFields.TryGetValue(id, out var listed))
        {
            _otherFields.Add(id, listed = []);
        }

        return listed;
    }

    private static TomlWriter Open(TomlWriter writer, string section, string id) => writer.BlankLine().Table(section).Text(_id, id);

    private static TomlWriter Who(TomlWriter writer, Who who) =>
        who.Kind == AskerKind.Agent ? writer.Text("agent", who.Name!) : writer.Text("who", who.Kind == AskerKind.Terminals ? "terminals" : "all");

    private static Who Asker(Section section) => (section.Text("agent"), section.Text("who")) switch
    {
        ({ } name, null) when AgentNames.IsNamed(name) => Agents.Who.Agent(name),
        (null, "all") => Agents.Who.AllAgents,
        (null, "terminals") => Agents.Who.Terminals,
        _ => section.Wrong<Who>() ?? Agents.Who.AllAgents,
    };

    /// <summary>The place, when it ends and what else a statement holds.</summary>
    private static void Statement(TomlWriter writer, AccessStatement statement)
    {
        var place = statement.Place;
        (string Key, string? Text)[] parts =
        [
            ("vault", place.Vault),
            ("in_sight", place.InSight ? _yes : null),
            ("project", place.Project),
            ("stage", place.Stage),
            ("project_name", place.Names?.Project),
            ("stage_name", place.Names?.Stage),
            ("expected", place.Names?.IsExpected == true ? _yes : null),
            ("stages", place.Stages is { } stages ? Word(_stageKinds, stages) : null),
            ("folder", place.Folder),
            ("folder_name", place.FolderName),
            ("item", place.Item),
            ("field", place.Field?.Key),
            ("fields", place.Fields is { } group ? Word(_groups, group) : null),
            ("pattern", place.Pattern),
            ("default", statement.IsDefault ? _yes : null),
            ("ends", statement.End is not { } end ? null : end.Time is { } time ? time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) : _atLock),
            ("ended", statement.HasEnded ? _yes : null),
        ];

        foreach (var (key, text) in parts)
        {
            if (text is not null)
            {
                writer.Text(key, Escaped(text));
            }
        }

        for (var at = 0; at < statement.OtherFields.Count;)
        {
            List<string> names = [];
            var length = 0;

            for (; at < statement.OtherFields.Count && names.Count < _namesPerSection; at++)
            {
                var name = Escaped(statement.OtherFields[at].Key);
                length += name.Length + 4;

                if (names.Count > 0 && length > _namesLength)
                {
                    break;
                }

                names.Add(name);
            }

            Open(writer, _others, statement.Id).Strings("fields", names);
        }
    }

    private static AccessPlace Place(Section section)
    {
        var (project, stage, isExpected) = (section.Text("project_name"), section.Text("stage_name"), section.Is("expected"));
        section.Refuse(project is null && (stage is not null || isExpected));
        AccessPlace place = new()
        {
            Vault = section.Text("vault"),
            InSight = section.Is("in_sight"),
            Project = section.Text("project"),
            Stage = section.Text("stage"),
            Names = project is null ? null : new ProjectNames(project, stage) { IsExpected = isExpected },
            Stages = section.OneOf("stages", _stageKinds),
            Folder = section.Text("folder"),
            FolderName = section.Text("folder_name"),
            Item = section.Text("item"),
            Field = section.Text("field") is { } field ? RequestSubject.Parse(field) : null,
            Fields = section.OneOf("fields", _groups),
            Pattern = section.Text("pattern"),
        };
        section.Refuse(!place.IsWhole);
        return place;
    }

    private static T Completed<T>(T statement, Section section)
        where T : AccessStatement
    {
        AccessEnd? end = null;

        if (section.Text("ends") is { } ends)
        {
            end = ends == _atLock ? AccessEnd.AtLock
                : DateTimeOffset.TryParseExact(ends, "O", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? AccessEnd.At(time)
                : section.Wrong<AccessEnd>();
        }

        return statement with { IsDefault = section.Is("default"), End = end, HasEnded = section.Is("ended") };
    }

    private static string Word<T>((T Value, string Word)[] words, T value)
        where T : struct, Enum => words.First(each => EqualityComparer<T>.Default.Equals(each.Value, value)).Word;

    private static string Escaped(string text)
    {
        StringBuilder written = new(text.Length);

        for (var at = 0; at < text.Length; at++)
        {
            var c = text[at];

            if (char.IsHighSurrogate(c) && at + 1 < text.Length && char.IsLowSurrogate(text[at + 1]))
            {
                written.Append(c).Append(text[++at]);
            }
            else if (c is '"' or '\\' or '%' || char.IsControl(c) || char.IsSurrogate(c))
            {
                written.Append('%').Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            }
            else
            {
                written.Append(c);
            }
        }

        return written.ToString();
    }

    private static string? Unescaped(string written)
    {
        StringBuilder text = new(written.Length);

        for (var at = 0; at < written.Length; at++)
        {
            if (written[at] != '%')
            {
                text.Append(written[at]);
            }
            else if (at + 4 < written.Length && ushort.TryParse(written.AsSpan(at + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var c))
            {
                text.Append((char)c);
                at += 4;
            }
            else
            {
                return null;
            }
        }

        return text.ToString();
    }

    /// <summary>One section being read, which is read only when each of its keys was asked for and held what it may.</summary>
    private sealed class Section(TomlTable table)
    {
        private readonly HashSet<string> _asked = new(StringComparer.Ordinal);
        private bool _isWrong;

        internal bool IsRead => !_isWrong && table.Pairs.All(pair => _asked.Contains(pair.Key));

        internal void Refuse(bool isWrong) => _isWrong |= isWrong;

        internal T? Wrong<T>()
        {
            _isWrong = true;
            return default;
        }

        internal string? Text(string key)
        {
            _asked.Add(key);

            if (!table.TryGet(key, out var pair))
            {
                return null;
            }

            var text = pair.Value.Kind == TomlValueKind.Text ? Unescaped(pair.Value.Text) : null;
            Refuse(text is null);
            return text;
        }

        internal int Number(string key, int least, int most)
        {
            _asked.Add(key);

            if (table.TryGet(key, out var pair) && pair.Value.Kind == TomlValueKind.Number && pair.Value.Number >= least && pair.Value.Number <= most)
            {
                return pair.Value.Number;
            }

            return Wrong<int>();
        }

        internal string Needed(string key) => Text(key) ?? Wrong<string>() ?? string.Empty;

        internal bool Is(string key)
        {
            var text = Text(key);
            Refuse(text is not (null or _yes));
            return text is not null;
        }

        internal T? OneOf<T>(string key, (T Value, string Word)[] words)
            where T : struct
        {
            if (Text(key) is not { } text)
            {
                return null;
            }

            foreach (var (value, word) in words)
            {
                if (word == text)
                {
                    return value;
                }
            }

            Refuse(isWrong: true);
            return null;
        }

        internal bool Has(string key) => table.TryGet(key, out _);

        internal List<string> List(string key)
        {
            _asked.Add(key);

            if (!table.TryGet(key, out var pair) || pair.Value.Kind != TomlValueKind.Array)
            {
                Refuse(isWrong: true);
                return [];
            }

            List<string> texts = [.. pair.Value.Items.Select(Unescaped).OfType<string>()];
            Refuse(texts.Count != pair.Value.Items.Count);
            return texts;
        }
    }
}
