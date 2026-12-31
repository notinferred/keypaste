using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keypaste.Local;

/// <summary>A running program's code signature, through Security.framework's dynamic code checks, and its team ID.</summary>
/// <remarks>
/// <para>
/// The process is found by its audit token, and its check covers the code the system holds it running under as
/// well as its file. A valid signature alone says only that the code is intact under it, and anyone can write any team ID
/// into one, so the ID is given only when Apple issued the signer's certificate to that team. An ad hoc signature names nobody.
/// </para>
/// <para>
/// <c>DllImport</c> rather than <c>LibraryImport</c> for the reason <c>NativeSignals</c> gives: every
/// signature is blittable, and the generator would need unsafe code project-wide.
/// </para>
/// </remarks>
[SupportedOSPlatform("macos")]
public sealed class MacCodeSignatures : ICodeSignatures
{
    private const string _security = "/System/Library/Frameworks/Security.framework/Security";
    private const string _coreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const int _unsigned = -67062;
    private const int _requirementFailed = -67050;
    private const uint _signingInformation = 1 << 1;
    private const int _adHocFlag = 0x2;
    private const int _sInt32 = 3;
    private const uint _utf8 = 0x08000100;
    private const int _teamBytes = 256;

    private static readonly Lazy<(nint Flags, nint Team, nint Audit, nint KeyCallBacks, nint ValueCallBacks)> _symbols = new(() =>
    {
        var security = NativeLibrary.Load(_security);
        var coreFoundation = NativeLibrary.Load(_coreFoundation);
        return (
            Marshal.ReadIntPtr(NativeLibrary.GetExport(security, "kSecCodeInfoFlags")),
            Marshal.ReadIntPtr(NativeLibrary.GetExport(security, "kSecCodeInfoTeamIdentifier")),
            Marshal.ReadIntPtr(NativeLibrary.GetExport(security, "kSecGuestAttributeAudit")),
            NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryKeyCallBacks"),
            NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryValueCallBacks"));
    });

    /// <inheritdoc/>
    public CodeSignature Check(string executable, MacAuditToken? running)
    {
        if (running is not { } token)
        {
            return new(SignatureState.Unknown, null);
        }

        var symbols = _symbols.Value;
        var audit = CFDataCreate(0, ref token, Marshal.SizeOf<MacAuditToken>());
        var attributes = audit == 0 ? 0 : CFDictionaryCreate(0, [symbols.Audit], [audit], 1, symbols.KeyCallBacks, symbols.ValueCallBacks);
        nint code = 0;
        nint information = 0;

        try
        {
            if (attributes == 0 || SecCodeCopyGuestWithAttributes(0, attributes, 0, out code) != 0)
            {
                return new(SignatureState.Unknown, null);
            }

            var status = SecCodeCheckValidity(code, 0, 0);

            if (status != 0)
            {
                return new(status == _unsigned ? SignatureState.NotSigned : SignatureState.Invalid, null);
            }

            if (SecCodeCopySigningInformation(code, _signingInformation, out information) != 0 || information == 0)
            {
                // The code is validly signed but who signed it could not be read, which is less than is known, not a warning.
                return new(SignatureState.Unknown, null);
            }

            var flags = CFDictionaryGetValue(information, symbols.Flags);

            if (flags != 0 && CFNumberGetValue(flags, _sInt32, out var value) && (value & _adHocFlag) != 0)
            {
                return new(SignatureState.AdHoc, null);
            }

            // A valid signature with no team identifier, or one whose certificate Apple did not issue to the team it names, is signed
            // by someone other than that team; only a failure to tell which keeps nothing read.
            if (TextOf(CFDictionaryGetValue(information, symbols.Team)) is not { } team)
            {
                return new(SignatureState.Valid, null);
            }

            return IssuedTo(code, team) switch
            {
                Issuance.Issued => new(SignatureState.Valid, team),
                Issuance.NotIssued => new(SignatureState.Valid, null),
                _ => new(SignatureState.Unknown, null),
            };
        }
        finally
        {
            Release(information);
            Release(code);
            Release(attributes);
            Release(audit);
        }
    }

    /// <summary>The hash the system knows a program's code by, read from its file, or null when it has none.</summary>
    internal static byte[]? HashOf(string file)
    {
        var path = System.Text.Encoding.UTF8.GetBytes(file);
        var url = CFURLCreateFromFileSystemRepresentation(0, path, path.Length, false);
        nint code = 0;
        nint information = 0;

        try
        {
            if (url == 0 || SecStaticCodeCreateWithPath(url, 0, out code) != 0 || SecCodeCopySigningInformation(code, 0, out information) != 0 || information == 0)
            {
                return null;
            }

            var data = CFDictionaryGetValue(information, Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(_security), "kSecCodeInfoUnique")));

            if (data == 0)
            {
                return null;
            }

            var hash = new byte[(int)CFDataGetLength(data)];
            Marshal.Copy(CFDataGetBytePtr(data), hash, 0, hash.Length);
            return hash;
        }
        finally
        {
            Release(information);
            Release(code);
            Release(url);
        }
    }

    /// <summary>Whether a team's claim was proven, disproven, or could not be evaluated.</summary>
    private enum Issuance
    {
        /// <summary>The requirement could not be built or checked, so nothing is known.</summary>
        Unreadable = 0,

        /// <summary>Apple issued the signer's certificate to the team it names.</summary>
        Issued = 1,

        /// <summary>The certificate is not one Apple issued to that team.</summary>
        NotIssued = 2,
    }

    /// <summary>Whether the running code's signer's certificate comes from Apple and names <paramref name="team"/>, or whether that could not be told apart from a failure to check.</summary>
    private static Issuance IssuedTo(nint code, string team)
    {
        // The ID goes into the requirement's own language, so a team that is not one cannot be issued that ID.
        if (team.Length == 0 || !team.All(char.IsAsciiLetterOrDigit))
        {
            return Issuance.NotIssued;
        }

        nint text = 0;
        nint requirement = 0;

        try
        {
            text = CFStringCreateWithCString(0, System.Text.Encoding.UTF8.GetBytes($"anchor apple generic and certificate leaf[subject.OU] = \"{team}\"\0"), _utf8);

            if (text == 0 || SecRequirementCreateWithString(text, 0, out requirement) != 0)
            {
                return Issuance.Unreadable;
            }

            // The requirement failing is a clean no; any other error means the claim could not be checked.
            return SecCodeCheckValidity(code, 0, requirement) switch
            {
                0 => Issuance.Issued,
                _requirementFailed => Issuance.NotIssued,
                _ => Issuance.Unreadable,
            };
        }
        finally
        {
            Release(requirement);
            Release(text);
        }
    }

    private static string? TextOf(nint text)
    {
        var buffer = new byte[_teamBytes];

        return text != 0 && CFStringGetCString(text, buffer, buffer.Length, _utf8)
            ? System.Text.Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0))
            : null;
    }

    private static void Release(nint reference)
    {
        if (reference != 0)
        {
            CFRelease(reference);
        }
    }

    [DllImport(_coreFoundation)]
    private static extern nint CFDataCreate(nint allocator, ref MacAuditToken bytes, nint length);

    [DllImport(_coreFoundation)]
    private static extern nint CFDictionaryCreate(nint allocator, nint[] keys, nint[] values, nint count, nint keyCallBacks, nint valueCallBacks);

    [DllImport(_coreFoundation)]
    private static extern nint CFDictionaryGetValue(nint dictionary, nint key);

    [DllImport(_coreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool CFNumberGetValue(nint number, int type, out int value);

    [DllImport(_coreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool CFStringGetCString(nint text, [Out] byte[] buffer, nint size, uint encoding);

    [DllImport(_coreFoundation)]
    private static extern nint CFStringCreateWithCString(nint allocator, byte[] text, uint encoding);

    [DllImport(_coreFoundation)]
    private static extern void CFRelease(nint reference);

    [DllImport(_security)]
    private static extern int SecCodeCopyGuestWithAttributes(nint host, nint attributes, uint flags, out nint guest);

    [DllImport(_coreFoundation)]
    private static extern nint CFURLCreateFromFileSystemRepresentation(nint allocator, byte[] path, nint length, [MarshalAs(UnmanagedType.U1)] bool isDirectory);

    [DllImport(_coreFoundation)]
    private static extern nint CFDataGetLength(nint data);

    [DllImport(_coreFoundation)]
    private static extern nint CFDataGetBytePtr(nint data);

    [DllImport(_security)]
    private static extern int SecStaticCodeCreateWithPath(nint url, uint flags, out nint code);

    [DllImport(_security)]
    private static extern int SecRequirementCreateWithString(nint text, uint flags, out nint requirement);

    [DllImport(_security)]
    private static extern int SecCodeCheckValidity(nint code, uint flags, nint requirement);

    [DllImport(_security)]
    private static extern int SecCodeCopySigningInformation(nint code, uint flags, out nint information);
}
