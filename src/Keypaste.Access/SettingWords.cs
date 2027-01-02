using System.Globalization;

namespace Keypaste.Access;

/// <summary>A sentence about access as a person reads it. A card, an agent's page and Activity all take their words from here, so each says the same of one sentence.</summary>
public static class SettingWords
{
    /// <summary>The name of an action, as a row is headed.</summary>
    /// <param name="action">The action.</param>
    /// <returns>The name.</returns>
    public static string Action(AccessActions action) => action switch
    {
        AccessActions.Read => "Read values",
        AccessActions.Use or AccessActions.Commands or AccessActions.WebRequests => "Use",
        AccessActions.Make => "Make new secrets",
        AccessActions.Save => "Save keys it was given",
        AccessActions.Edit => "Move to Trash",
        AccessActions.Replace => "Replace secrets",
        AccessActions.DeleteForever => "Delete forever",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "a row is about one action"),
    };

    /// <summary>The name of a kind of value a yes must name, as a row is headed.</summary>
    public const string PrivateKeys = "Private keys and passkeys";

    /// <summary>An answer in words.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>The words.</returns>
    public static string Answer(AccessRule answer) => answer switch
    {
        AccessRule.Allow => "Without asking",
        AccessRule.Block => "Never",
        _ => "Asks",
    };

    /// <summary>The setting that decided a request, after who set it, such as <c>set Read values to Never for this item's project</c>. It names no place, which the agent told of it may not see.</summary>
    /// <param name="decided">A decision a sentence of the person's made.</param>
    /// <returns>The words.</returns>
    internal static string Decided(DecidedRule decided)
    {
        var said = decided.Said ?? throw new ArgumentException("no sentence decided it", nameof(decided));
        var row = said switch
        {
            AccessSentence { Kind: { NamedOnly: true } } => PrivateKeys,
            AccessSentence { Actions: var actions } => Rows(actions),
            _ => "Scope",
        };

        return $"set {row} to {Answer(PlacedSentence.AnswerOf(said))} for {(said.Who.Kind switch { AskerKind.AllAgents => "all agents", AskerKind.Unnamed => "every tool with no name", _ => "this agent" })}, for {(decided.FilledIn is { } filled && said.Place.Field == filled ? $"{filled.Name}, which this value fills in" : About(said.Place, decided.Asked))}";
    }

    // Rows that say one thing of several actions, such as Use, are named once.
    private static string Rows(AccessActions actions) =>
        string.Join(", ", Enum.GetValues<AccessActions>().Where(action => System.Numerics.BitOperations.IsPow2((int)action) && (actions & action) != 0).Select(Action).Distinct(StringComparer.Ordinal));

    private static string About(AccessPlace place, RequestSubject? asked) => place switch
    {
        { Field: { } field } when field != asked => "a field of this item that this one may have been called before",
        { Field: not null } => "this field",
        { Item: not null } => "this item",
        { Fields: { } fields } => Fields(fields).ToLowerInvariant(),
        { Stage: not null } or { Names.Stage: not null } => "this item's environment",
        { Project: not null } or { Names: not null } => "this item's project",
        { Stages: StageKind.Production } => "production",
        { Stages: StageKind.Development } => "development",
        { Stages: StageKind.Any } => "every project",
        { Stages: StageKind.None } => "what is in no project",
        { Folder: not null } => "a folder this item is in",
        { Outside: { } outside } => $"{Outside(outside).ToLowerInvariant()} outside projects",
        { Pattern: not null } => "a group of names this item is in",
        _ => "everything",
    };

    /// <summary>What an answer leaves out, such as <c>except passwords and card fields</c>, or nothing where it leaves nothing out.</summary>
    /// <param name="names">Each thing left out.</param>
    /// <returns>The words.</returns>
    public static string Except(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return names.Count switch
        {
            0 => string.Empty,
            1 => $"except {names[0]}",
            _ => $"except {string.Join(", ", names.SkipLast(1))} and {names[^1]}",
        };
    }

    /// <summary>What a sentence is about, such as <c>shopfront dev</c>.</summary>
    /// <param name="place">The place.</param>
    /// <param name="itemName">An item's name by its UUID, or null where it isn't known.</param>
    /// <returns>The words.</returns>
    public static IReadOnlyList<Word> Place(AccessPlace place, Func<string, string?>? itemName = null)
    {
        ArgumentNullException.ThrowIfNull(place);

        return place switch
        {
            { Pattern: { } pattern } when (place with { Pattern = null }).IsPartOfAVault => [.. Place(place with { Pattern = null }, itemName), new Word(", "), new Word(ShownName.Of(pattern), IsName: true)],
            { Stages: StageKind.Any } when (place with { Stages = null }).IsPartOfAVault => [.. Place(place with { Stages = null }, itemName), new Word(", in projects only")],
            { Fields: { } fields } => [new Word(Fields(fields))],
            { Item: { } item } => [new Word(ShownName.Of(itemName?.Invoke(item) ?? "an item that is gone"), IsName: true)],
            { Names: { } names, Stages: StageKind.Production } => [new Word(ShownName.Of(names.Project, ShownName.WholeLength), IsName: true), new Word(", production")],
            { Names: { Stage: { } environment } names } => [new Word(ShownName.Of(names.Project, ShownName.WholeLength), IsName: true), new Word($" {ShownName.Of(environment, ShownName.WholeLength)}")],
            { Names: { } names } => [new Word(ShownName.Of(names.Project, ShownName.WholeLength), IsName: true), new Word(", all environments")],
            { Project: { } project, Stage: { } stage } => [new Word("Project "), new Word(ShownName.Of(project), IsName: true), new Word(", environment "), new Word(ShownName.Of(stage), IsName: true)],
            { Project: { } project } => [new Word("Project "), new Word(ShownName.Of(project), IsName: true)],
            { Stages: StageKind.Production } => [new Word("Production keys, all projects")],
            { Stages: StageKind.Development } => [new Word("Development keys, all projects")],
            { Stages: StageKind.Any } => [new Word("All projects")],
            { Stages: StageKind.None } => [new Word("What is in no project")],
            { Folder: not null, Outside: { } within } => [new Word($"{Outside(within)} in "), new Word(ShownName.Of(place.FolderName ?? "a folder that is gone", ShownName.WholeLength), IsName: true)],
            { Outside: { } outside } => [new Word(Outside(outside))],
            { Folder: not null } => [new Word(ShownName.Of(place.FolderName ?? "a folder that is gone", ShownName.WholeLength), IsName: true)],
            { Pattern: { } pattern } => [new Word(ShownName.Of(pattern), IsName: true)],
            _ => [new Word("Everything it can see")],
        };
    }

    /// <summary>What follows an item's name where another item has it too.</summary>
    /// <param name="folder">Its folder, empty at the top of the vault; null where its name alone tells it.</param>
    /// <returns>The words, none for null.</returns>
    public static IReadOnlyList<Word> InFolder(string? folder) =>
        folder is null ? [] : [new Word(" in "), folder.Length > 0 ? new Word(ShownName.Of(folder, ShownName.WholeLength), IsName: true) : new Word("your vault")];

    /// <summary>A group of fields keypaste 1.0.2 had one rule for.</summary>
    /// <param name="fields">The group.</param>
    /// <returns>The words.</returns>
    public static string Fields(FieldGroup fields) => fields switch
    {
        FieldGroup.Passwords => "Passwords",
        FieldGroup.ProjectKeys => "Project keys",
        FieldGroup.CardFields => "Card fields",
        FieldGroup.IdentityFields => "Identity fields",
        _ => "Custom fields",
    };

    /// <summary>A kind of item outside projects.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The words.</returns>
    public static string Outside(OutsideKind kind) => kind switch
    {
        OutsideKind.Logins => "Logins",
        OutsideKind.Notes => "Notes",
        OutsideKind.Cards => "Cards",
        OutsideKind.PrivateKeys => PrivateKeys,
        _ => "Other items",
    };

    /// <summary>A switch of an agent's Scope.</summary>
    internal static string Scope(ScopeKind kind) => kind switch
    {
        ScopeKind.Everything => "Everything",
        ScopeKind.Projects => "Projects",
        ScopeKind.ReadValues => "Read values",
        _ => Outside(OutsideKinds.OfSwitch(kind)!.Value),
    };

    /// <summary>When a sentence ends, after "Until".</summary>
    /// <param name="end">The end, or null for none.</param>
    /// <param name="now">The time, whose offset is the person's.</param>
    /// <param name="runOf">The tool whose run it ends with by itself, or null for one that doesn't.</param>
    /// <returns>The words.</returns>
    public static string Until(AccessEnd? end, DateTimeOffset now, string? runOf = null)
    {
        if (end is null)
        {
            return runOf is null ? "I remove it" : $"{runOf} quits";
        }

        if (end.Time is not { } time)
        {
            return "keypaste locks";
        }

        var local = time.ToOffset(now.Offset);
        var clock = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return (local.Date - now.Date).Days switch
        {
            0 => $"{clock} today",
            1 => $"{clock} tomorrow",
            _ => $"{clock} on {local.ToString("d MMM", CultureInfo.InvariantCulture)}",
        };
    }

    /// <summary>When an answer ends, as a row says it.</summary>
    /// <param name="end">When it ends, or null for when the person removes it.</param>
    /// <param name="now">The time, whose offset is the person's.</param>
    /// <param name="runOf">The tool whose run it ends with by itself, or null for one that doesn't.</param>
    /// <returns>The words.</returns>
    public static string EndWords(AccessEnd? end, DateTimeOffset now, string? runOf = null) => end switch
    {
        null when runOf is null => "until you remove it",
        null => $"until {Until(end, now, runOf)}",
        { Time: null } => "until lock",
        _ => $"until {Until(end, now).Replace(" today", string.Empty, StringComparison.Ordinal)}",
    };

    /// <summary>When a key was last used, as a row says it.</summary>
    /// <param name="used">When it was, or null for never.</param>
    /// <param name="now">The time, whose offset is the person's.</param>
    /// <returns>The words.</returns>
    public static string Used(DateTimeOffset? used, DateTimeOffset now) => used is { } then ? $"Used {Ago(then, now, isShort: true)}" : "Never used";

    /// <summary>How long ago something was, as a line says it.</summary>
    /// <param name="then">When it was.</param>
    /// <param name="now">The time, whose offset is the person's.</param>
    /// <param name="isShort">Whether minutes and hours are cut short.</param>
    /// <returns>The words.</returns>
    public static string Ago(DateTimeOffset then, DateTimeOffset now, bool isShort = false)
    {
        var minutes = (int)Math.Max(0, (now - then).TotalMinutes);
        return minutes switch
        {
            0 => "Just now",
            < 60 when isShort => string.Create(CultureInfo.InvariantCulture, $"{minutes} min ago"),
            1 => "1 minute ago",
            < 60 => string.Create(CultureInfo.InvariantCulture, $"{minutes} minutes ago"),
            < 120 when !isShort => "1 hour ago",
            < 24 * 60 when !isShort => string.Create(CultureInfo.InvariantCulture, $"{minutes / 60} hours ago"),
            _ when then.ToOffset(now.Offset).Date == now.Date => then.ToOffset(now.Offset).ToString("H:mm", CultureInfo.InvariantCulture),
            _ => then.ToOffset(now.Offset).ToString("d MMM", CultureInfo.InvariantCulture),
        };
    }
}
