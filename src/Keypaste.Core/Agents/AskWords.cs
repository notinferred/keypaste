using System.Globalization;
using Keypaste.Core.Clients;
using Keypaste.Core.Launch;

namespace Keypaste.Core.Agents;

/// <summary>The quiet line that says who sees a new value, by its icon.</summary>
public enum AskHint
{
    /// <summary>There is none.</summary>
    None = 0,

    /// <summary>The agent isn't shown it.</summary>
    NotShown = 1,

    /// <summary>The agent sent it, so it knows it.</summary>
    SentByAgent = 2,

    /// <summary>A service issues it.</summary>
    IssuedBy = 3,
}

/// <summary>A fact behind Details, each whole.</summary>
/// <param name="Label">What it is, or the key it is about.</param>
/// <param name="Text">The fact.</param>
/// <param name="IsKey">Whether the label is a key's name.</param>
/// <param name="Note">What stands under the fact, such as why it isn't known, or nothing.</param>
public sealed record AskFact(string Label, IReadOnlyList<Word> Text, bool IsKey = false, string Note = "");

/// <summary>A row the person picks a key from.</summary>
/// <param name="Key">The key.</param>
/// <param name="Name">What it goes by.</param>
/// <param name="Place">Where it is.</param>
public sealed record AskRow(AskedKey Key, string Name, string Place);

/// <summary>What a request's card says before it is answered, made from the request alone.</summary>
/// <param name="Question">What it asks.</param>
/// <param name="Lines">What for, at most two lines.</param>
/// <param name="Hint">Who sees the value.</param>
/// <param name="HintText">The same in words.</param>
/// <param name="Reason">The agent's words, which nothing checks.</param>
/// <param name="Exposure">What a command does with its keys besides using them, or that nobody can tell, or nothing.</param>
/// <param name="Warning">What a command's keys change besides being used, or nothing.</param>
/// <param name="Facts">What is behind Details.</param>
/// <param name="Rows">The keys the person picks from; none for a request that says which it is about.</param>
/// <param name="IsCut">Whether the card leaves out an item, a field, a place or anything else a yes gives, so Details is open from the start.</param>
public sealed record AskWords(string Question, IReadOnlyList<IReadOnlyList<Word>> Lines, AskHint Hint, string HintText, string Reason, IReadOnlyList<Word> Exposure, IReadOnlyList<Word> Warning, IReadOnlyList<AskFact> Facts, IReadOnlyList<AskRow> Rows, bool IsCut)
{
    /// <summary>The most characters a line has room for in the monospace.</summary>
    internal const int LineLength = 42;

    // The most of a command that gives nothing away, and of the parts of one that do, which are cut only past any length a person reads on a card.
    private const int _commandLength = 40;
    private const int _mostRevealed = 160;
    private const int _leastBesideRevealed = 12;

    // The most characters of a line that wraps.
    private const int _wrappedLength = 64;
    private const int _agentLength = 24;
    private const int _projectLength = 24;
    private const int _environmentLength = 16;
    private const int _shortest = 12;

    // A name in the vault and the name a command gets it as, together.
    private const int _besideLength = 50;
    private const int _fieldLength = 16;

    // Two places in a question, which has two lines for all of it.
    private const int _bothLength = 62;
    private const int _shortProjectLength = 16;
    private const int _reasonLength = 2000;
    private const int _addressesLength = 32;
    private const string _noName = "An agent";

    // The most of a place on the row of one of several values of one key, which says when it was used too.
    private const int _rowPlaceLength = 14;

