using System.Text.Json;
using System.Text.Json.Serialization;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// What one drawn state shows, as the list of drawn states gives it under <c>sample</c>: the parts a render seeds the app with, so
/// the app draws the drawing's own data.
/// </summary>
/// <param name="Vault">The vault's name in the sidebar's heading.</param>
/// <param name="Sidebar">The sidebar's places, in order.</param>
/// <param name="List">The middle pane's list.</param>
/// <param name="Item">The open item's header.</param>
/// <param name="Fields">The open item's fields, in order.</param>
/// <param name="Tables">The open item's Details rows, each "name | value".</param>
/// <param name="Menus">Each open menu's lines.</param>
/// <param name="Search">What the search field holds.</param>
/// <param name="Strip">The sentence in the access or ready update strip.</param>
/// <param name="SearchFocus">Whether the search field holds the keyboard.</param>
/// <param name="Scope">The search's scope pill, where the drawing shows one.</param>
/// <param name="Filter">The search filter's rows by their labels, while it is open.</param>
/// <param name="Sheet">The sheet open over the window.</param>
/// <param name="Log">The activity log's rows, newest first.</param>
/// <param name="LogFilters">The activity log's three menus as they read: whose, which item's and which events.</param>
/// <param name="Verdict">Whether Check history's verdict shows over the log.</param>
/// <param name="Generator">The generator, while it is open.</param>
/// <param name="Kept">The generator history's kept values, while its sheet is open.</param>
/// <param name="Clearing">Whether the sheet asks before it deletes every kept value.</param>
/// <param name="Status">The title bar's word on the vault file.</param>
/// <param name="Notice">The danger notice strip's sentence.</param>
/// <param name="Drop">A file dragged over the window: what dropping it does, and its name.</param>
/// <param name="Merged">The foot strip's sentence after a merge of another program's save.</param>
/// <param name="Toast">A notice at the window's foot after an event: its icon, words, lines and link.</param>
/// <param name="Cards">The request cards a page draws over the desk, where the app draws cards and no window.</param>
/// <param name="ProgressPercent">The percentage shown by a download in progress.</param>
internal sealed record DrawnSample(
    string? Vault,
    IReadOnlyList<DrawnPlace>? Sidebar,
    DrawnList? List,
    DrawnItem? Item,
    IReadOnlyList<DrawnField>? Fields,
    IReadOnlyList<string>? Tables,
    IReadOnlyList<IReadOnlyList<string>>? Menus,
    string? Search,
    string? Strip,
    bool SearchFocus = false,
    string? Scope = null,
    IReadOnlyList<string>? Filter = null,
    DrawnSheet? Sheet = null,
    IReadOnlyList<DrawnLogRow>? Log = null,
    IReadOnlyList<string>? LogFilters = null,
    bool Verdict = false,
    DrawnGenerator? Generator = null,
    IReadOnlyList<DrawnKept>? Kept = null,
    bool Clearing = false,
    DrawnStatus? Status = null,
    string? Notice = null,
    DrawnDrop? Drop = null,
    string? Merged = null,
    DrawnToast? Toast = null,
    IReadOnlyList<DrawnCard>? Cards = null,
    double? ProgressPercent = null)
{
    private static readonly JsonSerializerOptions _json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Each listed state's ID, the page it is drawn on, and its sample, from the list of drawn states.</summary>
    /// <param name="path">The list, <c>design/states.json</c>.</param>
    internal static IReadOnlyList<(string Id, string File, DrawnSample? Sample)> Read(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return Read(document.RootElement);
    }

    internal static IReadOnlyList<(string Id, string File, DrawnSample? Sample)> Read(JsonElement list)
    {
        var states = list.GetProperty("states");
        return [.. states.EnumerateArray().Select(state => (state.GetProperty("id").GetString()!, state.GetProperty("file").GetString()!, ReadSample(state, states)))];
    }

    /// <summary>The fields the drawing shows pasted, which the vault doesn't hold before the paste.</summary>
    [JsonIgnore]
    internal IReadOnlyList<DrawnField> Pasted { get; init; } = [];

    /// <summary>The rows the drawing shows from another vault open beside its own.</summary>
    [JsonIgnore]
    internal IReadOnlyList<DrawnRow> Others { get; init; } = [];

    /// <summary>The whole sample, where a state's steps seed what it lists themselves.</summary>
    [JsonIgnore]
    internal DrawnSample? Found { get; init; }

    [JsonIgnore]
    internal (int Width, int Height)? Window { get; init; }

    private static DrawnSample? ReadSample(JsonElement state, JsonElement states)
    {
        if (!state.TryGetProperty("sample", out var source) || source.Deserialize<DrawnSample>(_json) is not { } sample)
        {
            return null;
        }

        sample = sample with { Text = TextOf(state) };
        if (!state.TryGetProperty("window", out var window))
        {
            return sample;
        }

        sample = sample with { Window = (window[0].GetInt32(), window[1].GetInt32()) };
        if (sample.Vault is not null || sample.Sidebar is not { Count: > 0 } rail || rail.Any(place => !string.IsNullOrEmpty(place.Place)))
        {
            return sample;
        }

        // An icon rail hides its vault and place names. Only an otherwise identical state of the same page can supply them.
        JsonElement? named = null;
        foreach (var other in states.EnumerateArray())
        {
            if (other.GetProperty("file").GetString() != state.GetProperty("file").GetString() || !other.TryGetProperty("sample", out var candidate)
                || !candidate.TryGetProperty("vault", out _) || !candidate.TryGetProperty("sidebar", out _)
                || !SamePane(source, candidate) || !SamePane(candidate, source))
            {
                continue;
            }

            if (named is { } earlier && !JsonElement.DeepEquals(earlier, candidate))
            {
                return sample;
            }

            named = candidate;
        }

        return named is { } full ? sample with { Vault = full.GetProperty("vault").GetString(), Sidebar = full.GetProperty("sidebar").Deserialize<DrawnPlace[]>(_json) } : sample;

        static bool SamePane(JsonElement from, JsonElement to) => from.EnumerateObject().All(field =>
            field.Name is "vault" or "sidebar" || (to.TryGetProperty(field.Name, out var value) && JsonElement.DeepEquals(field.Value, value)));
    }

    /// <summary>The words the drawing shows, one run a line, as the list gives them under <c>text</c>; a sheet's lines the sample doesn't name are read from them.</summary>
    [JsonIgnore]
    internal IReadOnlyList<string> Text { get; init; } = [];

    private static IReadOnlyList<string> TextOf(JsonElement state) =>
        state.TryGetProperty("text", out var text) ? [.. text.EnumerateArray().Select(run => run.GetString() ?? string.Empty)] : [];

    /// <summary>A Details row's value by its name, or null.</summary>
    internal string? Table(string name) =>
        Tables?.Select(row => row.Split(" | ", 2)).FirstOrDefault(row => row.Length == 2 && row[0] == name)?[1];
}

