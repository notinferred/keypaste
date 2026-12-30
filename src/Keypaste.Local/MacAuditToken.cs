using System.Runtime.InteropServices;

namespace Keypaste.Local;

/// <summary>macOS's <c>audit_token_t</c> for a process, which names it by its id and that id's generation, so a reused id does not match it.</summary>
/// <remarks>Opaque, as Apple asks: only the system's own functions read it.</remarks>
[StructLayout(LayoutKind.Sequential, Size = 32)]
public readonly struct MacAuditToken;