    /// <summary>What a request's card says.</summary>
    /// <param name="ask">The request.</param>
    /// <returns>The words.</returns>
    public static AskWords Of(AgentAsk ask)
    {
        ArgumentNullException.ThrowIfNull(ask);

        var agent = AgentInSentence(ask);
        var command = CommandOf(ask);
        var key = ask.Keys.Count > 0 ? ask.Keys[0] : new AskedKey(string.Empty, string.Empty, null, RequestSubject.OfField("password"), new RuledType(FieldType.Secret));
        var (hint, hintText) = HintOf(ask, agent);
        var (named, changed) = (ShownName.Of(ask.NameOf(key).Text), Changed(ask, key));
        IReadOnlyList<AskRow> rows = ask.IsPick ? RowsOf(ask) : [];

        Said said = ask.For switch
        {
            AskedFor.Command => Use(ask, key, command.Shown),
            AskedFor.Read when ask.Keys.Count > 1 => Several(ask, agent),
            AskedFor.Read => Single(ask, key, agent),
            AskedFor.Add or AskedFor.Save when ask.IsOverAKey => new($"Replace {named}?", [[new Word("in "), .. changed.Words], .. AddressLine(ask, key)], changed.LeavesOut || !ask.NameOf(key).SaysItem),
            AskedFor.Add => new($"Add {named}", [[new Word("to "), .. changed.Words]], changed.LeavesOut || !ask.NameOf(key).SaysItem),
            AskedFor.Save => new($"Save {named}?", [[new Word("to "), .. changed.Words]], changed.LeavesOut || !ask.NameOf(key).SaysItem),
            AskedFor.Trash => new("Move this item to Trash?", [[Name(key.Title, LineLength)], [new Word("in "), .. changed.Words]], changed.LeavesOut),
            AskedFor.DeleteForever => new("Delete this item forever?", [Beside(key.Title, " in ", changed.Words), [new Word("You can’t get it back.")]], changed.LeavesOut),
            AskedFor.Expire => new($"Mark {ShownName.Of(key.Title)} as expired{(ask.Expires is { } day ? $" on {day.ToString(day.Year == ask.At.Year ? "d MMMM" : "d MMMM yyyy", CultureInfo.InvariantCulture)}" : string.Empty)}?", [[new Word("in "), .. changed.Words]], changed.LeavesOut),
            AskedFor.PickToRead => new($"Which one should {agent} see?", [[new Word("Its "), FieldOf(key), new Word(" goes into the conversation.")]], ReadAlike(rows)),
            AskedFor.Pick => new("Which one should it use?", [], ReadAlike(rows)),
            AskedFor.MarkForUpdate => new($"Mark {ShownName.Of(key.Title)} as needing an update?", [[new Word("in "), .. changed.Words]], changed.LeavesOut),
            AskedFor.ClearForUpdate => new($"Mark {ShownName.Of(key.Title)} as not needing an update?", [[new Word("in "), .. changed.Words]], changed.LeavesOut),
            AskedFor.SwitchOn => SwitchOn(ask, agent),
            _ => throw new ArgumentException("Nobody is asked this.", nameof(ask)),
        };

        if (ask.HiddenKeyExists)
        {
            said = said with { Question = $"You already have {named}", Lines = [[new Word("in "), .. changed.Words]] };
        }

        var leavesOutAKey = LeavesOutAKey(ask, said);
        var isCut = leavesOutAKey || said.Lines.Take(1).Any(IsCutShort) || command.IsCut;
        return new AskWords(said.Question, said.Lines, hint, hintText, ShownReason(ask.Reason), ExposureOf(ask), WarningOf(ask), FactsOf(ask, command.Whole, said), rows, isCut);
    }

    /// <summary>What the agent that asks is called: its tool's name where keypaste knows the tool, as Agents says it, or the one it gave.</summary>
    /// <param name="ask">Its request.</param>
    /// <returns>The name as shown.</returns>
    public static string AgentName(AgentAsk ask)
    {
        ArgumentNullException.ThrowIfNull(ask);
        return ask.Tool is { } tool && McpClientCatalog.Find(tool) is { } client ? client.DisplayName : AgentName(ask.Agent);
    }

    /// <summary>The same inside a sentence, where an agent that gave no name is just an agent.</summary>
    /// <param name="ask">Its request.</param>
    /// <returns>The name as shown.</returns>
    public static string AgentInSentence(AgentAsk ask) => AgentName(ask) is var name && name == _noName ? "an agent" : name;

    /// <summary>What a connected agent is called: its tool's name where keypaste knows the tool, or its own.</summary>
    internal static string ToolName(string agent) => McpClientCatalog.Find(agent)?.DisplayName ?? AgentName(agent);

    /// <summary>What an agent is called by a name it gave itself, which is never taken for keypaste's.</summary>
    /// <param name="agent">The name.</param>
    /// <returns>The name as shown.</returns>
    internal static string AgentName(string agent) => string.IsNullOrWhiteSpace(agent) ? _noName : ShownName.OfAgent(agent, _agentLength);

    /// <summary>The place a request is about in a question, such as <c>shopfront dev</c>.</summary>
    internal static string AtText(AgentAsk ask) => ask.Places switch
    {
        [] => "your vault",
        [var one, var other] when Both(one, other, _projectLength, _environmentLength) is var both => both.Length <= _bothLength ? both : Both(one, other, _shortProjectLength, _shortest),
        [var at, ..] => $"{ShownName.Of(at.Project)} {ShownName.Of(at.Environment)}",
    };

    // Whether the item gives an address yet or not, what is said holds.
    private static IEnumerable<IReadOnlyList<Word>> AddressLine(AgentAsk ask, AskedKey key)
    {
        var signsIn = key.Field.Key == RequestSubject.OfField(Editing.SaveRequestRules.Password).Key;
        return ask.Address switch
        {
            AddressChange.Changes => [[new Word(signsIn ? "This changes how DATABASE_URL signs in." : "This changes where DATABASE_URL connects.")]],
            AddressChange.Joins => [[new Word(signsIn ? "This is how this database is signed in to." : "This is part of where this database connects.")]],
            _ => [],
        };
    }

