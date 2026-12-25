using Keypaste.Core.Browser;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>A site where keypaste never offers to save, as Settings lists it.</summary>
/// <param name="listed">The site and when the person chose it.</param>
/// <param name="now">The time now, whose year the row leaves out.</param>
internal sealed class NeverSaveItem(NeverSaveSite listed, DateTimeOffset now)
{
    internal string Site { get; } = listed.Site;

    /// <summary>The day it was chosen: Added 3 Dec, with the year when it isn't this one.</summary>
    internal string Added { get; } = UseText.AddedOn(listed.Added.ToLocalTime(), now.ToLocalTime());
}
