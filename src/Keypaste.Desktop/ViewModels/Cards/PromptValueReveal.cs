using Keypaste.Core.Approval;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>A value a prompt carries, an agent's or a stored one, drawn by Reveal only while the person has it revealed.</summary>
/// <param name="value">The value, held by the prompt for as long as it is up.</param>
internal sealed class PromptValueReveal(RevealableValue value) : IRevealSource
{
    /// <inheritdoc/>
    public int MaskedLength => Math.Min(value.Text.Length, 20);

    /// <inheritdoc/>
    public string? Reveal() => value.Text;

    /// <inheritdoc/>
    public void Conceal()
    {
    }
}
