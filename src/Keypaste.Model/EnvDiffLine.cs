namespace Keypaste.Model;

/// <summary>How two profiles differ on one key.</summary>
/// <remarks>Values of two profiles are expected to differ, so a difference in value is not one; a reused value is.</remarks>
public enum EnvDiffKind
{
    /// <summary>One profile has the key and <see cref="EnvDiffLine.Profile"/> does not.</summary>
    Missing = 0,

    /// <summary><see cref="EnvDiffLine.Profile"/> has the key and would refuse it; <see cref="EnvDiffLine.Detail"/> says why.</summary>
    Unusable = 1,

    /// <summary><see cref="EnvDiffLine.Profile"/> and the profile in <see cref="EnvDiffLine.Detail"/> hold the same value.</summary>
    SameValue = 2,
}

/// <summary>One difference between two profiles. Holds no value.</summary>
/// <param name="Key">The variable name.</param>
/// <param name="Kind">What differs.</param>
/// <param name="Profile">The profile the line is about.</param>
/// <param name="Detail">The reason for <see cref="EnvDiffKind.Unusable"/>, the other profile for <see cref="EnvDiffKind.SameValue"/>, else null.</param>
public sealed record EnvDiffLine(string Key, EnvDiffKind Kind, string Profile, string? Detail);
