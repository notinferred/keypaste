using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>The first use of a folder on this computer, in front of the person: Deny or Allow this folder, answered once.</summary>
/// <remarks>The Yes releases no value; every run and the hook still ask, so Return may allow once the card is armed.</remarks>
internal sealed class FolderAllowViewModel : PromptViewModel
{
    internal FolderAllowViewModel(FolderAllowPrompt prompt)
        : base(prompt?.Identity)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        Folder = prompt.Folder;
        Project = prompt.Project;
        KeyId = prompt.KeyId;
        Stage = prompt.Stage;
        AllowedElsewhere = prompt.AllowedElsewhere;
        ReleasedFrom = prompt.ReleasedFrom;
    }

    /// <inheritdoc/>
    internal override bool AsksFromTerminal => true;

    /// <inheritdoc/>
    protected override string Asks => $"{Folder} uses project {Project}. Allow this folder?";

    /// <summary>The folder holding the file, as shown.</summary>
    internal string Folder { get; }

    internal string Project { get; }

    /// <summary>The vault after the project on the meta line, " · in work", when the card names one: the vault it is released from when that is not the vault asked.</summary>
    internal string VaultWords => ReleasedFrom is { } from ? $" \u00b7 in {from}" : InVault(Project)[Project.Length..];

    /// <summary>The vault the project is in when it is not the vault the request named, else null.</summary>
    internal string? ReleasedFrom { get; }

    /// <summary>The seal's fact: the key that sealed the file.</summary>
    internal string SealFact => $"seal key {KeyId}";

    internal string KeyId { get; }

    /// <summary>The stage loaded, as its fact reads.</summary>
    internal string Stage { get; }

    /// <summary>The folder this computer allowed the same project in, when this file looks copied from it; otherwise null.</summary>
    internal string? AllowedElsewhere { get; }

    /// <summary>Whether the card says the file looks copied, in place of its facts.</summary>
    internal bool IsCopied => AllowedElsewhere is not null;

    /// <summary>Whether the card shows the seal and stage as facts.</summary>
    internal bool ShowsFacts => !IsCopied;


    /// <inheritdoc/>
    internal override bool HasDetails => true;

    /// <inheritdoc/>
    internal override string Wants => "wants to use a project in this folder";

    /// <inheritdoc/>
    internal override string Headline => Folder;
}
