namespace Keypaste.Desktop.Terms;

/// <summary>One heading or paragraph of a <see cref="LegalText"/>.</summary>
/// <param name="Text">Its words, with no markup.</param>
/// <param name="IsHeading">Whether it names what follows it.</param>
/// <param name="FollowsHeading">Whether it is the first paragraph under a heading, which sits closer to it.</param>
internal sealed record LegalBlock(string Text, bool IsHeading = false, bool FollowsHeading = false);
