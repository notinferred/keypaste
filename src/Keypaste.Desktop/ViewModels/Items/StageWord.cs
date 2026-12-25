namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A stage's link, with its status where the stages after it don't share it.</summary>
/// <param name="Stage">The stage.</param>
/// <param name="EndsLine">Whether no stage follows it.</param>
/// <param name="SaysStatus">Whether its status stands after it.</param>
internal sealed record StageWord(EnvironmentRow Stage, bool EndsLine, bool SaysStatus)
{
    internal bool ShowsProtected => SaysStatus && Stage.IsProtected;

    internal bool ShowsStatus => SaysStatus && !Stage.IsProtected && Stage.Status.Length > 0;
}
