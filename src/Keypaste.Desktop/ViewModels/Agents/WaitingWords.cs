using Keypaste.Access;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The words of a request that waits for the person: its line in the list, and what its card adds when opened again. Never a value.</summary>
internal static class WaitingWords
{
    internal const string Heading = "Waiting for you";

    /// <summary>What a request asks, in one line, with its projects, keys and programs as names.</summary>
    /// <param name="ask">The request.</param>
    internal static IReadOnlyList<Word> Asks(AgentAsk ask) => ask switch
    {
        { For: AskedFor.Command, In: { } place } => [new("Use "), Name(place.Project), new($" {ShownName.Of(place.Environment)} keys")],
        { For: AskedFor.Command } => [new("Run "), Name(Program(ask.What))],
        { For: AskedFor.SwitchOn } => [new(UseText.Capitalized(AskWords.WhatSwitchesLet(ask)))],
        { For: AskedFor.Pick, Keys: [var key, ..] } => [new("Use "), Field(key.Name)],
        { For: AskedFor.PickToRead, Keys: [var key, ..] } => [new("Show "), Item(key.Title), new(" "), Field(key.Field.Name)],
        { Keys: [var key] } => ask.For switch
        {
            AskedFor.Read => [new("Show "), Item(key.Title), new(" "), Field(key.Field.Name), .. Folder(key)],
            AskedFor.Save or AskedFor.Add when ask.IsOverAKey => [new("Replace "), Field(key.Name), new(" in "), .. Place(ask, key)],
            AskedFor.Save => [new("Save "), Field(key.Name), new(" to "), .. Place(ask, key)],
            AskedFor.Add => [new("Add "), Field(key.Name), new(" to "), .. Place(ask, key)],
            AskedFor.DeleteForever => [new("Delete "), Item(key.Title), .. Folder(key), new(" for good")],
            AskedFor.Trash => [new("Move "), Item(key.Title), .. Folder(key), new(" to Trash")],
            AskedFor.Expire => [new("Mark "), Item(key.Title), .. Folder(key), new(" as expired")],
            AskedFor.MarkForUpdate => [new("Mark "), Item(key.Title), .. Folder(key), new(" as needing an update")],
            AskedFor.ClearForUpdate => [new("Mark "), Item(key.Title), .. Folder(key), new(" as not needing an update")],
            _ => [new("A request")],
        },
        { For: AskedFor.Read } => [new($"Show {UseText.Count(ask.Keys.Count)} fields")],
        _ => [new("A request")],
    };

    private static string Program(string command)
    {
        var program = command.Split(' ', 2)[0];
        return program[(program.LastIndexOfAny(['/', '\\']) + 1)..];
    }

    private static IReadOnlyList<Word> Place(AgentAsk ask, AskedKey key) =>
        (key.In ?? ask.In) is { } place ? [Name(place.Project), new($" {ShownName.Of(place.Environment)}")] : [Item(key.Title), .. Folder(key)];

    // The folder, where the title alone would say another item too.
    private static IReadOnlyList<Word> Folder(AskedKey key) => SettingWords.InFolder(key.HasNamesake ? key.SaidToBeIn : null);

    private static Word Name(string name) => new(ShownName.Of(name), IsName: true);

    private static Word Field(string field) => new(ShownName.Of(field), EnvConvention.IsEnvNamedField(field));

    // In quotation marks unless it is a key, as an item's title can read as keypaste's own words.
    private static Word Item(string title) =>
        EnvConvention.IsEnvNamedField(title) ? Name(title) : ShownName.Of(title) is ['“', ..] quoted ? new(quoted) : new($"“{ShownName.Of(title)}”");

    /// <summary>An item, or a project and its environment, the project a name.</summary>
    internal static IReadOnlyList<Word> Place(string place, bool isProject) =>
        !isProject ? [Item(place)] : place.LastIndexOf(' ', StringComparison.Ordinal) is var at and > 0 ? [Name(place[..at]), new(place[at..])] : [Name(place)];

