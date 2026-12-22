using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>The question and any disclosure the two choices share, including when read aloud.</summary>
internal sealed record EmptyEditText(string Question, bool RevealsValues)
{
    internal string HelpText => RevealsValues ? $"{Question} {Strings.EditRevealsValues}" : Question;
}
