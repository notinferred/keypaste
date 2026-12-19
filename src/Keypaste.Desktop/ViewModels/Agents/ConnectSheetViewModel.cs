using Keypaste.Core.Agents;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// Connect an AI tool, as a sheet over Agents: the tools found on this computer, each opening its own part of the sheet,
/// the setup prompt the screen copies, and under Set it up by hand the server entry for a tool set up by hand under the name typed.
/// </summary>
/// <remarks>
/// The name is the label agents' settings are kept under, so sessions started with the same name share one set of rules,
/// and an entry without one uses the defaults. Nothing here writes a file; a tool's own part does, once asked.
/// </remarks>
internal sealed partial class ConnectSheetViewModel : ObservableObject
{
    private readonly ClipboardCountdown? _clipboard;
    private readonly Action<string, ToastTone> _toast;
    private readonly Action<AgentRow> _connect;

    /// <param name="found">The tools found on this computer that Connect… offers.</param>
    /// <param name="connect">Opens a found tool's own part of the sheet.</param>
    /// <param name="clipboard">Where Copy puts the entry, or null to copy nothing.</param>
    /// <param name="toast">Says what a copy did.</param>
    /// <param name="name">The name the entry starts with, or empty for none.</param>
    /// <param name="offersSetupPrompt">Whether the setup prompt is shown, which only a terminal that runs keypaste can follow.</param>
    internal ConnectSheetViewModel(
        IReadOnlyList<AgentRow> found,
        Action<AgentRow> connect,
        ClipboardCountdown? clipboard,
        Action<string, ToastTone> toast,
        string name = "",
        bool offersSetupPrompt = false)
    {
        Found = found;
        Choices = [.. found.Select(tool => new ConnectChoice(tool))];
        OffersSetupPrompt = offersSetupPrompt;
        _connect = connect;
        _clipboard = clipboard;
        _toast = toast;
        Name = name;
        SetsUpByHand = name.Length > 0 || (!found.Any(tool => tool.OffersConnect) && !offersSetupPrompt);
    }

    /// <summary>What Copy setup prompt puts on the clipboard: an AI tool previews its own setup, and the person runs it.</summary>
    internal static string SetupPrompt => Resources.Strings.SetupPromptText;

    /// <summary>Whether the setup prompt is shown: only while a terminal runs keypaste.</summary>
    internal bool OffersSetupPrompt { get; }

    /// <summary>The tools found on this computer, each with what it is and Connect… where it is not connected.</summary>
    internal IReadOnlyList<AgentRow> Found { get; }

    internal bool HasFound => Found.Count > 0;

    /// <summary>The tools found, each a row to tick; the one ticked is the one the sheet connects.</summary>
    internal IReadOnlyList<ConnectChoice> Choices { get; }

    /// <summary>The tool the sheet connects, the first it can when it opens, or null.</summary>
    internal ConnectChoice? Chosen => Choices.FirstOrDefault(choice => choice.IsChosen);

    /// <summary>Whether Set it up by hand is open: closed, unless a name was asked for or nothing else here connects a tool.</summary>
    [ObservableProperty]
    internal partial bool SetsUpByHand { get; set; }

    /// <summary>The label the entry starts keypaste with.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Config), nameof(NameProblem), nameof(HasNameProblem))]
    [NotifyCanExecuteChangedFor(nameof(CopyConfigCommand))]
    internal partial string Name { get; set; }

    /// <summary>Why the name can't be a label, or empty.</summary>
    internal string NameProblem => Name.Trim() is { Length: > 0 } name && (!AgentNames.IsNamed(name) || !AgentNames.IsValid(name, out _))
        ? Resources.Strings.ANameIsUpTo64CharactersWithNoQuoteOrSlash
        : string.Empty;

    internal bool HasNameProblem => NameProblem.Length > 0;

    /// <summary>The server entry under the name typed, or without a label while the name is empty.</summary>
    internal string Config => ServerEntry(HasNameProblem ? null : Name.Trim());