/// <summary>
/// A sheet over the window: its title, its Name field and whether it is being typed in, a saved search's conditions, each its rule and value
/// as drawn; the tools a Connect sheet found; the headings over the lines it shows; its note; its foot's buttons; and whether one is busy.
/// </summary>
internal sealed record DrawnSheet(
    string? Title,
    string? Name,
    IReadOnlyList<IReadOnlyList<string>>? Conditions,
    bool Typing = false,
    IReadOnlyList<DrawnTool>? Tools = null,
    IReadOnlyList<string>? Lines = null,
    string? Note = null,
    IReadOnlyList<string>? Actions = null,
    bool Busy = false,
    string? NoteText = null,
    IReadOnlyList<DrawnChoice>? Radios = null,
    IReadOnlyList<DrawnChoice>? Checks = null);

/// <summary>A sheet's choice as shown, which may differ from its saved setting.</summary>
internal sealed record DrawnChoice(string Name, bool Chosen);

/// <summary>A tool a Connect sheet found: its name, what was found, whether it is ticked and whether it can't be.</summary>
internal sealed record DrawnTool(string Name, string? Sub, bool Chosen, bool Off);

/// <summary>An activity log row: when, who and whether an agent, what happened with its result after a " · ", and whether it was edited outside keypaste.</summary>
internal sealed record DrawnLogRow(string When, string Who, bool Agent, string What, bool Edited = false);
/// <summary>The generator: the choices drawn on and off by their words, each setting's row as its label and value, Advanced open, and its error line.</summary>
internal sealed record DrawnGenerator(IReadOnlyList<string>? On, IReadOnlyList<string>? Off, IReadOnlyList<IReadOnlyList<string>>? Rows, bool Advanced, string? Error);

/// <summary>A value the generator history keeps: the item it was made for, when it was kept as the sheet says it, and whether the pointer is on its row.</summary>
internal sealed record DrawnKept(string Item, string When, bool Hover);

/// <summary>The title bar's word on the vault file: its words, and what stands before them: busy, clock, danger or ok.</summary>
internal sealed record DrawnStatus(string Words, string Kind);

/// <summary>A file dragged over the window: what dropping it does, as the cue says, and the file's name.</summary>
internal sealed record DrawnDrop(string Words, string File);

/// <summary>A notice after an event: its icon (check, info, agent or other), its first line, the lines under it and its link.</summary>
internal sealed record DrawnToast(string Icon, string Words, IReadOnlyList<string>? Lines, string? Action);

/// <summary>A sidebar place: its name, the heading it sits under, its count, and whether it is selected or carries the agent mark.</summary>
internal sealed record DrawnPlace(string Place, string? Section, string? Count, bool Agent, bool Selected);

