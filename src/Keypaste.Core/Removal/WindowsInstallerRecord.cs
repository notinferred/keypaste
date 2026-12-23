using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keypaste.Core.Removal;

/// <summary>Windows Installer's record of keypaste's MSI, which its removal is asked for by.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsInstallerRecord
{
    /// <summary>The code every version of keypaste's MSI shares, as <c>packaging/windows/Package.wxs</c> gives it.</summary>
    internal const string UpgradeCode = "{6F1D9A4E-2B7C-4C55-9D7E-1A3B5C7D9E01}";

    private const int _codeLength = 38;

    /// <summary>The installed version's own code, or null when Windows has no record of one.</summary>
    internal static string? ProductCode()
    {
        // The code and the nul the system ends it with.
        var code = new char[_codeLength + 1];
        return MsiEnumRelatedProducts(UpgradeCode, 0, 0, code) == 0 ? new string(code, 0, _codeLength) : null;
    }

    [DllImport("msi.dll", EntryPoint = "MsiEnumRelatedProductsW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint MsiEnumRelatedProducts(string upgradeCode, uint reserved, uint index, [Out] char[] productCode);
}
