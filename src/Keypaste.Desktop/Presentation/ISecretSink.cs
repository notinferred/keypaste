namespace Keypaste.Desktop.Presentation;

/// <summary>
/// Something that takes the characters of a secret somebody is entering.
/// </summary>
/// <remarks>
/// <para>
/// The seam between <c>SecretEditor</c> and whatever is behind it, and the sibling
/// of <see cref="IRevealSource"/> in both shape and purpose: the control knows how many dots to
/// draw and where to send a keystroke, and nothing about vaults.
/// </para>
/// <para>
/// <b>Why a bound property rather than event subscriptions like <c>UnlockForm</c>'s.</b> That form
/// reaches its fields with <c>FindControl</c>, which works because they are its own children.
/// Fields inside <c>DataTemplate</c>s — the entry detail pane and the env project are both drawn
/// through <c>ContentControl.DataTemplates</c> — are out of <c>FindControl</c>'s reach, and a view
/// would need code-behind to go looking. <see cref="IRevealSource"/> solved
/// this once already, bound as <c>Source="{Binding}"</c> inside the row templates, and both
/// screens keep the "no code behind the XAML beyond loading it" claim their class comments make.
/// </para>
/// <para>
/// <b><see cref="Paste"/> returns a task, and callers must not drop it.</b> Reading the clipboard
/// is asynchronous, so a control that fired it and forgot would leave a test asserting against a
/// buffer that has not filled yet.
/// </para>
/// </remarks>
internal interface ISecretSink
{
    /// <summary>Appends one typed character.</summary>
    /// <param name="value">The character.</param>
    void Type(char value);

    /// <summary>Removes the last character, if any.</summary>
    void Backspace();

    /// <summary>Discards everything entered so far.</summary>
    void Clear();

    /// <summary>Appends what is on the clipboard, if it is something a person could have typed.</summary>
    /// <returns>A task that completes when the clipboard has answered and the buffer reflects it.</returns>
    Task Paste();

    /// <summary>What was entered, for the field's eye to show, or null when this sink keeps nothing it shows.</summary>
    /// <returns>A source over the entered characters, read only while shown.</returns>
    IRevealSource? RevealEntered() => null;
}

/// <summary>A sink edited behind <c>SecretEditor</c>'s caret, as every secret is typed: characters go in and come out where the caret stands.</summary>
/// <remarks>Its value still never leaves through a property; the editor draws it through <see cref="ISecretSink.RevealEntered"/>, only while shown.</remarks>
internal interface ICaretSink : ISecretSink
{
    /// <summary>How many characters it holds, which is all the editor's mask knows.</summary>
    int Length { get; }

    /// <summary>The bounds of the whole text element at an index, without handing its text to the control.</summary>
    (int Start, int End) GraphemeAt(int index);

    /// <summary>Inserts one typed character, replacing any selected range in the same edit.</summary>
    /// <param name="at">Where, from 0 to <see cref="Length"/>.</param>
    /// <param name="value">The character.</param>
    /// <param name="selected">How many characters are selected, starting at that position.</param>
    void Insert(int at, char value, int selected = 0);

    /// <summary>Removes the selected range, or the whole text element containing <paramref name="at"/>.</summary>
    /// <param name="at">Which, from 0 to <see cref="Length"/> less one.</param>
    /// <param name="selected">How many characters are selected, starting at that position.</param>
    void RemoveAt(int at, int selected = 0);

    /// <summary>Inserts what is on the clipboard at <paramref name="at"/>, if it is something a person could have typed.</summary>
    /// <param name="at">Where.</param>
    /// <param name="selected">How many characters to replace only if the paste succeeds.</param>
    /// <returns>How many characters went in, so the caret can follow them.</returns>
    Task<int> PasteAt(int at, int selected = 0);

    /// <summary>Discards the result of a pending read when its target has changed.</summary>
    void CancelPaste();
}
