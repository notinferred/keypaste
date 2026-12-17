namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One column a table sorts by.</summary>
/// <param name="Key">How the column is named in code and in <c>app.toml</c>.</param>
/// <param name="Says">How a person calls it, in sentence case; its head draws it in capitals.</param>
/// <param name="IsTime">Whether it holds a time, whose first press shows the newest first.</param>
internal sealed record TableColumn(string Key, Func<string> Says, bool IsTime = false)
{
    internal string Name => Says();
}