    // What the two have in common is said once.
    private static string Both(AskedPlace one, AskedPlace other, int project, int environment)
    {
        var (first, second) = (ShownName.Of(one.Project, project), ShownName.Of(other.Project, project));
        var (at, otherAt) = (ShownName.Of(one.Environment, environment), ShownName.Of(other.Environment, environment));
        return one.ProjectId == other.ProjectId ? $"{first} {at} and {otherAt}"
            : one.Environment == other.Environment ? $"{first} and {second} {at}"
            : $"{first} {at} and {second} {otherAt}";
    }

    /// <summary>Names in a sentence, as many as the line has room for and then how many more, so a list is never cut without saying so.</summary>
    internal static IReadOnlyList<Word> Names(IReadOnlyList<string> names, int room, int most = ShownName.MaximumLength) =>
        Names([.. names.Select(name => (IReadOnlyList<Word>)[new Word(ShownName.Of(name, most), IsName: true)])], room);

    /// <summary>Names already in words, as many as there is room for.</summary>
    internal static IReadOnlyList<Word> Names(IReadOnlyList<IReadOnlyList<Word>> names, int room) => Listed(names, room).Words;

    private static Line Listed(IReadOnlyList<IReadOnlyList<Word>> all, int room)
    {
        var shown = 0;
        var length = 0;

        foreach (var each in all.Select(each => Length(each)))
        {
            if (shown == 3 || (shown > 0 && length + each > room - (all.Count > shown + 1 ? 11 : 4)))
            {
                break;
            }

            (shown, length) = (shown + 1, length + each + 2);
        }

        var more = all.Count - shown;
        List<Word> words = [];

        for (var index = 0; index < shown; index++)
        {
            if (index > 0)
            {
                words.Add(new Word(index == shown - 1 && more == 0 ? " and " : ", "));
            }

            words.AddRange(all[index]);
        }

        if (more > 0)
        {
            words.Add(new Word(string.Create(CultureInfo.InvariantCulture, $" and {more} more")));
        }

        return new(words, more > 0);
    }

    private static int Length(IEnumerable<Word> words) => words.Sum(word => word.Text.Length);

    private static Word Name(string name, int room = LineLength - 6) => new(ShownName.Cut(name.Length == 0 ? "nothing" : DisplayTextSanitizer.SanitizeLine(name), room), IsName: true);

    // The place ends the line, so a long name gives way to it and never pushes it out of sight.
    private static IReadOnlyList<Word> Beside(string name, string join, IReadOnlyList<Word> place) =>
        [Name(name, Math.Max(_shortest, _wrappedLength - join.Length - Length(place))), new Word(join), .. place];

    // What a request uses. The question names the environment of ordinary project keys; otherwise the place ends the line that names the keys.
    private static Said Use(AgentAsk ask, AskedKey key, IReadOnlyList<Word> command)
    {
        IReadOnlyList<Word> run = [new Word("To run "), .. command];

        if (IsOneFile(ask))
        {
            var file = One(ask, key, _wrappedLength - 5);
            return new("Use this file?", [run, [new Word("with "), .. file.Words]], file.LeavesOut);
        }

        if (ask.IsMixed)
        {
            return new(UseOf(ask, key), [run], LeavesOut: true);
        }

        var isRenamed = ask.Keys.Any(each => IsRenamed(ask, each));
        var names = Listed([.. ask.Keys.Select(each => Used(ask, each))], isRenamed ? _wrappedLength - 5 : _commandLength);
        var saysItems = (ask.Keys.Count == 1 && ask.Keys[0].Kind.NamedOnly) || ask.Keys.All(each => ask.NameOf(each).SaysItem);
        var line = SaysPlaces(ask) || ask.Keys.Count == 0 ? names : From(ask, names, 5);

        // The question may name two places, but only Details says which key is from which.
        return new(UseOf(ask, key), [run, [new Word("with "), .. line.Words]], line.LeavesOut || !saysItems || (ask.Keys.Count > 1 && !IsOnePlace(ask)));
    }

    private static Said Single(AgentAsk ask, AskedKey key, string agent)
    {
        var line = One(ask, key);
        return new($"Show {agent} this {(IsOneFile(ask) ? "file" : "value")}?", [line.Words, [new Word("It goes into the conversation.")]], line.LeavesOut);
    }

    private static Said Several(AgentAsk ask, string agent)
    {
        var line = From(ask, Listed([.. ask.Keys.Select(key => Called(ask.NameOf(key), ShownName.MaximumLength))], LineLength), 0);
        return new(string.Create(CultureInfo.InvariantCulture, $"Show {agent} these {ask.Keys.Count} values?"), [line.Words, [new Word("They go into the conversation.")]], line.LeavesOut || !ask.Keys.All(key => ask.NameOf(key).SaysItem));
    }

