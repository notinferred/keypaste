namespace Keypaste.Desktop.ViewModels.Suggestions;

/// <summary>One thing worth setting up: its words, and what its button does.</summary>
/// <param name="Kind">What it sets up.</param>
/// <param name="Icon">The interface icon's ID.</param>
/// <param name="Title">What it offers, naming no item and no value.</param>
/// <param name="Detail">What that does, in one line.</param>
/// <param name="Verb">The button's word.</param>
/// <param name="Act">Does it, or opens the place that does.</param>
internal sealed record Suggestion(SetUpKind Kind, string Icon, string Title, string Detail, string Verb, Func<Task> Act);
