using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A value the import check holds.</summary>
/// <param name="Text">The value.</param>
/// <param name="Mark">Its mark, by which two values are the same.</param>
/// <param name="IsHidden">Whether it is a secret.</param>
internal sealed record ImportValue(SecretField Text, string Mark, bool IsHidden);