    // One place is said after the names while there is room for it whole; Details has it otherwise.
    private static Line From(AgentAsk ask, Line names, int before)
    {
        IReadOnlyList<Word> line = [.. names.Words, new Word(" from "), .. At(ask, ask.Keys[0])];
        return IsOnePlace(ask) && before + Length(line) <= _wrappedLength ? names with { Words = line } : names with { LeavesOut = true };
    }

    // One value with its place, and its item where that has another name and there is room for it.
    private static Line One(AgentAsk ask, AskedKey key, int room = _wrappedLength)
    {
        var (name, place) = (ask.NameOf(key), At(ask, key));
        IReadOnlyList<Word> whole = [.. Called(name, room), new Word(" from "), new Word(ShownName.Of(key.Title), IsName: true), new Word(" in "), .. place];
        return !name.SaysItem && Length(whole) <= room
            ? new(whole, false)
            : new([.. Called(name, Math.Max(_shortest, room - 6 - Length(place))), new Word(" from "), .. place], !name.SaysItem);
    }

    // A key by its name in the vault, and then by what the command gets it as where that is another.
    private static IReadOnlyList<Word> Used(AgentAsk ask, AskedKey key)
    {
        var name = ask.NameOf(key);

        if (!IsRenamed(ask, key))
        {
            return Called(name, ShownName.MaximumLength);
        }

        var given = ShownName.Of(key.Name, name.Field.Length > 0 ? _fieldLength : _projectLength);
        return [.. Called(name, _besideLength - given.Length), new Word(" as "), new Word(given, IsName: true)];
    }

    private static IReadOnlyList<Word> Called(VaultName name, int room)
    {
        if (name.Field.Length == 0)
        {
            return [Within(name.Name, room)];
        }

        var field = ShownName.Of(name.Field, _fieldLength);
        return [Within(name.Name, Math.Max(_shortest, room - field.Length - 1)), new Word(" "), new Word(field, IsName: !name.IsOwnWord)];
    }

    // Quotation marks around a name take room too.
    private static Word Within(string name, int room) => new(ShownName.Of(name, room) is var whole && whole.Length > room ? ShownName.Of(name, room - 2) : whole, IsName: true);

    // A file goes by its own name and not by that of the variable a command gets it in.
    private static bool IsRenamed(AgentAsk ask, AskedKey key) =>
        ask.For == AskedFor.Command && !key.Field.IsAttachment && !string.Equals(ask.NameOf(key).Text, key.Name, StringComparison.Ordinal);

    // A key that is released only by naming it is asked for by its own name, since its environment says nothing of it.
    private static string UseOf(AgentAsk ask, AskedKey key) => ask switch
    {
        { IsMixed: true } when ask.Keys.All(each => ask.PlaceOf(each) is not null) => ask.Places.DistinctBy(at => at.ProjectId, StringComparer.Ordinal).Count() is > 1 and var projects
            ? string.Create(CultureInfo.InvariantCulture, $"Use keys from {projects} projects?")
            : string.Create(CultureInfo.InvariantCulture, $"Use keys from {ask.Places.Count} environments?"),
        _ when SaysPlaces(ask) => $"Use your {AtText(ask)} keys?",
        { Keys.Count: 1 } => $"Use your {ShownName.Of(VaultName.OfItem(key).Text)}?",
        _ => string.Create(CultureInfo.InvariantCulture, $"Use these {ask.Keys.Count} keys?"),
    };

    private static bool SaysPlaces(AgentAsk ask) => ask is { Places.Count: > 0, IsMixed: false } && !ask.Keys.Any(key => key.Kind.NamedOnly);

    private static bool IsOnePlace(AgentAsk ask) => ask.Keys.Select(key => (ask.PlaceOf(key), ask.PlaceOf(key) is null ? key.SaidToBeIn : string.Empty)).Distinct().Count() == 1;

    private static bool IsOneFile(AgentAsk ask) => ask.Keys is [{ Field.IsAttachment: true }];

    private static bool IsOneKey(AgentAsk ask) => ask.Keys.Count > 1 && ask.Keys.All(key => string.Equals(key.Name, ask.Keys[0].Name, StringComparison.Ordinal));

