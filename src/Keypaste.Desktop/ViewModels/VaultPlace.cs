using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels;

/// <summary>Where a vault's file is, as a screen shows it under the vault's name.</summary>
internal static class VaultPlace
{
    /// <summary>The file's name and the folder it sits in, as "acme.kdbx · Documents"; the full path stays in a tooltip, so a screenshot shows no more of the person's directories.</summary>
    internal static string Of(string path)
    {
        var name = DisplayTextSanitizer.Sanitize(Path.GetFileName(path)).Text;
        var folder = Path.GetFileName(Path.GetDirectoryName(path));
        return string.IsNullOrEmpty(folder) ? name : $"{name} · {DisplayTextSanitizer.Sanitize(folder).Text}";
    }
}