    /// <summary>The server block for any MCP client's configuration, with the label that gives it settings of its own.</summary>
    /// <param name="label">The label, or null or empty for an agent that uses the defaults.</param>
    internal static string ServerEntry(string? label)
    {
        List<string> args = label is { Length: > 0 } ? ["mcp", "--client-label", label] : ["mcp"];
        // A label holds no quote, backslash or control character, so each argument is a JSON string as it is.
        var arguments = string.Join(", ", args.Select(argument => $"\"{argument}\""));

        return $$"""
            {
              "mcpServers": {
                "keypaste": {
                  "command": "keypaste",
                  "args": [{{arguments}}]
                }
              }
            }
            """;
    }

    /// <summary>The server lines to add to a tool's servers by hand, the entry on one line, with the label that gives it settings of its own.</summary>
    /// <param name="label">The label, or null or empty for an agent that uses the defaults.</param>
    internal static string ServerLines(string? label)
    {
        List<string> args = label is { Length: > 0 } ? ["mcp", "--client-label", label] : ["mcp"];
        var arguments = string.Join(", ", args.Select(argument => $"\"{argument}\""));
        return $"\"mcpServers\": {{\n  \"keypaste\": {{ \"command\": \"keypaste\", \"args\": [{arguments}] }}\n}}";
    }

    /// <summary>A JSON value on one line, with a space inside braces and after each comma and colon, as the sheet shows an entry.</summary>
    internal static string OneLine(System.Text.Json.Nodes.JsonNode? value) => value switch
    {
        System.Text.Json.Nodes.JsonObject entry => entry.Count == 0 ? "{}" : $"{{ {string.Join(", ", entry.Select(member => $"{Quoted(member.Key)}: {OneLine(member.Value)}"))} }}",
        System.Text.Json.Nodes.JsonArray items => $"[{string.Join(", ", items.Select(OneLine))}]",
        null => "null",
        _ => value.ToJsonString(_relaxed),
    };

    private static readonly System.Text.Json.JsonSerializerOptions _relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Quoted(string text) => $"\"{System.Text.Json.JsonEncodedText.Encode(text, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).Value}\"";

    /// <summary>A label suggested from the name an agent gave: lower case, with a hyphen for each character a label can't hold.</summary>
    internal static string LabelFrom(string given)
    {
        ArgumentNullException.ThrowIfNull(given);

        var label = new string([.. given.Trim().ToLowerInvariant().Select(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' ? character : '-')]).Trim('-');
        label = label.Length > AgentNames.MaximumLength ? label[..AgentNames.MaximumLength] : label;

        return AgentNames.IsNamed(label) ? label : string.Empty;
    }

    [RelayCommand(CanExecute = nameof(CanCopyConfig))]
    private async Task CopyConfigAsync()
    {
        if (_clipboard is not null)
        {
            await _clipboard.CopyPlainAsync(Config, Resources.Strings.ConfigurationCopied).ConfigureAwait(true);
            _toast(Resources.Strings.ConfigurationCopied, ToastTone.Success);
        }
    }

    private bool CanCopyConfig() => !HasNameProblem;

    /// <summary>Ticks a found tool, unticking the one before, and opens its part of the sheet under the list.</summary>
    [RelayCommand]
    private void Connect(AgentRow? tool)
    {
        if (tool is not { OffersConnect: true })
        {
            return;
        }

        foreach (var choice in Choices)
        {
            choice.IsChosen = choice.Row == tool;
        }

        SetsUpByHand = false;
        OnPropertyChanged(nameof(Chosen));
        _connect(tool);
    }

    /// <summary>Ticks the first tool keypaste can connect, unless a name was asked for or there is none.</summary>
    internal void ChooseFirst()
    {
        if (Name.Length == 0 && Choices.FirstOrDefault(choice => choice.CanChoose) is { } first)
        {
            Connect(first.Row);
        }
    }
}
