using System.Security.Cryptography;
using System.Text;

namespace Keypaste.Cli.Clipboard;

/// <summary>
/// The Windows clipboard, written with the formats that opt a value out of Clipboard History and Cloud Clipboard,
/// and with a mark that tells this copy from every other.
/// </summary>
/// <remarks>
/// <para>
/// <b>Everything goes on inside one open/close session, and that is the whole point.</b> The
/// clipboard-update notification the history service acts on is raised at <c>CloseClipboard</c>.
/// Writing the text in one session and adding the opt-out markers in a second means history has
/// already recorded the value by the time the markers arrive — the code would look correct, the
/// markers would genuinely be set, and the password would still be sitting in Win+V.
/// </para>
/// <para>
/// <b>The format names are asserted, never trusted.</b> Every shipped KeePassXC release — 2.7.10
/// through 2.7.12 — spells the third name <c>"CanUploadToCloudClipboard "</c> with a trailing
/// space, which silently registers a different and meaningless format. It is fixed on their
/// develop branch and in no release. A string literal handed to <c>RegisterClipboardFormat</c>
/// cannot be checked by reading it, which is why the test round-trips it through
/// <c>GetClipboardFormatName</c> instead.
/// </para>
/// <para>
/// <b>What this closes, and what it does not.</b> These formats are a request to well-behaved
/// consumers, not an enforcement boundary — Windows does not restrict who may read the clipboard.
/// First-party Clipboard History and Cloud Clipboard honour them. Third-party clipboard managers
/// each decide independently and most do not, and RDP or Citrix redirection hands the value to a
/// peer machine nothing here can reach.
/// </para>
/// </remarks>
internal sealed class WindowsClipboard : IClipboard
{
    /// <summary>Unicode text. The only format here a paste target actually reads.</summary>
    private const uint _cfUnicodeText = 13;

    /// <summary>
    /// The opt-out format names, exactly as Windows must see them.
    /// </summary>
    /// <remarks>
    /// Per Microsoft's documentation the first covers both history and cloud sync on its own; the
    /// other two are finer-grained and redundant beside it. All three are set anyway, because
    /// "redundant" is a statement about today's implementation of a service we do not control.
    /// </remarks>
    internal static readonly string[] OptOutFormatNames =
    [
        "ExcludeClipboardContentFromMonitorProcessing",
        "CanIncludeInClipboardHistory",
        "CanUploadToCloudClipboard",
    ];

    /// <summary>The format that holds a number of this copy's own, which any later copy takes away with the rest.</summary>
    /// <remarks>
    /// Not the clipboard's sequence number: that also moves when a program first asks for a format Windows or the owner has yet
    /// to render, and a paste mistaken for a new copy would leave the secret behind.
    /// </remarks>
    internal const string CopyMarkName = "keypaste.Copy";

    private const string _held = "another program is holding the clipboard";

    private readonly IWin32Clipboard _win32;
    private uint _markFormat;
    private byte[]? _mark;

    internal WindowsClipboard(IWin32Clipboard win32)
    {
        _win32 = win32;
    }

    /// <inheritdoc/>
    public ClipboardStatus TrySet(string text, bool clearedLater, out string error)
    {
        ArgumentNullException.ThrowIfNull(text);
        error = string.Empty;
        _mark = null;

        // Registration happens before the clipboard is opened. It does not need the clipboard,
        // and doing it inside would hold the clipboard open across calls that can fail for
        // reasons having nothing to do with us.
        string[] names = [.. OptOutFormatNames, CopyMarkName];
        var formats = new uint[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            formats[i] = _win32.RegisterFormat(names[i]);
            if (formats[i] == 0)
            {
                error = $"could not register the clipboard format {names[i]}";
                return ClipboardStatus.Failed;
            }
        }

        if (!_win32.Open())
        {
            error = _held;
            return ClipboardStatus.Failed;
        }

        try
        {
            if (!_win32.Empty())
            {
                error = "could not empty the clipboard";
                return ClipboardStatus.Failed;
            }

            // Null-terminated UTF-16, which is what CF_UNICODETEXT means by a string.
            var bytes = Encoding.Unicode.GetBytes(text + '\0');
            if (!_win32.SetData(_cfUnicodeText, bytes))
            {
                error = "could not write the text to the clipboard";
                return ClipboardStatus.Failed;
            }

            // The text is on the clipboard before its marks. If one fails, empty it rather than leave a password that
            // Win+V records or that no clear would know as keypaste's: a failed copy is only an inconvenience.
            // A DWORD 1 for the exclusion, DWORD 0 for the two opt-outs. Microsoft's contract is
            // presence for the first and a zero value for the others.
            if (!_win32.SetData(formats[0], BitConverter.GetBytes(1u))
                || !_win32.SetData(formats[1], BitConverter.GetBytes(0u))
                || !_win32.SetData(formats[2], BitConverter.GetBytes(0u)))
            {
                _win32.Empty();
                error = "could not mark the clipboard value as excluded from history";
                return ClipboardStatus.Failed;
            }

            var mark = RandomNumberGenerator.GetBytes(16);
            if (!_win32.SetData(formats[3], mark))
            {
                _win32.Empty();
                error = "could not mark the clipboard value as keypaste's copy";
                return ClipboardStatus.Failed;
            }

            (_markFormat, _mark) = (formats[3], mark);
            return ClipboardStatus.Ok;
        }
        finally
        {
            // Close is what raises the notification, so it must happen on every path — including
            // the failure paths above, which have just emptied the clipboard and need that
            // emptying to actually take effect.
            _win32.Close();
        }
    }

    /// <inheritdoc/>
    public bool? IsStillOurs()
    {
        if (_mark is null)
        {
            return null;
        }

        if (_win32.HasFormat(_markFormat) is not true and var absent)
        {
            return absent;
        }

        if (!_win32.Open())
        {
            return null;
        }

        try
        {
            // Windows may round a block up, so only the mark's own length is compared.
            return _win32.GetData(_markFormat) is { } found && found.Length >= _mark.Length
                ? found.AsSpan(0, _mark.Length).SequenceEqual(_mark)
                : null;
        }
        finally
        {
            _win32.Close();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Emptying rather than overwriting with a blank value, which is what KeePassXC changed to in
    /// 2.7.5. Overwriting puts a new entry on the clipboard, and on a machine with history that
    /// is one more thing to have recorded.
    /// </remarks>
    public ClipboardStatus TryClear(out string error)
    {
        error = string.Empty;

        if (!_win32.Open())
        {
            error = _held;
            return ClipboardStatus.Failed;
        }

        try
        {
            if (!_win32.Empty())
            {
                error = "could not empty the clipboard";
                return ClipboardStatus.Failed;
            }

            return ClipboardStatus.Ok;
        }
        finally
        {
            _win32.Close();
        }
    }
}
