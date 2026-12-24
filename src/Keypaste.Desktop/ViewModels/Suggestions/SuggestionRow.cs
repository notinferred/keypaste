using System.Globalization;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Suggestions;

/// <summary>A line of Suggestions, which stays the same row while its words change.</summary>
internal sealed partial class SuggestionRow : ObservableObject
{
    private readonly Action<SetUpKind> _hide;
    private bool _acting;

    internal SuggestionRow(Suggestion suggestion, Action<SetUpKind> hide)
    {
        Suggestion = suggestion;
        _hide = hide;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VerbName), nameof(HideName))]
    internal partial Suggestion Suggestion { get; set; }

    /// <summary>The button's accessible name, since two lines can share a word.</summary>
    internal string VerbName => $"{Suggestion.Verb}, {Suggestion.Title}";

    /// <summary>The ×'s accessible name.</summary>
    internal string HideName => string.Format(CultureInfo.CurrentCulture, Strings.HideValue, Suggestion.Title);

    // Never disabled while it runs, since a disabled button loses the keyboard.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ActAsync()
    {
        if (_acting)
        {
            return;
        }

        _acting = true;

        try
        {
            await Suggestion.Act().ConfigureAwait(true);
        }
        finally
        {
            _acting = false;
        }
    }

    [RelayCommand]
    private void Hide() => _hide(Suggestion.Kind);
}
