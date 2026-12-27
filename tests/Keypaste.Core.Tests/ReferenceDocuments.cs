using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The variables an agent's run names one by one, written as <c>NAME=reference or literal</c> lines.</summary>
internal static class ReferenceDocuments
{
    /// <summary>The variables <paramref name="text"/> names, a reference with no stage taking <paramref name="stage"/>.</summary>
    internal static EnvReferenceDocument Of(string text, string? stage = null)
    {
        Assert.True(DotEnv.TryParse(text, out var parsed), string.Join("; ", parsed.Problems));

        return new EnvReferenceDocument([.. parsed.Variables.Select(variable => Line(variable, stage))]);
    }

    private static ReferenceLine Line(DotEnvVariable variable, string? stage)
    {
        if (!variable.Value.StartsWith(KpReferences.Scheme, StringComparison.Ordinal))
        {
            return new ReferenceLine(variable.Key, null, variable.Value);
        }

        Assert.True(KpReferences.TryParse(variable.Value, out var reference, out var error), error);
        return new ReferenceLine(variable.Key, reference is StageFreeReference free && stage is not null ? free.In(stage) : reference, null);
    }
}
