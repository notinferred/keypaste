using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>The table's row for a key being added: its name and a value for each environment, or one for them all.</summary>
internal sealed partial class NewKeyRow : ObservableObject, IDisposable
{
    internal NewKeyRow(ClipboardCountdown clipboard, IReadOnlyList<string> environments, IReadOnlyList<string> shown, string name)
    {
        Values = environments.ToDictionary(environment => environment, _ => new SecretField(clipboard) { TakesLines = true }, StringComparer.Ordinal);
        First = shown is [var first, ..] ? first : environments is [var any, ..] ? any : null;
        OffersSame = environments.Count > 1;
        Name = name;
    }

    [ObservableProperty]
    internal partial string Name { get; set; }

    partial void OnNameChanged(string value) => Problem = null;

    /// <summary>Whether the first value goes into every environment. Off until ticked, so a dev value reaches prod only when asked to.</summary>
    [ObservableProperty]
    internal partial bool IsSame { get; set; }

    internal bool OffersSame { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    internal partial string? Problem { get; set; }

    internal bool HasProblem => Problem is not null;

    /// <summary>The first environment in view, whose value the others take when they are the same.</summary>
    internal string? First { get; }

    internal IReadOnlyDictionary<string, SecretField> Values { get; }

    /// <summary>The value an environment would get.</summary>
    internal SecretField ValueFor(string environment) => IsSame && First is { } first ? Values[first] : Values[environment];

    internal bool IsBlank => string.IsNullOrWhiteSpace(Name) && Values.Values.All(value => !value.HasValue);

    public void Dispose()
    {
        foreach (var value in Values.Values)
        {
            value.Dispose();
        }
    }
}
