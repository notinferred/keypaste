namespace Keypaste.Core.Projects;

/// <summary>What a copy of a project's value in another environment is: a link to the login it comes from, or a value of its own of the same kind, so a copied setup key or private key shows no more than it did.</summary>
/// <param name="Login">The login it links to, or null for a value of its own.</param>
/// <param name="Type">The type its own value is saved with, or null for a link.</param>
public sealed record ProjectCopy(ProjectLogin? Login, FieldType? Type)
{
    /// <summary>Whether two values with one text are the same: from the same place and of the same kind.</summary>
    /// <param name="other">What a copy of the other is, or null where it gives none.</param>
    /// <returns><see langword="true"/> when copying one over the other would change nothing.</returns>
    public bool IsSameAs(ProjectCopy? other) =>
        other is not null && Type == other.Type && (Login is null ? other.Login is null : Login.IsSameField(other.Login));

    /// <summary>What a copy is of a value typed over a cell and not saved yet.</summary>
    /// <param name="saved">What the vault has there.</param>
    /// <param name="key">The key.</param>
    /// <param name="isNotSecret">Whether the key is marked "not secret".</param>
    /// <param name="value">The value typed.</param>
    /// <param name="type">Its type where it is a copy itself, or null to tell it as a save would.</param>
    /// <returns>The copy.</returns>
    public static ProjectCopy OfTyped(ProjectTableCell saved, string key, bool isNotSecret, string value, FieldType? type)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var isOwn = saved.IsReplacedInPlace && saved.Login is null && saved.Type != FieldType.Reference;
        return new(null, type ?? NotSecretKeys.TypeTyped(isOwn ? saved.Type : null, isOwn ? !saved.IsHidden : isNotSecret, key, value));
    }

    // One that can't be used, a file and a passkey give none. A private key is given to nothing, and its copy is one too.
    internal static ProjectCopy? Of(string key, bool isNotSecret, string? value, FieldType type, ProjectLogin? login, IReadOnlyList<EnvProblem> problems) =>
        value is null || (problems.Count > 0 && type != FieldType.PrivateKey) ? null
        : login is not null ? new(login, null)
        : type is FieldType.File or FieldType.Passkey or FieldType.Reference ? null
        : new(null, NotSecretKeys.TypeFor(isNotSecret, key, value, type));
}