    // What gives a value away is said before that another part can't be told, so nothing hides behind it.
    private static IReadOnlyList<Word> ExposureOf(AgentAsk ask)
    {
        var parts = ask.Exposure?.Parts ?? [];

        switch (parts.Where(Reveals).Select(part => part.Effect).DefaultIfEmpty(ask.Exposure?.Strictest ?? CommandEffect.Uses).Max())
        {
            case CommandEffect.Shows:
                return [new Word("This can show secrets in the conversation")];
            case CommandEffect.Copies:
                return [new Word("This can copy secrets to another place")];
            case CommandEffect.Sends:
                List<string> addresses = [.. parts.Where(part => part.Effect == CommandEffect.Sends).Select(part => part.Address ?? string.Empty).Distinct(StringComparer.OrdinalIgnoreCase)];
                return [new Word("This can send secrets to "), .. addresses.Contains(string.Empty) ? [new Word("another address")] : Names(addresses, _addressesLength, ShownName.WholeLength)];
            case CommandEffect.CantTell:
                return [new Word("keypaste can’t tell what this command does with it")];
            default:
                return [];
        }
    }

    private static bool Reveals(CommandPart part) => part.Effect is CommandEffect.Shows or CommandEffect.Copies or CommandEffect.Sends;

    // The command whole, and as its line has room for it: what is cut is never a part that gives a secret away.
    private static (IReadOnlyList<Word> Shown, IReadOnlyList<Word> Whole, bool IsCut) CommandOf(AgentAsk ask)
    {
        if (ask.For != AskedFor.Command)
        {
            return ([], [], false);
        }

        List<(string Text, bool Reveals)> runs = [];
        var at = 0;

        foreach (var (start, end) in (ask.Exposure?.Parts ?? []).Where(Reveals).Select(part => (Start: part.Range.Start.GetOffset(ask.What.Length), End: part.Range.End.GetOffset(ask.What.Length))).OrderBy(part => part.Start))
        {
            if (end <= at)
            {
                continue;
            }

            Add(at, Math.Max(at, start), reveals: false);
            Add(Math.Max(at, start), end, reveals: true);
            at = end;
        }

        Add(at, ask.What.Length, reveals: false);

        if (runs.Count == 0)
        {
            runs.Add(("nothing", false));
        }

        runs[0] = runs[0] with { Text = runs[0].Text.TrimStart() };
        runs[^1] = runs[^1] with { Text = runs[^1].Text.TrimEnd() };
        IReadOnlyList<Word> whole = [.. runs.Select(run => new Word(run.Text, IsName: true) { Reveals = run.Reveals })];

        if (Length(whole) <= _commandLength)
        {
            return (whole, whole, false);
        }

        var revealed = runs.Where(run => run.Reveals).Sum(run => run.Text.Length);

        if (revealed == 0)
        {
            return ([new Word(ShownName.Cut(whole[0].Text, _commandLength), IsName: true)], whole, true);
        }

        var room = Math.Max(_leastBesideRevealed, _commandLength - revealed);
        List<Word> shown = [];

        foreach (var (index, run) in runs.Index())
        {
            var others = runs.Skip(index + 1).Where(each => !each.Reveals).Sum(each => Math.Min(each.Text.Length, _shortest / 2));
            var text = run.Reveals ? ShownName.Cut(run.Text, _mostRevealed) : Around(run.Text, Math.Max(_shortest / 2, room - others), isBefore: index < runs.Count - 1);
            room -= run.Reveals ? 0 : text.Length;
            shown.Add(new Word(text, IsName: true) { Reveals = run.Reveals });
        }

        return (shown, whole, shown.Exists(word => word.Text.Contains('…', StringComparison.Ordinal)));

        void Add(int from, int to, bool reveals)
        {
            if (to > from)
            {
                var text = ask.What[from..to];
                var clean = DisplayTextSanitizer.SanitizeWhole(text).Replace('\n', ' ').Replace('\t', ' ').Trim();

                // The space beside a marked part is the command's own.
                runs.Add((clean.Length == 0 ? " " : $"{(char.IsWhiteSpace(text[0]) ? " " : string.Empty)}{clean}{(char.IsWhiteSpace(text[^1]) ? " " : string.Empty)}", reveals));
            }
        }
    }

    // Before a part that gives a secret away what joins the two stays, as in "npm run… && ".
    private static string Around(string text, int room, bool isBefore)
    {
        if (text.Length <= room)
        {
            return text;
        }

        var join = isBefore && text.TrimEnd().LastIndexOf(' ', StringComparison.Ordinal) is > 0 and var last && text.Length - last <= _shortest / 2 - 1 ? text[last..] : string.Empty;
        var cut = ShownName.Cut(text[..^join.Length], Math.Max(2, room - join.Length));
        return join.Length > 0 && cut.LastIndexOf(' ', StringComparison.Ordinal) is var word && word > cut.Length / 2 ? $"{cut[..word]}…{join}" : cut + join;
    }

    private static string Long(TimeSpan limit) =>
        limit.TotalSeconds % 60 == 0 && limit.TotalMinutes >= 1 ? Counted((int)limit.TotalMinutes, "minute") : Counted((int)Math.Ceiling(limit.TotalSeconds), "second");

    private static string Counted(int count, string one) => string.Create(CultureInfo.InvariantCulture, $"{count} {one}{(count == 1 ? string.Empty : "s")}");

