namespace Keypaste.Core;

/// <summary>One variable an agent's run names: by a reference, or with a literal passed through.</summary>
/// <param name="Name">The variable the child gets.</param>
/// <param name="Reference">Where its value lives, or null for a literal.</param>
/// <param name="Literal">The value as written, or null for a reference.</param>
public sealed record ReferenceLine(string Name, KpReference? Reference, string? Literal);

/// <summary>The variables an agent's run names one by one, in the order it names them.</summary>
/// <param name="Lines">The variables.</param>
public sealed record EnvReferenceDocument(IReadOnlyList<ReferenceLine> Lines);
