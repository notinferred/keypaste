namespace Keypaste.Desktop.Resources;

/// <summary>Why a link gives no value, around the name in it: "Missing: ", "Sentry › DSN", " was deleted".</summary>
/// <param name="Before">What stands before the name.</param>
/// <param name="Name">The name, which a narrow row cuts; the whole sentence where it names nothing.</param>
/// <param name="After">What stands after it.</param>
internal sealed record LinkReason(string Before, string Name, string After)
{
    internal string Words => Before + Name + After;
}