    // Nothing says what the vault holds, so neither does this.
    private static Said SwitchOn(AgentAsk ask, string agent)
    {
        var kinds = KindsOff(ask);
        var question = $"Let it {WhatSwitchesLet(ask)}?";
        var reads = ask.SwitchesOff.Contains(ScopeKind.ReadValues);
        var then = reads ? "A value it reads goes into the conversation." : "It would search them by name and ask you.";

        if (kinds.Count == 0)
        {
            return new(question, [[new Word($"{SettingWords.Action(AccessActions.Read)} is off for {agent}.")], [new Word(then)]]);
        }

        List<string> off = [kinds[0], .. kinds.Skip(1).Select(kind => kind.ToLowerInvariant()), .. reads ? [SettingWords.Action(AccessActions.Read)] : (string[])[]];
        return new(question, [[new Word($"{All(off)} are off for {agent}.")], [new Word(then)]]);
    }

    /// <summary>What the switches a request needs would let its agent do, as <c>use logins</c> inside a sentence.</summary>
    /// <param name="ask">A request for switches that are off (<see cref="AgentAsk.SwitchesOff"/>).</param>
    /// <returns>The words.</returns>
    public static string WhatSwitchesLet(AgentAsk ask)
    {
        ArgumentNullException.ThrowIfNull(ask);
        var kinds = KindsOff(ask);
        return kinds.Count == 0 ? "read values" : $"{(ask.SwitchesOff.Contains(ScopeKind.ReadValues) ? "read values from" : "use")} {All([.. kinds.Select(kind => kind.ToLowerInvariant())])}";
    }

    private static List<string> KindsOff(AgentAsk ask) => [.. ask.SwitchesOff.Where(kind => kind != ScopeKind.ReadValues).Order().Select(kind => OutsideKinds.OfSwitch(kind) is { } outside ? SettingWords.Outside(outside) : "Project keys")];

    private static string All(List<string> names) => names.Count == 1 ? names[0] : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";

    private static IReadOnlyList<Word> WarningOf(AgentAsk ask)
    {
        List<string> changing = ask.For == AskedFor.Command ? [.. ask.Keys.Select(key => key.Name).Where(RunRequestRules.ChangesHowProgramsStart)] : [];
        return changing.Count == 0 ? [] : [.. Names(changing, LineLength), new Word(changing.Count == 1 ? " changes how programs start" : " change how programs start")];
    }

    private static IReadOnlyList<Word> At(AgentAsk ask, AskedKey key) => ask.PlaceOf(key) is { } at
        ? [new Word(ShownName.Of(at.Project, _projectLength), IsName: true), new Word($" {ShownName.Of(at.Environment, _environmentLength)}") { StaysWithName = true }]
        : Folder(key);

    private static IReadOnlyList<Word> Folder(AskedKey key) => [key.SaidToBeIn.Length > 0 ? new Word(ShownName.Of(key.SaidToBeIn), IsName: true) : new Word("your vault")];

    private static IReadOnlyList<AskedPlace> AllPlaces(AgentAsk ask, AskedKey key) => [.. new[] { ask.PlaceOf(key) }.OfType<AskedPlace>().Concat(key.Elsewhere).Distinct()];

    // Every environment an item is changed in, or how many where there is no room for them all.
    private static Line Changed(AgentAsk ask, AskedKey key)
    {
        var places = AllPlaces(ask, key);

        if (places.Count < 2)
        {
            return new(places is [var only] ? At(ask, key with { In = only }) : Folder(key), false);
        }

        List<Word> words = [];

        foreach (var (index, at) in places.Index())
        {
            words.AddRange(index == 0 ? [] : [new Word(index == places.Count - 1 ? " and " : ", ")]);
            words.AddRange(index > 0 && at.ProjectId == places[index - 1].ProjectId
                ? [new Word(ShownName.Of(at.Environment, _environmentLength))]
                : At(ask, key with { In = at }));
        }

        return Length(words) <= LineLength ? new(words, false) : new([new Word(string.Create(CultureInfo.InvariantCulture, $"{places.Count} environments"))], true);
    }

    private static IReadOnlyList<AskRow> RowsOf(AgentAsk ask) =>
        [.. ask.Keys.Select(key => new AskRow(key, ShownName.Of(VaultName.OfItem(key).Text), ShownName.Of(PlaceText(ask, key), IsOneKey(ask) ? _rowPlaceLength : ShownName.MaximumLength)))];

    // The value asked for, which every row has under the same name.
    private static Word FieldOf(AskedKey key) => key.Field switch
    {
        { IsAttachment: true } => new(ShownName.Of(key.Field.Name), IsName: true),
        { Name: "password" or "username" or "notes" } => new(key.Field.Name),
        { Name: "url" } => new("website"),
        { Name: CredentialFields.Totp } => new("one-time code"),
        _ => new(ShownName.Of(key.Field.Name), IsName: true),
    };

