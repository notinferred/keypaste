using Keypaste.Core;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>One guessed field agents now get without asking, as Security lists it, opening its item, with Confirm type.</summary>
internal sealed class GuessedFieldRow : IOpensItem
{
    internal GuessedFieldRow(RecommendationsViewModel owner, GuessedField finding)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(finding);

        Finding = finding;
        Entry = owner.Named(finding.Entry);
        Icon = owner.IconOf(finding.EntryUuid);
        Field = EntryNameSanitizer.Sanitize(finding.Field).Text;
        OpenCommand = new RelayCommand(() => owner.Open(this));
        ConfirmTypeCommand = new AsyncRelayCommand(() => owner.ConfirmTypeAsync(this));
    }

    internal GuessedField Finding { get; }

    /// <summary>The item's title as a sentence names it.</summary>
    internal string Entry { get; }

    /// <summary>The item's group path and title, for its tooltip.</summary>
    internal string EntryPath => RecommendationsViewModel.Shown(Finding.Entry);

    /// <summary>The field's name, sanitized for display.</summary>
    internal string Field { get; }

    /// <summary>The tile Items draws for the item.</summary>
    internal FindingIcon Icon { get; }

    /// <summary>The guessed type and who gets the field without asking, such as <c>Guessed text · every agent gets it without asking</c>.</summary>
    internal string Detail => $"Guessed {FieldTypes.Word(Finding.Type)} · {Who} {(Finding.Agents is [_] ? "gets" : "get")} it without asking";

    /// <summary>The button's words, naming the type it confirms.</summary>
    internal string ConfirmLabel => $"Confirm {FieldTypes.Word(Finding.Type)}";

    /// <summary>What a screen reader hears for the row.</summary>
    internal string Description => $"{Entry}, {Field}: {Detail}";

    internal RelayCommand OpenCommand { get; }

    RelayCommand IOpensItem.OpenCommand => OpenCommand;

    internal AsyncRelayCommand ConfirmTypeCommand { get; }

    private string Who => Finding.Agents is [null]
        ? "every agent"
        : string.Join(", ", Finding.Agents.Select(agent => LooseningForm.AgentShown(agent)));
}
