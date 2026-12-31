using System.Globalization;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Agents;

/// <summary>
/// The sentences' sections of a vault's rules file: each <c>[[vault]]</c> they were read in, each <c>[[stage]]</c> that is or was production,
/// what agents may do (<c>[[access]]</c>), see (<c>[[sight]]</c>), read (<c>[[reading]]</c>) and ask for in one request (<c>[[together]]</c>), the rest of a never's item
/// (<c>[[others]]</c>), a refusal held for several agents (<c>[[held]]</c>), a selection of places (<c>[[kept]]</c>), what an answer sets aside (<c>[[aside]]</c>), and the defaults the person replaced (<c>[[without]]</c>). The defaults themselves aren't written, since they are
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
    private const string _held = "held";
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
    private readonly Dictionary<string, AccessActions> _asks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _keptBy = new(StringComparer.Ordinal);
    private readonly List<SightSentence> _chosen = [];
    private readonly List<(string Id, AccessActions Actions, List<string> Agents)> _heldFor = [];
    private readonly List<SightSentence> _seen = [];
    private readonly Dictionary<string, int> _shown = new(StringComparer.Ordinal);
    private readonly HashSet<string> _named = new(StringComparer.Ordinal);
    private readonly List<EarlierSuggestion> _suggestions = [];
    private readonly List<ReadingSentence> _readings = [];
    private readonly Dictionary<string, ScopeKept> _keeps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<AccessPlace>> _places = new(StringComparer.Ordinal);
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
        || (format == AgentRulesFile.CurrentFormat ? section is _reading or _kept or _aside or _held : section is _suggest);

    /// <summary>Whether the settings fit, counting each shared refusal, project choice or answer split by action once.</summary>
    internal static bool Fits(AccessSentences sentences) => sentences.Count <= Maximum ||
        sentences.Count - HeldWith(sentences.Access).Count - AskingWith(sentences.Access).Count - ChosenWith(sentences.Seen).Count <= Maximum;

    // Write a scope and its project selection together, even when many agents have the same choice.
    private static Dictionary<string, SightSentence> ChosenWith(IReadOnlyList<SightSentence> seen)
    {
        var choices = seen.Where(sentence => sentence.Kept is not null).ToLookup(sentence => sentence.Id, StringComparer.Ordinal);
        Dictionary<string, SightSentence> paired = new(StringComparer.Ordinal);
        if (choices.Count != 0)
        {
            foreach (var scope in seen.Where(sentence => sentence is { IsDefault: false, Place.IsPartOfAVault: false, Sight: not Sight.Never }))
            {
                var id = scope.PartId("projects");
                if (choices[id].FirstOrDefault() is { Kept: { } kept } choice && choice == SightSentence.Choosing(id, scope.Who, scope.Place.Vault, kept.Places))
                {
                    paired.Add(scope.Id, choice);
                }
            }
        }

        return paired;
    }

    // When actions of a yes must ask, their shared place can be as long as the file permits.
    private static Dictionary<string, AccessSentence> AskingWith(IReadOnlyList<AccessSentence> access)
    {
        var asks = access.Where(sentence => sentence is { IsDefault: false, Answer: AccessRule.Ask }).ToLookup(sentence => sentence.Id, StringComparer.Ordinal);
        Dictionary<string, AccessSentence> split = new(StringComparer.Ordinal);
        if (asks.Count != 0)
        {
            foreach (var yes in access.Where(sentence => sentence is { IsDefault: false, Answer: AccessRule.Allow }))
            {
                if (asks[yes.PartId("ask")].FirstOrDefault() is { } ask && (ask.Actions & yes.Actions) == 0
                    && yes.AskingFor(ask.Actions) with { OtherFields = ask.OtherFields } == ask && yes.OtherFields.SequenceEqual(ask.OtherFields))
                {
                    split.Add(yes.Id, ask);
                }
            }
        }

        return split;
    }

    // Only an exact copy can be written with a shared refusal. Changing either leaves two independent settings.
    private static Dictionary<string, string> HeldWith(IReadOnlyList<AccessSentence> access)
    {
        var shared = access.Where(sentence => sentence is { IsDefault: false, Who.Kind: AskerKind.AllAgents, Answer: AccessRule.Block }).ToLookup(sentence => (sentence.Place, sentence.Kind));
        Dictionary<string, string> held = new(StringComparer.Ordinal);
        foreach (var own in access.Where(sentence => sentence is { IsDefault: false, Who.Kind: AskerKind.Agent, Answer: AccessRule.Block }))
        {
            foreach (var refusal in shared[(own.Place, own.Kind)])
            {
                if (refusal.HeldFor(own.Who, own.Actions) with { OtherFields = own.OtherFields } == own && refusal.OtherFields.SequenceEqual(own.OtherFields))
                {
                    held.Add(own.Id, refusal.Id);
                    break;
                }
            }
        }

        return held;
    }

    /// <summary>Writes the sentences' sections, none for the defaults alone.</summary>
    /// <exception cref="ArgumentException">A name is longer than a line may be.</exception>
    /// <param name="writer">Where they go.</param>
    /// <param name="sentences">The sentences.</param>
    /// <param name="suggestions">What an earlier file said of suggesting, for the text its seal covers.</param>
    /// <param name="format">The form whose text the seal covers.</param>
    internal static void Write(TomlWriter writer, AccessSentences sentences, IReadOnlyList<EarlierSuggestion> suggestions, int format)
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

        Dictionary<ScopeKept, string> choices = [];
        var held = format == AgentRulesFile.CurrentFormat ? HeldWith(sentences.Access) : new Dictionary<string, string>(StringComparer.Ordinal);
        var split = format == AgentRulesFile.CurrentFormat ? AskingWith(sentences.Access) : new Dictionary<string, AccessSentence>(StringComparer.Ordinal);
        var beside = split.Values.Select(ask => ask.Id).ToHashSet(StringComparer.Ordinal);

        foreach (var said in sentences.Access.Where(said => !defaults.Access.Contains(said) && !held.ContainsKey(said.Id) && !beside.Contains(said.Id)))
        {
            Who(Open(writer, _access, said.Id), said.Who);

            // Name the actions of each answer directly so a split setting still fits in a full file.
            if (said.Answer == AccessRule.Allow && (split.TryGetValue(said.Id, out var ask) || said.Kept is not null))
            {
                writer.Strings("allow", Actions(said.Actions));
                if (ask is not null)
                {
                    writer.Strings("ask", Actions(ask.Actions));
                }
            }
            else
            {
                writer.Strings("may", Actions(said.Actions)).Text("answer", Word(_answers, said.Answer));
            }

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

            Keeps(said.Kept);
            Statement(writer, said);

            Aside(writer, said.Id, said.SetsAside);
        }

        // One set of agents can hold many of the same refusals.
        foreach (var action in sentences.Access.Where(sentence => held.ContainsKey(sentence.Id)).GroupBy(sentence => sentence.Actions))
        {
            var also = action.GroupBy(sentence => held[sentence.Id], StringComparer.Ordinal)
                .GroupBy(group => group.Select(sentence => sentence.Who.Name!).ToHashSet(StringComparer.Ordinal), HashSet<string>.CreateSetComparer());
            foreach (var same in also)
            {
                foreach (var ids in same.Select(each => each.Key).Chunk(_namesPerSection))
                {
                    foreach (var agents in same.Key.Order(StringComparer.Ordinal).Chunk(_namesPerSection))
                    {
                        Open(writer, _held, ids[0]).Strings("also", ids[1..]).Strings("may", Actions(action.Key)).Strings("agents", agents);
                    }
                }
            }
        }

        var paired = ChosenWith(sentences.Seen);
        var chosen = paired.Values.Select(choice => choice.Id).ToHashSet(StringComparer.Ordinal);
        var scopes = sentences.Seen.Where(seen => !defaults.Seen.Contains(seen) && !chosen.Contains(seen.Id)).ToList();
        foreach (var seen in scopes)
        {
            Who(Open(writer, _sight, seen.Id), seen.Who).Text("sight", Word(_sights, seen.Sight));
            Keeps(paired.GetValueOrDefault(seen.Id)?.Kept, "projects");
            Keeps(seen.Kept);
            Statement(writer, seen);

            foreach (var same in seen.ProjectsOf.GroupBy(pair => pair.Value.ToHashSet(StringComparer.Ordinal), HashSet<string>.CreateSetComparer()))
            {
                foreach (var ids in same.Select(pair => pair.Key).Chunk(_namesPerSection))
                {
                    foreach (var projects in same.Key.Order(StringComparer.Ordinal).Chunk(_namesPerSection).DefaultIfEmpty([]))
                    {
                        Open(writer, _aside, seen.Id).Strings("ids", ids).Strings("projects", projects);
                    }
                }
            }
        }

        // Consecutive choices can be named together. Reading copies the places, so later edits of either scope are independent.
        var shown = scopes.Index().Where(each => each.Item is { Sight: Sight.Shown, Kept: null }).ToLookup(each => each.Item.Place, each => each.Index);
        foreach (var (kept, id) in choices)
        {
            Choice(kept, id);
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

        static string[] Actions(AccessActions actions) => [.. _actions.Where(each => actions.HasFlag(each.Action)).Select(each => each.Word)];

        // Several settings can keep the same choice. Each still owns it when the file is read back.
        void Keeps(ScopeKept? kept, string key = _kept)
        {
            if (kept is not null)
            {
                choices.TryAdd(kept, choices.Count.ToString(CultureInfo.InvariantCulture));
                writer.Text(key, choices[kept]);
            }
        }

        void Choice(ScopeKept kept, string id)
        {
            Open(writer, _kept, id).Strings("kinds", [.. kept.Kinds.Select(ItemKinds.Name), .. kept.HasPrivateKeys ? [Word(_outside, OutsideKind.PrivateKeys)] : (IEnumerable<string>)[]]);
            for (var at = 0; at < kept.Places.Count;)
            {
                var place = kept.Places[at];
                var part = Open(writer, _kept, id);
                var first = shown[place].FirstOrDefault(-1);
                var inProjects = first < 0 && place.Stages == StageKind.Any;
                if (inProjects)
                {
                    first = shown[place with { Stages = null }].FirstOrDefault(-1);
                }

                if (first < 0)
                {
                    PlaceOf(part, place);
                    at++;
                    continue;
                }

                var count = 1;
                while (at + count < kept.Places.Count && first + count < scopes.Count
                    && scopes[first + count] is { Sight: Sight.Shown, Kept: null } next && Shown(next.Place, inProjects) == kept.Places[at + count])
                {
                    count++;
                }

                part.Text(inProjects ? "in_projects" : "shown", scopes[first].Id).Number("places", count);
                at += count;
            }
        }
    }

    private static AccessPlace? Shown(AccessPlace place, bool inProjects) => !inProjects ? place
        : place is { Stages: null, Outside: null } ? place with { Stages = StageKind.Any } : null;

    /// <summary>Takes one section of a file.</summary>
    /// <param name="table">The section, which <see cref="Has"/> knows.</param>
    /// <param name="format">The form this file was written in.</param>
    /// <returns>Whether it reads.</returns>
    internal bool TryAdd(TomlTable table, int format)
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
            case _held:
                var agents = section.List("agents");
                section.Refuse(agents.Count == 0 || agents.Exists(name => !AgentNames.IsNamed(name)));
                var actions = Actions();
                _heldFor.Add((id, actions, agents));
                _heldFor.AddRange(section.List("also").Select(other => (other, actions, agents)));
                break;
            case _access:
                var kind = section.Text("type") is not { } token ? (RuledType?)null : RuledType.TryParse(token, out var type) ? type : section.Wrong<RuledType>();
                var given = format == AgentRulesFile.CurrentFormat && section.Has("allow");
                var answer = given ? AccessRule.Allow : section.OneOf("answer", _answers) ?? section.Wrong<AccessRule>();
                _said.Add(Completed(new AccessSentence(id, Asker(section), Actions(given ? "allow" : "may"), Place(section), kind, answer) { Picks = section.Has("picks") ? section.List("picks") : (IReadOnlyList<string>)[], EndsWithRunOf = section.Text(_endsWithRunOf) }, section));
                section.Refuse(_said[^1] is { EndsWithRunOf: { } agent } said && !(AgentNames.IsNamed(agent) && said is { Answer: AccessRule.Allow, Who.Kind: AskerKind.AllAgents }));
                if (_said[^1] is { Answer: AccessRule.Allow, Place.IsWide: true })
                {
                    Keeps(id);
                }

                if (given && section.Has("ask"))
                {
                    var yes = _said[^1];
                    var asked = Actions("ask");
                    section.Refuse(yes.IsDefault || (asked & yes.Actions) != 0);
                    section.Refuse(!_asks.TryAdd(id, asked));
                }
                break;
            case _sight:
                _seen.Add(Completed(new SightSentence(id, Asker(section), Place(section), section.OneOf("sight", _sights) ?? section.Wrong<Sight>()), section));
                var scope = _seen[^1];
                section.Refuse(scope.Place.InSight);
                if (scope is { Sight: Sight.Shown, Place.Stages: StageKind.Any })
                {
                    Keeps(id);
                }

                if (format == AgentRulesFile.CurrentFormat && scope is { IsDefault: false, Place.IsPartOfAVault: false, Sight: not Sight.Never } && section.Has("projects"))
                {
                    var choice = SightSentence.Choosing(scope.PartId("projects"), scope.Who, scope.Place.Vault, []);
                    _chosen.Add(choice);
                    section.Refuse(!_keptBy.TryAdd(choice.Id, section.Needed("projects")));
                }

                if (_seen[^1].Sight == Sight.Shown)
                {
                    section.Refuse(!_shown.TryAdd(id, _seen.Count - 1));
                }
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
            case _kept when section.Has("kinds"):
                var words = section.List("kinds");
                var privateKeys = Word(_outside, OutsideKind.PrivateKeys);
                section.Refuse(_keeps.ContainsKey(id) || words.Any(word => word != privateKeys && !ItemKinds.TryParse(word, out _)));
                _keeps[id] = new ScopeKept(_places[id] = [], [.. words.Where(word => word != privateKeys).Select(word => ItemKinds.TryParse(word, out var type) ? type : default)], words.Contains(privateKeys, StringComparer.Ordinal));
                break;
            case _kept when section.Has("shown") || section.Has("in_projects"):
                var inProjects = section.Has("in_projects");
                if (!_places.TryGetValue(id, out var keptPlaces) || !_shown.TryGetValue(section.Needed(inProjects ? "in_projects" : "shown"), out var first))
                {
                    return false;
                }

                var count = section.Number("places", 1, _seen.Count - first);
                for (var at = first; at < first + count; at++)
                {
                    if (_seen[at] is not { Sight: Sight.Shown } seen || Shown(seen.Place, inProjects) is not { IsPartOfAVault: true } part)
                    {
                        return false;
                    }

                    _named.Add(seen.Id);
                    keptPlaces.Add(part);
                }

                break;
            case _kept:
                section.Refuse(!_places.TryGetValue(id, out var held));
                var place = Place(section);
                section.Refuse(place is { InSight: true } or { IsPartOfAVault: false });
                held?.Add(place);
                break;
            default:
                _suggestions.Add(new EarlierSuggestion(id, Asker(section), section.Needed("when")));
                section.Refuse(!_whens.Contains(_suggestions[^1].When, StringComparer.Ordinal));
                break;
        }

        return section.IsRead;

        void Keeps(string owner)
        {
            if (format == AgentRulesFile.CurrentFormat && section.Text(_kept) is { } choice)
            {
                section.Refuse(!_keptBy.TryAdd(owner, choice));
            }
        }

        AccessActions Actions(string key = "may")
        {
            var actions = section.List(key).Select(word => _actions.FirstOrDefault(each => each.Word == word).Action).ToList();
            section.Refuse(actions.Count == 0 || actions.Contains(AccessActions.None));
            return actions.Aggregate(AccessActions.None, (one, other) => one | other);
        }
    }

    /// <summary>The sentences the sections said, over the defaults they didn't replace, or null where two have one ID or a section is about none that is there.</summary>
    internal AccessSentences? Read()
    {
        var defaults = AccessSentences.Defaults;
        if (_named.Overlaps(_keptBy.Keys) || !_keeps.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(_keptBy.Values))
        {
            return null;
        }

        List<AccessSentence> access = [.. defaults.Access.Where(sentence => !_replaced.Contains(sentence.Id)), .. _said.Select(With).SelectMany(Answers)];
        List<SightSentence> seen = [.. defaults.Seen.Where(sentence => !_replaced.Contains(sentence.Id)), .. _seen.Concat(_chosen).Select(With)
            .Select(sentence => _projectsOf.TryGetValue(sentence.Id, out var limits) ? sentence with { ProjectsOf = limits.ToDictionary(pair => pair.Key, pair => (IReadOnlySet<string>)pair.Value, StringComparer.Ordinal) } : sentence)];
        if (_heldFor.Count > 0)
        {
            var shared = access.Where(sentence => sentence is { IsDefault: false, Who.Kind: AskerKind.AllAgents, Answer: AccessRule.Block }).ToLookup(sentence => sentence.Id, StringComparer.Ordinal);
            foreach (var (id, actions, agents) in _heldFor)
            {
                if (shared[id].ToList() is not [var refusal])
                {
                    return null;
                }

                access.AddRange(agents.Select(agent => refusal.HeldFor(Access.Who.Agent(agent), actions)));
            }
        }

        List<string> ids = [.. access.Select(sentence => sentence.Id), .. seen.Select(sentence => sentence.Id), .. _suggestions.Select(sentence => sentence.Id), .. _readings.Select(sentence => sentence.Id), .. _togethers.Select(sentence => sentence.Id)];

        var count = _said.Count + _seen.Count + _suggestions.Count + _readings.Count + _togethers.Count;
        return count > Maximum
            || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count
            || _vaults.DistinctBy(known => known.Id, StringComparer.Ordinal).Count() != _vaults.Count
            || _otherFields.Keys.Except(_said.Select(sentence => sentence.Id).Concat(_seen.Select(sentence => sentence.Id)), StringComparer.Ordinal).Any()
            || seen.Any(sentence => sentence.Kept is { } choice && (choice.Kinds.Count > 0 || choice.HasPrivateKeys || choice.Places.Any(place => place.Project is null && place.Names is null && place.Stages is null or StageKind.None)))
            || _projectsOf.Keys.Except(_seen.Where(sentence => sentence is { Who.Kind: AskerKind.Agent, Place.IsPartOfAVault: false }).Select(sentence => sentence.Id), StringComparer.Ordinal).Any()
            || _asides.Keys.Except(_said.Select(sentence => sentence.Id).Concat(_readings.Select(sentence => sentence.Id)), StringComparer.Ordinal).Any()
            || _replaced.Except(defaults.Access.Select(sentence => sentence.Id).Concat(defaults.Seen.Select(sentence => sentence.Id)), StringComparer.Ordinal).Any()
            ? null
            : new AccessSentences(access, seen, [.. _readings.Select(sentence => _asides.TryGetValue(sentence.Id, out var aside) ? sentence with { SetsAside = aside } : sentence)]) { Together = _togethers, Vaults = _vaults, Stages = _stages };

        IEnumerable<AccessSentence> Answers(AccessSentence sentence)
        {
            yield return _asides.TryGetValue(sentence.Id, out var aside) ? sentence with { SetsAside = aside } : sentence;
            if (_asks.TryGetValue(sentence.Id, out var actions))
            {
                yield return sentence.AskingFor(actions);
            }
        }

        T With<T>(T sentence)
            where T : AccessStatement
        {
            var held = _keptBy.TryGetValue(sentence.Id, out var choice) ? sentence with { Kept = _keeps[choice] } : sentence;
            return _otherFields.TryGetValue(held.Id, out var others) ? held with { OtherFields = others } : held;
        }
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