    // Where a row says a key is: its environment, or its folder where another row says the same of an item elsewhere and the folder is no other project's.
    private static string PlaceText(AgentAsk ask, AskedKey key) =>
        ask.PlaceOf(key) is { } at && (key.ProjectsNotOfWhere is not null || !ask.Keys.Any(other => IsNamedAs(ask, other, key) && other.Where != key.Where)) ? $"{at.Project} {at.Environment}" : FolderText(key.SaidToBeIn);

    private static string FolderText(string folder) => folder.Length > 0 ? folder : "your vault";

    // Whether two keys are of different items that one name and one environment would both say.
    private static bool IsNamedAs(AgentAsk ask, AskedKey key, AskedKey other) =>
        key.Item != other.Item && ask.PlaceOf(key) == ask.PlaceOf(other) && string.Equals(key.Title, other.Title, StringComparison.OrdinalIgnoreCase);

    // Whether an environment doesn't say which item a key is, so Details says its folder too.
    private static bool NeedsFolder(AgentAsk ask, AskedKey key) => ask.PlaceOf(key) is not null && (key.HasNamesakeThere || ask.Keys.Any(other => IsNamedAs(ask, other, key)));

    // Whether two rows could be taken for one another, or one leaves out part of what it says. One the card's width cuts is the window's to see.
    private static bool ReadAlike(IReadOnlyList<AskRow> rows) =>
        rows.DistinctBy(row => $"{row.Name}\n{row.Place}", StringComparer.OrdinalIgnoreCase).Count() < rows.Count
        || rows.DistinctBy(row => row.Key.Item, StringComparer.OrdinalIgnoreCase).Count() < rows.Count
        || rows.Any(row => IsCutShort([new Word(row.Name), new Word(row.Place)]));

    private static (AskHint, string) HintOf(AgentAsk ask, string agent) => ask switch
    {
        { HiddenKeyExists: true, For: AskedFor.Add } => (AskHint.NotShown, $"Hidden from {agent}"),
        { HiddenKeyExists: true } => (AskHint.NotShown, $"Hidden from {agent}, so it can’t replace it"),
        { For: AskedFor.Save } => (AskHint.SentByAgent, $"Sent by {agent}"),
        { For: AskedFor.Add, IsOverAKey: true } => (AskHint.NotShown, $"Not shown to {agent}"),
        { For: AskedFor.Add, IssuedBy: { } service } => (AskHint.IssuedBy, $"{ShownName.Of(service)} issues this one"),

        // Another environment's value may have been shown before, so nothing is promised of it.
        { For: AskedFor.Add, AlsoIn: not null } => (AskHint.None, string.Empty),
        { For: AskedFor.Add } => (AskHint.NotShown, $"Not shown to {agent}"),
        _ => (AskHint.None, string.Empty),
    };

    private static string ShownReason(string reason)
    {
        var line = DisplayTextSanitizer.SanitizeWhole(reason).Replace('\n', ' ').Replace('\t', ' ').Replace('“', '\'').Replace('”', '\'').Trim();
        return ShownName.Cut(line, _reasonLength);
    }

    // Whether the card leaves out a key a yes gives, or anything that says which it is.
    private static bool LeavesOutAKey(AgentAsk ask, Said said)
    {
        var shown = Names(said);
        var given = ask.For switch
        {
            AskedFor.Command => ask.Keys.SelectMany(key => IsRenamed(ask, key) ? ask.NameOf(key).Given.Append(key.Name) : ask.NameOf(key).Given),
            AskedFor.Read => ask.Keys.SelectMany(key => ask.NameOf(key).Given),
            AskedFor.Trash or AskedFor.DeleteForever => ask.Keys.Select(key => key.Title),
            _ => [],
        };
        return said.LeavesOut || given.Any(name => !shown.Contains(name)) || ask.Keys.Any(key => NeedsFolder(ask, key))
            || said.Question.Contains('…', StringComparison.Ordinal) || said.Lines.Skip(1).Any(IsCutShort)
            || (ask.For is AskedFor.Command or AskedFor.Read && ask.Keys.DistinctBy(key => ask.NameOf(key).Text, StringComparer.Ordinal).Count() < ask.Keys.Count);
    }

    private static HashSet<string> Names(Said said) => said.Lines.SelectMany(line => line).Where(word => word.IsName).Select(word => word.Text).ToHashSet(StringComparer.Ordinal);

    private static bool IsCutShort(IReadOnlyList<Word> line) => line.Any(word => word.Text.Contains('…', StringComparison.Ordinal));

