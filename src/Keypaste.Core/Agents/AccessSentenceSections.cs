using System.Globalization;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Agents;

/// <summary>
/// The sentences' sections of a vault's rules file: each <c>[[vault]]</c> they were read in, each <c>[[stage]]</c> that is or was production,
/// what agents may do (<c>[[access]]</c>), see (<c>[[sight]]</c>), read (<c>[[reading]]</c>) and ask for in one request (<c>[[together]]</c>), the rest of a never's item
/// (<c>[[others]]</c>), the rest of a scope or wide yes (<c>[[kept]]</c>), what an answer sets aside (<c>[[aside]]</c>), and the defaults the person replaced (<c>[[without]]</c>). The defaults themselves aren't written, since they are
/// keypaste's, nor is a vault's path, which is read back empty.
/// </summary>
/// <remarks>
/// What a section doesn't know refuses the whole file, never the one sentence, so a never is not read as if it weren't there. A name the
/// file's strings can't hold is written with <c>%</c> and four hex digits for each such character.
/// </remarks>
internal sealed class AccessSentenceSections(int format)
{
    /// <summary>The most settings the earlier form held.</summary>
    internal const int EarlierMaximum = 1024;

    /// <summary>A shared refusal can become one for each connected agent as well.</summary>
    internal const int Maximum = EarlierMaximum * (AgentRules.MaximumAgents + 1);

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

    // Keep each list within the limits for both the number of entries and the length of the line.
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

    private readonly Dictionary<string, Who> _agents = new(StringComparer.Ordinal);
    private readonly List<KnownVault> _vaults = [];
    private readonly List<KnownStage> _stages = [];
    private readonly List<AccessSentence> _said = [];
    private readonly List<SightSentence> _seen = [];
    private readonly List<EarlierSuggestion> _suggestions = [];
    private readonly List<ReadingSentence> _readings = [];
    private readonly Dictionary<string, (string? Vault, List<AccessPlace> Places)> _choices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _asides = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, HashSet<string>>> _projectsOf = new(StringComparer.Ordinal);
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

        foreach (var replaced in defaults.Access.Where(each => !sentences.Access.Contains(each)).Concat<AccessStatement>(defaults.Seen.Where(each => !sentences.Seen.Contains(each))))
        {
            Open(writer, _without, replaced.Id);
        }

        List<string> may = [];
        foreach (var said in sentences.Access.Where(said => !defaults.Access.Contains(said)))
        {
            may.Clear();
            foreach (var (action, word) in _actions)
            {
                if (said.Actions.HasFlag(action))
                {
                    may.Add(word);
                }
            }

            Who(Open(writer, _access, said.Id), said.Who).Strings("may", may).Text("answer", Word(_answers, said.Answer));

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

            if (said.Kept is { } kept)
            {
                writer.Strings("kinds", [.. kept.Kinds.Select(ItemKinds.Name), .. kept.HasPrivateKeys ? [Word(_outside, OutsideKind.PrivateKeys)] : (IEnumerable<string>)[]]);
            }

            Statement(writer, said, said.Kept?.Places);
            if (said.SetsAside.Count > 0)
            {
                Aside(writer, said.Id, said.SetsAside);
            }
        }

