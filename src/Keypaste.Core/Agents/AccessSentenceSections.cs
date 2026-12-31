using System.Globalization;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Agents;

/// <summary>
/// The sentences' sections of a vault's rules file: each <c>[[vault]]</c> they were read in, each <c>[[stage]]</c> that is or was production,
/// what agents may do (<c>[[access]]</c>), see (<c>[[sight]]</c>), read (<c>[[reading]]</c>) and ask for in one request (<c>[[together]]</c>), the rest of a never's item
/// (<c>[[others]]</c>), what a wide yes was given for (<c>[[kept]]</c>), what an answer sets aside (<c>[[aside]]</c>), and the defaults the person replaced (<c>[[without]]</c>). The defaults themselves aren't written, since they are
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
    private const string _reading = "reading";
    private const string _kept = "kept";
    private const string _aside = "aside";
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
    private static readonly string[] _whens = ["brought-up", "anytime", "never"];
    private static readonly (OutsideKind Value, string Word)[] _outside = [(OutsideKind.Logins, "logins"), (OutsideKind.Notes, "notes"), (OutsideKind.Cards, "cards"), (OutsideKind.Others, "others"), (OutsideKind.PrivateKeys, "private-keys")];
    private static readonly (StageKind Value, string Word)[] _stageKinds = [(StageKind.Any, "any"), (StageKind.Development, "development"), (StageKind.Production, "production"), (StageKind.None, "none")];

    private static readonly (FieldGroup Value, string Word)[] _groups =
    [
        (FieldGroup.Passwords, "passwords"), (FieldGroup.ProjectKeys, "project-keys"), (FieldGroup.CardFields, "card"), (FieldGroup.IdentityFields, "identity"), (FieldGroup.CustomFields, "custom"),
    ];

    private readonly List<KnownVault> _vaults = [];
    private readonly List<KnownStage> _stages = [];
    private readonly List<AccessSentence> _said = [];
    private readonly List<SightSentence> _seen = [];
    private readonly List<EarlierSuggestion> _suggestions = [];
    private readonly List<ReadingSentence> _readings = [];
    private readonly Dictionary<string, ScopeKept> _keeps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _asides = new(StringComparer.Ordinal);
    private readonly List<TogetherSentence> _togethers = [];
    private readonly HashSet<string> _replaced = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<RequestSubject>> _otherFields = new(StringComparer.Ordinal);

    /// <summary>When an agent could suggest a setting, as a file of <see cref="Upgrades.AgentRulesUpgrade.SecondFormat"/> could say and nothing followed; its seal covers it.</summary>
    /// <param name="Id">Its ID.</param>
    /// <param name="Who">Who it was for.</param>
    /// <param name="When">The word for when.</param>
    internal sealed record EarlierSuggestion(string Id, Who Who, string When);

    /// <summary>What the file said of suggesting.</summary>
    internal IReadOnlyList<EarlierSuggestion> Suggestions => _suggestions;

    /// <summary>Whether a section of a file in a form is one of these.</summary>
    internal static bool Has(string section, int format) => section is _vault or _stage or _access or _sight or _together or _others or _without
        || (format == AgentRulesFile.CurrentFormat ? section is _reading or _kept or _aside : section is _suggest);

    /// <summary>Writes the sentences' sections, none for the defaults alone.</summary>
    /// <exception cref="ArgumentException">A name is longer than a line may be.</exception>
    /// <param name="writer">Where they go.</param>
    /// <param name="sentences">The sentences.</param>
    /// <param name="suggestions">What an earlier file said of suggesting, for the text its seal covers.</param>
    internal static void Write(TomlWriter writer, AccessSentences sentences, IReadOnlyList<EarlierSuggestion> suggestions)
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

            if (said.Kept is { } kept)
            {
                Open(writer, _kept, said.Id).Strings("kinds", [.. kept.Kinds.Select(ItemKinds.Name), .. kept.HasPrivateKeys ? [Word(_outside, OutsideKind.PrivateKeys)] : (IEnumerable<string>)[]]);

                foreach (var place in kept.Places)
                {
                    PlaceOf(Open(writer, _kept, said.Id), place);
                }
            }

            Aside(writer, said.Id, said.SetsAside);
        }

        foreach (var seen in sentences.Seen.Where(seen => !defaults.Seen.Contains(seen)))
        {
            Statement(Who(Open(writer, _sight, seen.Id), seen.Who).Text("sight", Word(_sights, seen.Sight)), seen);
        }

        foreach (var suggest in suggestions)
        {
            Who(Open(writer, _suggest, suggest.Id), suggest.Who).Text("when", suggest.When);
        }

        foreach (var reading in sentences.Reading)
        {
            Who(Open(writer, _reading, reading.Id), reading.Who).Text("on", reading.IsOn ? _yes : "no");
            Aside(writer, reading.Id, reading.SetsAside);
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
                section.Refuse(_togethers[^1].Who == Access.Who.Terminals);
                break;
            case _reading:
                _readings.Add(new ReadingSentence(id, Asker(section), section.OneOf("on", [(true, _yes), (false, "no")]) ?? section.Wrong<bool>()));
                section.Refuse(_readings[^1].Who == Access.Who.Terminals);
                break;
            case _aside:
                if (!_asides.TryGetValue(id, out var aside))
                {
                    _asides.Add(id, aside = []);
                }

                aside.AddRange(section.List("ids"));
                break;
            case _kept when section.Has("kinds"):
                var words = section.List("kinds");
                var privateKeys = Word(_outside, OutsideKind.PrivateKeys);
                section.Refuse(_keeps.ContainsKey(id) || words.Any(word => word != privateKeys && !ItemKinds.TryParse(word, out _)));
                _keeps[id] = new ScopeKept([], [.. words.Where(word => word != privateKeys).Select(word => ItemKinds.TryParse(word, out var type) ? type : default)], words.Contains(privateKeys, StringComparer.Ordinal));
                break;
            case _kept:
                section.Refuse(!_keeps.TryGetValue(id, out var held));
                var place = Place(section);
                section.Refuse(place is { InSight: true } or { IsPartOfAVault: false });
                _keeps[id] = new ScopeKept([.. held?.Places ?? [], place], held?.Kinds ?? [], held?.HasPrivateKeys == true);
                break;
            default:
                _suggestions.Add(new EarlierSuggestion(id, Asker(section), section.Needed("when")));
                section.Refuse(!_whens.Contains(_suggestions[^1].When, StringComparer.Ordinal));
                break;
        }

        return section.IsRead;
    }

    /// <summary>The sentences the sections said, over the defaults they didn't replace, or null where two have one ID or a section is about none that is there.</summary>
    internal AccessSentences? Read()
    {
        var defaults = AccessSentences.Defaults;
        List<AccessSentence> access = [.. defaults.Access.Where(sentence => !_replaced.Contains(sentence.Id)), .. _said.Select(With).Select(sentence => _keeps.TryGetValue(sentence.Id, out var kept) ? sentence with { Kept = kept } : sentence).Select(sentence => _asides.TryGetValue(sentence.Id, out var aside) ? sentence with { SetsAside = aside } : sentence)];
        List<SightSentence> seen = [.. defaults.Seen.Where(sentence => !_replaced.Contains(sentence.Id)), .. _seen.Select(With)];
        List<string> ids = [.. access.Select(sentence => sentence.Id), .. seen.Select(sentence => sentence.Id), .. _suggestions.Select(sentence => sentence.Id), .. _readings.Select(sentence => sentence.Id), .. _togethers.Select(sentence => sentence.Id)];

        return _said.Count + _seen.Count + _suggestions.Count + _readings.Count + _togethers.Count > Maximum
            || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count
            || _vaults.DistinctBy(known => known.Id, StringComparer.Ordinal).Count() != _vaults.Count
            || _otherFields.Keys.Except(_said.Select(sentence => sentence.Id).Concat(_seen.Select(sentence => sentence.Id)), StringComparer.Ordinal).Any()
            || _keeps.Keys.Except(_said.Where(sentence => sentence is { Answer: AccessRule.Allow, Place.IsWide: true }).Select(sentence => sentence.Id), StringComparer.Ordinal).Any()
            || _asides.Keys.Except(_said.Select(sentence => sentence.Id).Concat(_readings.Select(sentence => sentence.Id)), StringComparer.Ordinal).Any()
            || _replaced.Except(defaults.Access.Select(sentence => sentence.Id).Concat(defaults.Seen.Select(sentence => sentence.Id)), StringComparer.Ordinal).Any()
            ? null
            : new AccessSentences(access, seen, [.. _readings.Select(sentence => _asides.TryGetValue(sentence.Id, out var aside) ? sentence with { SetsAside = aside } : sentence)]) { Together = _togethers, Vaults = _vaults, Stages = _stages };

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

    private static void Aside(TomlWriter writer, string id, IReadOnlyList<string> ids)
    {
        foreach (var some in ids.Chunk(_namesPerSection))
        {
            Open(writer, _aside, id).Strings("ids", some);
        }
    }

    private static TomlWriter Open(TomlWriter writer, string section, string id) => writer.BlankLine().Table(section).Text(_id, id);

    private static TomlWriter Who(TomlWriter writer, Who who) =>
        who.Kind == AskerKind.Agent ? writer.Text("agent", who.Name!) : writer.Text("who", who.Kind == AskerKind.Terminals ? "terminals" : "all");

    private static Who Asker(Section section) => (section.Text("agent"), section.Text("who")) switch
    {
        ({ } name, null) when AgentNames.IsNamed(name) => Access.Who.Agent(name),
        (null, "all") => Access.Who.AllAgents,
        (null, "terminals") => Access.Who.Terminals,
        _ => section.Wrong<Who>() ?? Access.Who.AllAgents,
    };

    /// <summary>The place, when it ends and what else a statement holds.</summary>
    private static void Statement(TomlWriter writer, AccessStatement statement)
    {
        PlaceOf(writer, statement.Place);
        Texts(writer,
        [
            ("default", statement.IsDefault ? _yes : null),
            ("ends", statement.End is not { } end ? null : end.Time is { } time ? time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) : _atLock),
            ("ended", statement.HasEnded ? _yes : null),
        ]);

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

    private static void PlaceOf(TomlWriter writer, AccessPlace place) => Texts(writer,
        [
            ("vault", place.Vault),
            ("in_sight", place.InSight ? _yes : null),
            ("project", place.Project),
            ("stage", place.Stage),
            ("project_name", place.Names?.Project),
            ("stage_name", place.Names?.Stage),
            ("expected", place.Names?.IsExpected == true ? _yes : null),
            ("stages", place.Stages is { } stages ? Word(_stageKinds, stages) : null),
            ("outside", place.Outside is { } outside ? Word(_outside, outside) : null),
            ("folder", place.Folder),
            ("folder_name", place.FolderName),
            ("item", place.Item),
            ("field", place.Field?.Key),
            ("fields", place.Fields is { } group ? Word(_groups, group) : null),
            ("pattern", place.Pattern),
        ]);

    private static void Texts(TomlWriter writer, IEnumerable<(string Key, string? Text)> parts)
    {
        foreach (var (key, text) in parts)
        {
            if (text is not null)
            {
                writer.Text(key, Escaped(text));
            }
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
            Outside = section.OneOf("outside", _outside),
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
