using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One type's row: its name and its three rules.</summary>
/// <param name="Category">The type.</param>
/// <param name="Name">Its name as the row shows it.</param>
/// <param name="Choices">Ask, Allow and Block.</param>
internal sealed record CategoryRow(RuledType Category, string Name, IReadOnlyList<CategoryChoice> Choices);