/// <summary>The list's header, rows and, where it is grouped, its sections.</summary>
internal sealed record DrawnList(string? Title, string? Count, string? Sort, string? Kinds, IReadOnlyList<DrawnRow>? Rows, IReadOnlyList<DrawnSection>? Sections = null);

/// <summary>A list row: its name, its kind's icon by the icon library's ID or whether it is drawn with a site's icon, its second line, its marks, the section it is drawn under, and the heading over it, such as Security's Reused.</summary>
internal sealed record DrawnRow(string Name, string? Icon, string? Sub, bool Agent, bool Selected, bool Hover, string? Section = null, string? Heading = null, bool Stored = false)
{
    /// <summary>Its place among the rows of every vault, where the drawing lists several vaults' together.</summary>
    [JsonIgnore]
    internal int? Place { get; init; }
}

/// <summary>A section of a grouped list: its heading's words and count, and whether it is folded.</summary>
internal sealed record DrawnSection(string Title, string? Count, bool Folded);

/// <summary>The open item's header: its name, the line under it, its kind's icon, and its buttons; and the logins a finding's page names.</summary>
internal sealed record DrawnItem(string Title, string? Sub, string? Icon, IReadOnlyList<string>? Actions, IReadOnlyList<string>? Logins = null);

/// <summary>A field of the open item: its name and value as drawn, and its marks and state.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Value">Its value as drawn.</param>
/// <param name="Agent">Whether it carries the agent mark.</param>
/// <param name="Plain">Whether the value is drawn in the clear, not as the fixed dots.</param>
/// <param name="Hover">Whether the pointer is over it.</param>
/// <param name="Editing">Whether it holds the caret in Edit.</param>
/// <param name="Placeholder">Whether its value is the words its empty input shows, not a value.</param>
/// <param name="Selected">The words of its value drawn selected, or null.</param>
/// <param name="Type">The type the drawing explicitly identifies, if any.</param>
internal sealed record DrawnField(string Name, string? Value, bool Agent, bool Plain, bool Hover, bool Editing, bool Placeholder = false, string? Selected = null, string? Type = null)
{
    /// <summary>Whether the drawing shows the value hidden, as the fixed dots every stored value shows at rest.</summary>
    [JsonIgnore]
    internal bool Hidden => !Plain && Value is { } value && value.Length > 0 && value.All(character => character == '•');
}

/// <summary>A request card as a page draws it over the desk.</summary>
/// <param name="Box">Where the card stands on the page: left, top, width and height.</param>
/// <param name="Agent">Whether it has an agent's ring and mark.</param>
/// <param name="Icon">A plain card's icon in its head, by the icon library's ID.</param>
/// <param name="Who">Its head, "&lt;who&gt; wants &lt;what&gt;".</param>
/// <param name="Queue">Its place in the waiting line, as "2 of 3".</param>
/// <param name="What">Its headline.</param>
/// <param name="Meta">The line under the headline.</param>
/// <param name="MetaNames">The names the meta line sets in the monospace.</param>
/// <param name="Facts">What keypaste checked, each its label and value.</param>
/// <param name="Options">The choices it offers.</param>
/// <param name="Diff">The change it shows, line by line.</param>
/// <param name="Body">The words between the meta line and the reason.</param>
/// <param name="Why">The requester's stated reason.</param>
/// <param name="WhyBy">Whose words the reason box says they are.</param>
/// <param name="Answers">Its answers, in order.</param>
/// <param name="Always">The always-allow line.</param>
/// <param name="Timer">How much of its time is left, from 0 to 1.</param>
/// <param name="Foot">Its footer's words, at the left and the right.</param>
internal sealed record DrawnCard(
    IReadOnlyList<int> Box,
    bool Agent,
    string? Icon,
    string Who,
    string? Queue,
    string? What,
    string? Meta,
    IReadOnlyList<string>? MetaNames,
    IReadOnlyList<IReadOnlyList<string>>? Facts,
    IReadOnlyList<DrawnOption>? Options,
    IReadOnlyList<DrawnDiffLine>? Diff,
    string? Body,
    string? Why,
    string? WhyBy,
    IReadOnlyList<DrawnAnswer>? Answers,
    string? Always,
    double? Timer,
    IReadOnlyList<string>? Foot);

/// <summary>A choice a card offers: its words, the quieter words after them and whether it is chosen.</summary>
internal sealed record DrawnOption(string Text, string? Small, bool Selected);

/// <summary>A line of the change a card shows, and whether it adds or removes.</summary>
internal sealed record DrawnDiffLine(string Text, string? Change);

/// <summary>An answer a card offers: its words, and whether it denies, is the default or holds focus.</summary>
internal sealed record DrawnAnswer(string Text, bool Deny, bool Primary, bool Focus);
