using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>A paired browser's question whether a sign-in frame of another site may be offered its own logins in a page, answered once.</summary>
/// <remarks>
/// Trusting is kept for the pairing until Settings › Browser removes it. As on every card, the prompt opens with nothing
/// focused, a key presses Trust only once it is armed, Return trusts nothing, and Escape denies. The browser named itself when it
/// started keypaste, which any program can name, so pointing at its requester line says keypaste can't check it.
/// </remarks>
internal sealed class FrameTrustViewModel : PromptViewModel
{
    private readonly FrameTrustPrompt _prompt;

    internal FrameTrustViewModel(FrameTrustPrompt prompt)
        : base(prompt is null ? null : new RequesterIdentity(prompt.Identity.Browser, "keypaste extension"))
    {
        ArgumentNullException.ThrowIfNull(prompt);

        _prompt = prompt;
        Title = $"Allow sign-in from {prompt.Frame} on {prompt.Top}?";
        Explanation = $"{prompt.Top} shows a sign-in form from {prompt.Frame}. If you allow it, keypaste offers {prompt.Frame}'s logins there, never {prompt.Top}'s, in this browser until you remove it in Settings \u203a Browser fill. {prompt.Top} can draw over that form, so allow it only if you rely on {prompt.Top}.";
        Frame = prompt.Frame;
        Top = prompt.Top;
        Pairing = prompt.Pairing;
    }

    /// <summary>The question: <c>Allow sign-in from idmsa.apple.com on www.icloud.com?</c>.</summary>
    internal string Title { get; }

    /// <summary>What allowing it does.</summary>
    internal string Explanation { get; }

    /// <summary>The frame's host.</summary>
    internal string Frame { get; }

    /// <summary>The host of the page it is in.</summary>
    internal string Top { get; }

    /// <summary>The pairing that asked.</summary>
    internal string Pairing { get; }

    /// <inheritdoc/>
    internal override string RequesterExplained =>
        $"keypaste can't check that {_prompt.Identity.Browser} is asking: any program on this computer can name keypaste's extension.";

    /// <inheritdoc/>
    protected override string Asks => $"{_prompt.Identity.Browser} asks whether to allow sign-in from {Frame} on {Top}";

    /// <inheritdoc/>
    internal override string Wants => "wants to fill a sign-in frame";

    /// <inheritdoc/>
    internal override string Headline => Frame;

    /// <inheritdoc/>
    internal override bool AsksFromBrowser => true;

    /// <inheritdoc/>
    internal override string Who => RequesterAgent.Length > 0 ? Agent : "A browser";
}