    /// <summary>The mark of the tool that asks, or null for one keypaste doesn't know.</summary>
    internal static string? Mark(AgentAsk ask) => Marks.OfTool(ask.Tool);

    /// <summary>Who asks, named as its card names it.</summary>
    internal static string Who(AgentAsk ask) => AskWords.AgentName(ask);

    /// <summary>What follows an allow while no agent's call waits on the card: who acts next. Empty where the card's own answers say it.</summary>
    /// <param name="ask">The request the card shows.</param>
    /// <param name="agent">The agent, as the card names it.</param>
    /// <param name="agentAsksAgain">Whether the answer waits for the agent to ask again, rather than keypaste acting on it.</param>
    internal static string Afterwards(AgentAsk ask, string agent, bool agentAsksAgain) => ask.For switch
    {
        _ when ask.HiddenKeyExists => string.Empty,
        AskedFor.Command => $"Runs when {agent} asks again",
        AskedFor.SwitchOn => string.Empty,
        _ when agentAsksAgain => $"Given when {agent} asks again",
        AskedFor.Save => "Saved as soon as you allow it",
        AskedFor.Trash or AskedFor.DeleteForever or AskedFor.Expire or AskedFor.MarkForUpdate or AskedFor.ClearForUpdate => "Done as soon as you allow it",
        _ => string.Empty,
    };

    /// <summary>When a request was asked, on its line: how long ago, and how often and when last once its agent repeated it.</summary>
    /// <param name="question">The request.</param>
    /// <param name="now">The time to count to.</param>
    internal static string When(OpenQuestion question, DateTimeOffset now) =>
        question.Attempts > 1 ? $"{UseText.Count(question.Attempts)} times, last {Age(question.LastAttempted, now)}" : Age(question.Asked, now);

    /// <summary>The same as a screen reader says it.</summary>
    internal static string WhenSpoken(OpenQuestion question, DateTimeOffset now) =>
        question.Attempts > 1 ? $"asked {UseText.Count(question.Attempts)} times, last {UseText.AgoInWords(question.LastAttempted, now)}" : UseText.AgoInWords(question.Asked, now);

    /// <summary>When a request opened again was asked, on its card.</summary>
    internal static string Asked(OpenQuestion question, DateTimeOffset now) =>
        question.Attempts > 1 ? $"Asked {UseText.Count(question.Attempts)} times, last {UseText.AgoInWords(question.LastAttempted, now)}" : $"Asked {UseText.AgoInWords(question.Asked, now)}";

    /// <summary>What the person last said of the same request, on its card. After an allow they see that it may be done a second time.</summary>
    internal static string Answered(PastAnswer earlier, DateTimeOffset now) => $"You {(earlier.IsAllow ? "allowed" : "denied")} this {UseText.AgoInWords(earlier.At, now)}";

    /// <summary>What several requests of one tool ask, on the one line that opens to each.</summary>
    internal static string Different(int count) => $"{UseText.Count(count)} different requests";

    /// <summary>Who asks on that line, where the tools keypaste can't recognize go by several names.</summary>
    internal const string NotConnected = "Tools that aren’t connected";

    /// <summary>What a lock ended, told once after the unlock.</summary>
    internal static string EndedAtLock(int count) => UseText.Plural(count, "{0} request ended when keypaste locked", "{0} requests ended when keypaste locked");

    /// <summary>How long ago, short for a line: in minutes for the first hour, which is as long as a request waits unless the person set more.</summary>
    internal static string Age(DateTimeOffset at, DateTimeOffset now) =>
        now - at is var elapsed && (elapsed < TimeSpan.FromMinutes(1) || elapsed >= TimeSpan.FromHours(1)) ? UseText.AgoInWords(at, now) : $"{UseText.Count((int)elapsed.TotalMinutes)} min ago";
}