        foreach (var seen in sentences.Seen.Where(seen => !defaults.Seen.Contains(seen)))
        {
            Statement(Who(Open(writer, _sight, seen.Id), seen.Who).Text("sight", Word(_sights, seen.Sight)), seen, seen.Choices);
            foreach (var (yes, projects) in seen.ProjectsOf)
            {
                foreach (var some in Lines(projects.Order(StringComparer.Ordinal)).DefaultIfEmpty([]))
                {
                    Open(writer, _aside, seen.Id).Strings("ids", [yes]).Strings("projects", some);
                }
            }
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
                var actions = AccessActions.None;
                foreach (var word in section.List("may"))
                {
                    var action = _actions.FirstOrDefault(each => each.Word == word).Action;
                    section.Refuse(action == AccessActions.None);
                    actions |= action;
                }

                var kind = section.Text("type") is not { } token ? (RuledType?)null : RuledType.TryParse(token, out var type) ? type : section.Wrong<RuledType>();
                var said = Completed(new AccessSentence(id, Asker(section), actions, Place(section), kind, section.OneOf("answer", _answers) ?? section.Wrong<AccessRule>())
                {
                    Picks = section.Has("picks") ? section.List("picks") : (IReadOnlyList<string>)[],
                    EndsWithRunOf = section.Text(_endsWithRunOf),
                }, section);
                section.Refuse(actions == AccessActions.None || (said.EndsWithRunOf is { } agent && !(AgentNames.IsNamed(agent) && said is { Answer: AccessRule.Allow, Who.Kind: AskerKind.AllAgents })));
                if (format == AgentRulesFile.CurrentFormat && said is { Answer: AccessRule.Allow, Place.IsWide: true } && section.Has("kinds"))
                {
                    var words = section.List("kinds");
                    var privateKeys = Word(_outside, OutsideKind.PrivateKeys);
                    List<ItemKind> kinds = [];
                    foreach (var word in words.Where(word => word != privateKeys))
                    {
                        section.Refuse(!ItemKinds.TryParse(word, out var itemKind));
                        kinds.Add(itemKind);
                    }

                    said = said with { Kept = new ScopeKept(Choices(id, said.Place.Vault, section), kinds, words.Contains(privateKeys, StringComparer.Ordinal)) };
                }

                _said.Add(said);
                break;
            case _sight:
                var scope = Completed(new SightSentence(id, Asker(section), Place(section), section.OneOf("sight", _sights) ?? section.Wrong<Sight>()), section);
                section.Refuse(scope.Place.InSight);
                if (format == AgentRulesFile.CurrentFormat && scope is { IsDefault: false, Sight: not Sight.Never, Place.IsPartOfAVault: false })
                {
                    scope = scope with { Choices = Choices(id, scope.Place.Vault, section) };
                }

                _seen.Add(scope);
                break;
            case _together:
                _togethers.Add(new TogetherSentence(id, Asker(section), section.Number(_most, 1, SetRequestRules.MaximumFields)));
                section.Refuse(_togethers[^1].Who == Access.Who.Terminals);
                break;
            case _reading:
                _readings.Add(new ReadingSentence(id, Asker(section), section.OneOf("on", [(true, _yes), (false, "no")]) ?? section.Wrong<bool>()));
                section.Refuse(_readings[^1].Who == Access.Who.Terminals);
                break;
            case _aside when section.Has("projects"):
                if (!_projectsOf.TryGetValue(id, out var limits))
                {
                    _projectsOf.Add(id, limits = new(StringComparer.Ordinal));
                }

                var projects = section.List("projects");
                var yeses = section.List("ids");
                section.Refuse(yeses.Count == 0);
                foreach (var yes in yeses)
                {
                    if (!limits.TryGetValue(yes, out var chosen))
                    {
                        limits.Add(yes, chosen = new(StringComparer.OrdinalIgnoreCase));
                    }

                    chosen.UnionWith(projects);
                }
                break;
            case _aside:
                if (!_asides.TryGetValue(id, out var aside))
                {
                    _asides.Add(id, aside = []);
                }

                aside.AddRange(section.List("ids"));
                break;
            case _kept:
                if (!_choices.TryGetValue(id, out var choice))
                {
                    return false;
                }

                if (!AddLists(section, choice.Vault, choice.Places))
                {
                    var place = Place(section);
                    section.Refuse(place.InSight || !place.IsPartOfAVault);
                    choice.Places.Add(place);
                }

                break;
            default:
                _suggestions.Add(new EarlierSuggestion(id, Asker(section), section.Needed("when")));
                section.Refuse(!_whens.Contains(_suggestions[^1].When, StringComparer.Ordinal));
                break;
        }

