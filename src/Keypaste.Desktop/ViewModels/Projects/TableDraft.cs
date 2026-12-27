using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What a cell will hold once saved, where it differs from the vault: a value held as every typed secret is, or none.</summary>
/// <param name="Login">The login the value comes from, or null for the environment's own.</param>
/// <param name="ChangesLogin">Whether the value was typed over the login's, so saving changes the login.</param>
internal sealed record TableDraft(ProjectLogin? Login = null, bool ChangesLogin = false) : IDisposable
{
    /// <summary>The new value, or null when the environment is to have none.</summary>
    internal SecretField? Value { get; init; }

    public void Dispose() => Value?.Dispose();

    /// <inheritdoc/>
    public override string ToString() => Value is null ? "no value" : "a value";
}
