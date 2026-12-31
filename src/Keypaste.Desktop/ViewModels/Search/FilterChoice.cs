namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>One choice of a menu in the filter form: what it says and the value it writes, empty for Any.</summary>
internal sealed record FilterChoice(string Label, string Value)
{
    internal bool FromText { get; init; }

    public override string ToString() => Label;
}
