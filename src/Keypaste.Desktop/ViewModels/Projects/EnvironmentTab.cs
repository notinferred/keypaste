using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One environment in the row over a project's table.</summary>
/// <param name="Name">Its name, as the vault holds it.</param>
/// <param name="Missing">How many keys it lacks.</param>
/// <param name="KeptIn">The .env files here that keep it, a line each, or null.</param>
/// <param name="IsUnsaved">Whether something in it isn't saved.</param>
/// <param name="IsInView">Whether it is the one in view.</param>
internal sealed record EnvironmentTab(string Name, int Missing, string? KeptIn, bool IsUnsaved, bool IsInView)
{
    internal string Shown => EntryNameSanitizer.Sanitize(Name).Text;

    internal string? MissingLabel => Missing > 0 ? UseText.CountMissing(Missing) : null;

    /// <summary>What says where it is kept, or null.</summary>
    internal string? KeptTip => KeptIn is null ? null : UseText.KeepsEnvironmentIn(Shown, UseText.And(KeptIn.Split('\n')));

    /// <summary>What a screen reader says of it.</summary>
    internal string Label => string.Join(", ", ((string?[])[Shown, MissingLabel, KeptIn is null ? null : Strings.KeptInAnEnvHere, IsUnsaved ? Strings.CellChanged : null]).OfType<string>());
}
