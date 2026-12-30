using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One line of the SSL list: what it does in plain words, and the database's own word for it.</summary>
internal sealed record DatabaseSslRow(string Label, string Word, DatabaseSslChoice? Choice)
{
    public override string ToString() => Label;
}