    // A command's say all there is to it, whole, whatever its card says already.
    private static List<AskFact> FactsOf(AgentAsk ask, IReadOnlyList<Word> command, Said said)
    {
        List<AskFact> facts = [];
        var isPick = ask.IsPick;

        if (ask.For == AskedFor.Command)
        {
            facts.Add(new AskFact("Command", command));
            facts.AddRange(ask.Keys.Select(OfKey));
            Add("Folder", ask.Folder, isName: true);
            facts.Add(ask.TimeLimit is { } limit ? new AskFact("Time limit", [new Word($"Can run for up to {Long(limit)}")]) : new AskFact("Time limit", [new Word("Not known")], Note: "It runs an older keypaste"));
            MadeBy();
            return facts;
        }

        if (ask.For == AskedFor.SwitchOn)
        {
            MadeBy();
            return facts;
        }

        if (isPick)
        {
            facts.AddRange(ask.Keys.Select(OfRow));
            Add("Field", said.Lines.Any(IsCutShort) ? ask.Keys[0].Field.Name : string.Empty, isName: true);
        }
        else if (ask.Keys.Count > 1)
        {
            facts.AddRange(ask.Keys.Select(OfKey));
        }
        else
        {
            var key = ask.Keys is [var only] ? only : null;
            facts.AddRange((key is null || ask.For == AskedFor.Read ? ask.Places : AllPlaces(ask, key)).Select(at => new AskFact("Project", At(at))));
            var needsFolder = key is not null && NeedsFolder(ask, key);
            Add("Project", facts.Count == 0 ? key?.ProjectsNotOfWhere ?? string.Empty : string.Empty, isName: true);
            Add("Kept in", key is null ? string.Empty : needsFolder ? FolderText(key.Where) : facts.Count == 0 ? key.Where : string.Empty, isName: key?.Where.Length > 0);
        }

        if (!isPick && ask.Keys is [var one])
        {
            var name = ask.NameOf(one).Text;
            var isWhole = ask.For is AskedFor.Trash or AskedFor.DeleteForever or AskedFor.Expire or AskedFor.MarkForUpdate or AskedFor.ClearForUpdate;
            var isSame = string.Equals(name, one.Title, StringComparison.Ordinal);
            Add("Key", isWhole && !isSame ? string.Empty : name, isName: true);
            Add("Item", isSame ? string.Empty : one.Title, isName: false);
        }

        MadeBy();
        return facts;

        void MadeBy() => facts.Add(new AskFact("Made by", [new Word(ask.Maker.Check == MakerCheck.Matches ? ask.Maker.Name : "Not known")]));

        static string Line(string text) => DisplayTextSanitizer.SanitizeWhole(text).Replace('\n', ' ').Replace('\t', ' ');

        static IReadOnlyList<Word> At(AskedPlace at) => [new Word(Line(at.Project), IsName: true), new Word($" {Line(at.Environment)}")];

        static Word Kept(string folder) => new(Line(FolderText(folder)), IsName: folder.Length > 0);

        static IReadOnlyList<Word> Whole(AgentAsk ask, AskedKey key) =>
            ask.PlaceOf(key) is not { } at ? [Kept(key.SaidToBeIn)] : NeedsFolder(ask, key) ? [.. At(at), new Word(" · "), Kept(key.Where)] : At(at);

        // Two that are called the same in one folder differ only by when they were used.
        AskFact OfRow(AskedKey key)
        {
            var isAlike = ask.Keys.Count(other => string.Equals(Said(other), Said(key), StringComparison.OrdinalIgnoreCase)) > 1;
            return new(Line(VaultName.OfItem(key).Text), [.. Whole(ask, key), .. isAlike ? [new Word($" · {SettingWords.Used(key.LastUsed, ask.At)}")] : (IEnumerable<Word>)[]], IsKey: true);

            string Said(AskedKey each) => $"{VaultName.OfItem(each).Text}\n{Word.Join(Whole(ask, each))}";
        }

        AskFact OfKey(AskedKey key)
        {
            var name = ask.NameOf(key);
            List<Word> text = name.SaysItem ? [] : [new Word(Line(key.Title), IsName: true), new Word(" in ")];
            text.AddRange(Whole(ask, key));
            text.AddRange(IsRenamed(ask, key) ? [new Word(" as "), new Word(Line(key.Name), IsName: true)] : []);
            return new(Line(name.Text), text, IsKey: true);
        }

        void Add(string label, string text, bool isName)
        {
            if (text.Length > 0)
            {
                facts.Add(new AskFact(label, [new Word(string.Join('\n', text.Split('\n').Select(Line)), isName)]));
            }
        }
    }

    private sealed record Said(string Question, IReadOnlyList<IReadOnlyList<Word>> Lines, bool LeavesOut = false);

    // Words, and whether they leave out part of what they are about.
    private sealed record Line(IReadOnlyList<Word> Words, bool LeavesOut);
}
