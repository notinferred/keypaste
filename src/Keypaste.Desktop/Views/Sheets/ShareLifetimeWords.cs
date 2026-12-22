using Avalonia.Data.Converters;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>Says a link's lifetime in words in the Share sheet's Expires.</summary>
internal static class ShareLifetimeWords
{
    public static readonly FuncValueConverter<string, string> Converter = new(UseText.ShareLifetime);
}
