using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keypaste.Cli.Clipboard;

/// <summary>The macOS pasteboard.</summary>
/// <remarks>
/// <para>
/// Native calls rather than <c>pbcopy</c>, since clearing the pasteboard hands back the change count this copy is known by.
/// A count read after another program had written could already be somebody else's.
/// </para>
/// <para>
/// <b>Nothing here can ask the person for permission.</b> macOS asks only when a program reads what the pasteboard holds;
/// the change count is not that. It moves when somebody writes, never when somebody pastes.
/// </para>
/// </remarks>
/// <param name="name">A pasteboard of the caller's own, so a test never touches the person's; null for the one people copy to.</param>
[SupportedOSPlatform("macos")]
internal sealed class MacClipboard(string? name = null) : IClipboard
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";
    private const string _coreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string _unreachable = "the macOS pasteboard did not answer";

    private static readonly IntPtr _pasteboards = LoadPasteboards();

    private nint? _copy;

    /// <inheritdoc/>
    public ClipboardStatus TrySet(string text, bool clearedLater, out string error)
    {
        ArgumentNullException.ThrowIfNull(text);
        _copy = null;

        var (landed, count) = WithPasteboard(pasteboard =>
        {
            if (Take(pasteboard) is not { } taken)
            {
                return (Landed: false, Count: (nint?)null);
            }

            var written = WithString(text, value => WithString("public.utf8-plain-text", type =>
                SendSet(pasteboard, Selector("setString:forType:"), value, type)));
            return (Landed: written, Count: taken);
        });

        if (!landed)
        {
            error = count is null ? _unreachable : "macOS refused the copy";
            return ClipboardStatus.Failed;
        }

        _copy = count;
        error = string.Empty;
        return ClipboardStatus.Ok;
    }

    /// <inheritdoc/>
    public bool? IsStillOurs()
    {
        if (_copy is not { } copy)
        {
            return null;
        }

        var now = WithPasteboard(pasteboard => Send(pasteboard, Selector("changeCount")));
        return now > 0 ? now == copy : null;
    }

    /// <inheritdoc/>
    public ClipboardStatus TryClear(out string error)
    {
        var cleared = WithPasteboard(Take) is not null;
        error = cleared ? string.Empty : _unreachable;
        return cleared ? ClipboardStatus.Ok : ClipboardStatus.Failed;
    }

    /// <summary>Empties the pasteboard and becomes its owner.</summary>
    /// <returns>The change count that is this ownership's own, or null when it did not move.</returns>
    private static nint? Take(IntPtr pasteboard)
    {
        var before = Send(pasteboard, Selector("changeCount"));
        var after = Send(pasteboard, Selector("clearContents"));
        return after > before ? after : null;
    }

    private T WithPasteboard<T>(Func<IntPtr, T> use)
    {
        var pool = PushPool();
        try
        {
            return name is null
                ? use(Send(_pasteboards, Selector("generalPasteboard")))
                : WithString(name, own => use(SendFind(_pasteboards, Selector("pasteboardWithName:"), own)));
        }
        finally
        {
            PopPool(pool);
        }
    }

    private static T WithString<T>(string text, Func<IntPtr, T> use)
    {
        var made = CreateString(IntPtr.Zero, text, text.Length);
        try
        {
            return use(made);
        }
        finally
        {
            Release(made);
        }
    }

    private static IntPtr LoadPasteboards()
    {
        NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
        return Class("NSPasteboard");
    }

    [DllImport(_objc, EntryPoint = "objc_getClass", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern IntPtr Class(string name);

    [DllImport(_objc, EntryPoint = "sel_registerName", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern IntPtr Selector(string name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendFind(IntPtr receiver, IntPtr selector, IntPtr name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendSet(IntPtr receiver, IntPtr selector, IntPtr value, IntPtr type);

    [DllImport(_objc, EntryPoint = "objc_autoreleasePoolPush")]
    private static extern IntPtr PushPool();

    [DllImport(_objc, EntryPoint = "objc_autoreleasePoolPop")]
    private static extern void PopPool(IntPtr pool);

    [DllImport(_coreFoundation, EntryPoint = "CFStringCreateWithCharacters", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateString(IntPtr allocator, string characters, nint length);

    [DllImport(_coreFoundation, EntryPoint = "CFRelease")]
    private static extern void Release(IntPtr value);
}