        return section.IsRead;
    }

    private List<AccessPlace> Choices(string id, string? vault, Section section)
    {
        List<AccessPlace> places = [];
        section.Refuse(!_choices.TryAdd(id, (vault, places)));
        AddLists(section, vault, places);
        return places;
    }

    private static bool AddLists(Section section, string? vault, List<AccessPlace> places)
    {
        var before = places.Count;
        Add("projects", id => new AccessPlace { Vault = vault, Project = id });
        Add("folders", id => new AccessPlace { Vault = vault, Folder = id });
        Add("items", id => new AccessPlace { Vault = vault, Item = id });
        Add("folders_in_projects", id => new AccessPlace { Vault = vault, Folder = id, Stages = StageKind.Any });
        Add("items_in_projects", id => new AccessPlace { Vault = vault, Item = id, Stages = StageKind.Any });
        section.Refuse(places.Count > before && vault is null);
        return places.Count > before;

        void Add(string key, Func<string, AccessPlace> place)
        {
            if (section.Has(key))
            {
                places.AddRange(section.List(key).Select(place));
            }
        }
    }

    /// <summary>The sentences the sections said, over the defaults they didn't replace, or null where two have one ID or a section is about none that is there.</summary>
    internal AccessSentences? Read()
    {
        var defaults = AccessSentences.Defaults;
        List<AccessSentence> access = [.. defaults.Access.Where(sentence => !_replaced.Contains(sentence.Id)), .. _said.Select(With)
            .Select(sentence => _asides.TryGetValue(sentence.Id, out var aside) ? sentence with { SetsAside = aside } : sentence)];
        List<SightSentence> seen = [.. defaults.Seen.Where(sentence => !_replaced.Contains(sentence.Id)), .. _seen.Select(With)
            .Select(sentence => sentence.Choices.Count == 0 ? sentence with { Choices = [] } : sentence)
            .Select(sentence => _projectsOf.TryGetValue(sentence.Id, out var limits) ? sentence with { ProjectsOf = limits.ToDictionary(pair => pair.Key, pair => (IReadOnlySet<string>)pair.Value, StringComparer.Ordinal) } : sentence)];
        List<string> ids = [.. access.Select(sentence => sentence.Id), .. seen.Select(sentence => sentence.Id), .. _suggestions.Select(sentence => sentence.Id), .. _readings.Select(sentence => sentence.Id), .. _togethers.Select(sentence => sentence.Id)];

        return (format == AgentRulesFile.CurrentFormat ? ids.Count > Maximum : _said.Count + _seen.Count + _suggestions.Count + _togethers.Count > EarlierMaximum)
            || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count
            || _vaults.DistinctBy(known => known.Id, StringComparer.Ordinal).Count() != _vaults.Count
            || (_otherFields.Count > 0 && _otherFields.Keys.Except(_said.Select(sentence => sentence.Id).Concat(_seen.Select(sentence => sentence.Id)), StringComparer.Ordinal).Any())
            || _projectsOf.Keys.Except(_seen.Where(sentence => sentence is { Who.Kind: AskerKind.Agent, Place.IsPartOfAVault: false }).Select(sentence => sentence.Id), StringComparer.Ordinal).Any()
            || (_asides.Count > 0 && _asides.Keys.Except(_said.Select(sentence => sentence.Id).Concat(_readings.Select(sentence => sentence.Id)), StringComparer.Ordinal).Any())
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
        foreach (var some in Lines(ids))
        {
            Open(writer, _aside, id).Strings("ids", some);
        }
    }

    private static TomlWriter Open(TomlWriter writer, string section, string id) => writer.BlankLine().Table(section).Text(_id, id);

    private static TomlWriter Who(TomlWriter writer, Who who) =>
        who.Kind switch
        {
            AskerKind.Agent => writer.Text("agent", who.Name!),
            AskerKind.Terminals => writer.Text("who", "terminals"),
            AskerKind.Unnamed => writer.Text("who", "unnamed"),
            _ => writer.Text("who", "all"),
        };

    private Who Asker(Section section) => (section.Text("agent"), section.Text("who")) switch
    {
        ({ } name, null) when _agents.TryGetValue(name, out var agent) => agent,
        ({ } name, null) when AgentNames.IsNamed(name) => _agents[name] = Access.Who.Agent(name),
        (null, "all") => Access.Who.AllAgents,
        (null, "terminals") => Access.Who.Terminals,
        (null, "unnamed") when format == AgentRulesFile.CurrentFormat => Access.Who.Unnamed,
        _ => section.Wrong<Who>() ?? Access.Who.AllAgents,
    };

    /// <summary>The place, when it ends and what else a statement holds.</summary>
    private static void Statement(TomlWriter writer, AccessStatement statement, IReadOnlyList<AccessPlace>? choices)
    {
        PlaceOf(writer, statement.Place);
        Texts(writer,
        [
            ("default", statement.IsDefault ? _yes : null),
            ("ends", statement.End is not { } end ? null : end.Time is { } time ? time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) : _atLock),
            ("ended", statement.HasEnded ? _yes : null),
        ]);

        if (choices is { Count: > 0 })
        {
            WriteChoices(writer, statement, choices);
        }

        if (statement.OtherFields.Count > 0)
        {
            foreach (var fields in Lines(statement.OtherFields.Select(field => field.Key)))
            {
                Open(writer, _others, statement.Id).Strings("fields", fields);
            }
        }
    }

    private static IEnumerable<List<string>> Lines(IEnumerable<string> names)
    {
        List<string> line = [];
        var length = 0;
        foreach (var name in names.Select(Escaped))
        {
            if (line.Count == _namesPerSection || (line.Count > 0 && length + name.Length + 4 > _namesLength))
            {
                yield return line;
                line = [];
                length = 0;
            }

            line.Add(name);
            length += name.Length + 4;
        }

        if (line.Count > 0)
        {
            yield return line;
        }
    }

    // A place with a display name or more than one restriction needs its own fields.
    private static void WriteChoices(TomlWriter writer, AccessStatement statement, IReadOnlyList<AccessPlace> choices)
    {
        AccessPlace vault = new() { Vault = statement.Place.Vault };
        List<string> projects = [], folders = [], items = [], foldersInProjects = [], itemsInProjects = [];
        List<AccessPlace> other = [];
        foreach (var place in choices)
        {
            if (place.Project is { } project && place == vault with { Project = project })
            {
                projects.Add(project);
            }
            else if (place.Folder is { } folder && place == vault with { Folder = folder })
            {
                folders.Add(folder);
            }
            else if (place.Item is { } item && place == vault with { Item = item })
            {
                items.Add(item);
            }
            else if (place.Folder is { } within && place == vault with { Folder = within, Stages = StageKind.Any })
            {
                foldersInProjects.Add(within);
            }
            else if (place.Item is { } picked && place == vault with { Item = picked, Stages = StageKind.Any })
            {
                itemsInProjects.Add(picked);
            }
            else
            {
                other.Add(place);
            }
        }

        WriteList("projects", projects);
        WriteList("folders", folders);
        WriteList("items", items);
        foreach (var place in other)
        {
            PlaceOf(Open(writer, _kept, statement.Id), place);
        }

        if (other.Count > 0 && (foldersInProjects.Count > 0 || itemsInProjects.Count > 0))
        {
            Open(writer, _kept, statement.Id);
        }

        WriteList("folders_in_projects", foldersInProjects);
        WriteList("items_in_projects", itemsInProjects);

        void WriteList(string key, List<string> ids)
        {
            foreach (var (index, some) in Lines(ids).Index())
            {
                if (index > 0)
                {
                    Open(writer, _kept, statement.Id);
                }

                writer.Strings(key, some);
            }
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

    private static void Texts(TomlWriter writer, ReadOnlySpan<(string Key, string? Text)> parts)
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
        where T : struct, Enum
    {
        foreach (var (held, word) in words)
        {
            if (EqualityComparer<T>.Default.Equals(held, value))
            {
                return word;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(value));
    }

    private static string Escaped(string text)
    {
        var chars = text.AsSpan();
        if (!chars.ContainsAny('"', '\\', '%') && !chars.ContainsAnyInRange('\0', '\u001f')
            && !chars.ContainsAnyInRange('\u007f', '\u009f') && !chars.ContainsAnyInRange('\ud800', '\udfff'))
        {
            return text;
        }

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
        if (!written.Contains('%', StringComparison.Ordinal))
        {
            return written;
        }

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
        private readonly Dictionary<string, TomlValue> _unread = table.Pairs.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        private bool _isWrong;

        internal bool IsRead => !_isWrong && _unread.Count == 0;

        internal void Refuse(bool isWrong) => _isWrong |= isWrong;

        internal T? Wrong<T>()
        {
            _isWrong = true;
            return default;
        }

        internal string? Text(string key)
        {
            if (!_unread.Remove(key, out var value))
            {
                return null;
            }

            var text = value.Kind == TomlValueKind.Text ? Unescaped(value.Text) : null;
            Refuse(text is null);
            return text;
        }

        internal int Number(string key, int least, int most)
        {
            if (_unread.Remove(key, out var value) && value.Kind == TomlValueKind.Number && value.Number >= least && value.Number <= most)
            {
                return value.Number;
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

        internal bool Has(string key) => _unread.ContainsKey(key);

        internal List<string> List(string key)
        {
            if (!_unread.Remove(key, out var value) || value.Kind != TomlValueKind.Array)
            {
                Refuse(isWrong: true);
                return [];
            }

            List<string> texts = new(value.Items.Count);
            foreach (var item in value.Items)
            {
                texts.Add(Unescaped(item) ?? Wrong<string>() ?? string.Empty);
            }

            return texts;
        }
    }
}
